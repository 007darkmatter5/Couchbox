using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Input;

public readonly record struct InputNode(string EventPath, string Name, bool Joystick);

public static partial class InputNodes
{
    [GeneratedRegex("xbox|x-box|gamepad|controller|dualshock|dualsense|nintendo|8bitdo|joy-con|joystick", RegexOptions.IgnoreCase)]
    private static partial Regex GamepadName();

    public static bool IsGamepad(string name, bool joystick) =>
        joystick || GamepadName().IsMatch(name);

    public static IReadOnlyList<InputNode> Scan(string sysfsClassInput = "/sys/class/input", string devInput = "/dev/input")
    {
        if (!Directory.Exists(sysfsClassInput))
        {
            return [];
        }

        var list = new List<InputNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<string>();
        try
        {
            entries.AddRange(Directory.GetFileSystemEntries(sysfsClassInput));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        for (var index = 0; index < 32; index++)
        {
            var numbered = Path.Combine(sysfsClassInput, "event" + index);
            if (!entries.Contains(numbered))
            {
                entries.Add(numbered);
            }
        }

        foreach (var entry in entries.ToList())
        {
            if (!Path.GetFileName(entry).StartsWith("input", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                foreach (var child in Directory.GetFileSystemEntries(entry))
                {
                    if (Path.GetFileName(child).StartsWith("event", StringComparison.Ordinal))
                    {
                        entries.Add(child);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var eventDir in entries)
        {
            var baseName = Path.GetFileName(eventDir);
            if (!baseName.StartsWith("event", StringComparison.Ordinal) || !seen.Add(baseName))
            {
                continue;
            }

            if (!Directory.Exists(eventDir) && !File.Exists(Path.Combine(eventDir, "device", "name")))
            {
                continue;
            }

            var deviceDir = Path.Combine(eventDir, "device");
            var namePath = Path.Combine(deviceDir, "name");
            var name = baseName;
            var joystick = false;
            try
            {
                if (File.Exists(namePath))
                {
                    name = File.ReadAllText(namePath).Trim();
                }

                if (Directory.Exists(deviceDir))
                {
                    joystick = Directory.EnumerateFileSystemEntries(deviceDir)
                        .Any(path => Path.GetFileName(path).StartsWith("js", StringComparison.Ordinal));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                name = baseName;
            }

            list.Add(new InputNode(Path.Combine(devInput, baseName), name, joystick));
        }

        AddFromProc(list, seen, devInput);
        return list;
    }

    private static void AddFromProc(List<InputNode> list, HashSet<string> seen, string devInput)
    {
        string text;
        try
        {
            using var stream = new FileStream("/proc/bus/input/devices", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                memory.Write(buffer, 0, read);
            }

            text = Encoding.UTF8.GetString(memory.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"couchbox-input: proc devices unreadable: {ex.Message}");
            return;
        }

        var name = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("N: Name=", StringComparison.Ordinal))
            {
                name = line["N: Name=".Length..].Trim().Trim('"');
            }
            else if (line.StartsWith("H: Handlers=", StringComparison.Ordinal))
            {
                var handlers = line["H: Handlers=".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var joystick = handlers.Any(handler => handler.StartsWith("js", StringComparison.Ordinal));
                foreach (var handler in handlers)
                {
                    if (!handler.StartsWith("event", StringComparison.Ordinal) || !seen.Add(handler))
                    {
                        continue;
                    }

                    list.Add(new InputNode(Path.Combine(devInput, handler), name.Length == 0 ? handler : name, joystick));
                }

                name = "";
            }
        }
    }
}
