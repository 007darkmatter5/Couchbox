using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Install;

/// <summary>
/// After a successful install the root and data partitions are still on the USB stick, and the user pulls it before
/// pressing OK. Nothing may be exec'd or loaded from the stick after that, so the installer process itself waits for
/// the OK request and restarts the machine. Everything it needs is loaded in memory first (<see cref="Prepare"/>).
/// </summary>
public sealed class InstallRestart(
    string? bootDisk,
    Func<bool> requestPresent,
    Action deleteRequest,
    Action<int> sleep,
    Func<string, bool> bootDiskPresent,
    Func<bool> systemctlReboot,
    Action directReboot,
    Action<string>? log = null)
{
    public const int LinuxRebootCmdRestart = 0x01234567;
    public const int PollMilliseconds = 250;
    private const int McLCurrent = 1;

    private readonly Action<string> _log = log ?? Console.WriteLine;

    /// <summary>The real thing: the request file in /run (tmpfs), sysfs for the boot disk, systemctl, then reboot(2).</summary>
    public static InstallRestart Create(InstallPaths paths, string? bootDisk) => new(
        bootDisk,
        () => File.Exists(paths.RebootRequestFile),
        () => DeleteQuietly(paths.RebootRequestFile),
        Thread.Sleep,
        kname => Directory.Exists("/sys/block/" + kname),
        SystemctlReboot,
        DirectReboot);

    /// <summary>Polls until the request appears, then restarts. Returns true if it restarted, false if maxPolls ran out (tests).</summary>
    public bool WaitAndRestart(int maxPolls = -1)
    {
        for (var i = 0; maxPolls < 0 || i < maxPolls; i++)
        {
            if (bootDisk is not null && !bootDiskPresent(bootDisk))
            {
                // Nothing that reads from the stick can be trusted now, the browser included.
                Say("couchbox-install: the USB stick is gone, restarting directly");
                directReboot();
                return true;
            }

            if (requestPresent())
            {
                // Never act on the contents. The file belongs to the launcher user.
                try
                {
                    deleteRequest();
                }
                catch (Exception)
                {
                }

                Restart();
                return true;
            }

            sleep(PollMilliseconds);
        }

        return false;
    }

    public void Restart()
    {
        if (bootDisk is null || bootDiskPresent(bootDisk))
        {
            Say("couchbox-install: restarting");
            try
            {
                if (systemctlReboot())
                {
                    return;
                }
            }
            catch (Exception)
            {
            }
        }

        Say("couchbox-install: the USB stick is gone, restarting directly");
        directReboot();
    }

    private void Say(string line)
    {
        try
        {
            _log(line);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Load and JIT everything the wait and restart path needs. Call before the install is reported done.</summary>
    public static void Prepare()
    {
        try
        {
            Marshal.Prelink(typeof(Native).GetMethod(nameof(Native.sync), BindingFlags.Static | BindingFlags.Public)!);
            Marshal.Prelink(typeof(Native).GetMethod(nameof(Native.reboot), BindingFlags.Static | BindingFlags.Public)!);
            Console.WriteLine("couchbox-install: restart ready");
            LockMemory();

            var types = new List<Type> { typeof(InstallRestart) };
            types.AddRange(typeof(InstallRestart).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.IsAbstract || method.IsGenericMethodDefinition || (method.GetMethodImplementationFlags() & MethodImplAttributes.InternalCall) != 0
                        || (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    {
                        continue;
                    }

                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
            }

            // Touch the BCL calls once so their code is compiled and their assemblies are loaded.
            const string nothing = "/run/couchbox/.prepare";
            _ = File.Exists(nothing);
            _ = Directory.Exists("/sys/block/.prepare");
            DeleteQuietly(nothing);
            Thread.Sleep(1);
            // Also loads and compiles the sysfs write path (harmless: it is the policy we want anyway).
            RuntimeHelpers.PrepareMethod(typeof(SataPower).GetMethod(nameof(SataPower.SetMaxPerformance))!.MethodHandle);
            SataPower.SetMaxPerformance();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-install: could not prepare the restart: {e.Message}");
        }
    }

    /// <summary>Best effort: keep the installer's own mapped pages in RAM after the stick is gone.</summary>
    private static void LockMemory()
    {
        try
        {
            if (Native.mlockall(McLCurrent) == 0)
            {
                Console.WriteLine("couchbox-install: memory locked");
            }
            else
            {
                Console.Error.WriteLine($"couchbox-install: could not lock memory (errno {Marshal.GetLastPInvokeError()})");
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-install: could not lock memory: {e.Message}");
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool SystemctlReboot()
    {
        SataPower.SetMaxPerformance();
        using var process = Process.Start("systemctl", "reboot");
        if (process is null)
        {
            return false;
        }

        process.WaitForExit();
        return process.ExitCode == 0;
    }

    private static void DirectReboot()
    {
        SataPower.SetMaxPerformance();
        Native.sync();
        Native.reboot(LinuxRebootCmdRestart);
    }

    public static class Native
    {
        [DllImport("libc.so.6", EntryPoint = "sync")]
        public static extern void sync();

        [DllImport("libc.so.6", EntryPoint = "mlockall", SetLastError = true)]
        public static extern int mlockall(int flags);

        [DllImport("libc.so.6", EntryPoint = "reboot")]
        public static extern int reboot(int cmd);
    }
}
