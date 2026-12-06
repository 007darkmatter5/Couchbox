namespace Couchbox.Launcher.Install;

/// <summary>
/// Keeps SATA links at full power right before a restart, with plain file writes only. Some UEFI firmware cannot
/// find a SATA SSD after a warm reboot when the kernel left the link in a low-power state. The normal path is the
/// shutdown hook (sata-quiesce), which also stops the disks. This class is for the installer's own restart, where
/// the USB stick may be gone and nothing can be exec'd or loaded from it. It does not try to send STOP: that needs
/// an exec or ioctls the stick can no longer provide, and the kernel still flushes the disks on reboot.
/// </summary>
public static class SataPower
{
    private const string Policy = "max_performance";

    /// <summary>Writes max_performance to every host's link_power_management_policy. Best effort, never throws.</summary>
    public static int SetMaxPerformance(string sysRoot = "/sys")
    {
        var written = 0;
        try
        {
            foreach (var host in Directory.EnumerateDirectories(Path.Combine(sysRoot, "class/scsi_host"), "host*"))
            {
                try
                {
                    var file = Path.Combine(host, "link_power_management_policy");
                    if (File.Exists(file))
                    {
                        File.WriteAllText(file, Policy);
                        written++;
                    }
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }

        return written;
    }
}
