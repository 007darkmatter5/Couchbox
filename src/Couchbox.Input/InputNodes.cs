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
        foreach (var eventDir in Directory.EnumerateDirectories(sysfsClassInput))
        {
            var baseName = Path.GetFileName(eventDir);
            if (!baseName.StartsWith("event", StringComparison.Ordinal))
            {
                continue;
            }

            var deviceDir = Path.Combine(eventDir, "device");
            var namePath = Path.Combine(deviceDir, "name");
            var name = File.Exists(namePath) ? File.ReadAllText(namePath).Trim() : baseName;
            var joystick = false;
            if (Directory.Exists(deviceDir))
            {
                joystick = Directory.EnumerateFileSystemEntries(deviceDir)
                    .Any(path => Path.GetFileName(path).StartsWith("js", StringComparison.Ordinal));
            }

            list.Add(new InputNode(Path.Combine(devInput, baseName), name, joystick));
        }

        return list;
    }
}
