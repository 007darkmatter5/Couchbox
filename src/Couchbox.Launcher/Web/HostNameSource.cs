using System.Diagnostics;

namespace Couchbox.Launcher.Web;

/// <summary>The mDNS name this box really answers to (systemd-resolved renames it, e.g. couchbox2, when another device has the name).</summary>
public interface IHostNameSource
{
    string Current();
}

public sealed class HostNameSource : IHostNameSource
{
    public const string Fallback = "couchbox";
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private readonly Func<string?> _read;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private string? _cached;
    private DateTimeOffset _at;

    public HostNameSource(Func<string?>? read = null, TimeProvider? time = null)
    {
        _read = read ?? ReadBusctl;
        _time = time ?? TimeProvider.System;
    }

    public string Current()
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_cached is null || now - _at >= CacheFor)
            {
                string? text = null;
                try
                {
                    text = _read();
                }
                catch (Exception)
                {
                }

                _cached = Parse(text) ?? Fallback;
                _at = now;
            }

            return _cached;
        }
    }

    /// <summary>Accepts exactly <c>s "name"</c> with a single valid DNS label (letters, digits, hyphen inside; at most 63).</summary>
    public static string? Parse(string? output)
    {
        if (output is null)
        {
            return null;
        }

        var text = output.Trim();
        if (!text.StartsWith("s \"", StringComparison.Ordinal) || !text.EndsWith('"') || text.Length < 5)
        {
            return null;
        }

        var name = text[3..^1];
        if (name.Length is 0 or > 63 || name[0] == '-' || name[^1] == '-')
        {
            return null;
        }

        foreach (var c in name)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-'))
            {
                return null;
            }
        }

        return name.ToLowerInvariant();
    }

    private static string? ReadBusctl()
    {
        var psi = new ProcessStartInfo("busctl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "get-property", "org.freedesktop.resolve1", "/org/freedesktop/resolve1", "org.freedesktop.resolve1.Manager", "LLMNRHostname" })
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi);
        if (p is null)
        {
            return null;
        }

        var task = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(Timeout) || p.ExitCode != 0 || !task.Wait(Timeout))
        {
            try { p.Kill(true); } catch (Exception) { }
            return null;
        }

        return task.Result;
    }
}
