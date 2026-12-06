using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Share;

/// <summary>The exact JSON the intake server accepts. Nothing else is ever added to a body.</summary>
public static class SharePayload
{
    public const int MaxBodyBytes = 64 * 1024;

    public static readonly string[] UpdateReasons = ["update_failed", "rolled_back"];
    public static readonly string[] Reasons = ["launcher_crash", "updater_crash", "update_failed", "rolled_back"];

    private static readonly Regex VersionRx = new(@"^\d{1,3}\.\d{1,3}\.\d{1,3}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ProcessRx = new(@"^[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SignalRx = new(@"^[A-Za-z0-9_]{1,16}\z", RegexOptions.CultureInvariant);
    private static readonly Regex IdRx = new(@"^[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

    public static bool IsVersion(string? s) => s is not null && VersionRx.IsMatch(s);

    public static bool IsInstallId(string? s) => s is not null && IdRx.IsMatch(s);

    public static string Version(ShareContext ctx)
    {
        var v = VersionInfo.Read(ctx.Update).ToString();
        return IsVersion(v) ? v : "0.0.0";
    }

    public static string Machine(ShareContext ctx)
    {
        try
        {
            var target = ctx.DetectTarget();
            return target is "pc" or "pi4" or "pi5" ? target : "unknown";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    /// <summary>quick_sync only when the report's Video path line starts with Intel Quick Sync.</summary>
    public static string Video(ShareContext ctx)
    {
        try
        {
            foreach (var raw in File.ReadLines(ctx.Diagnostics.LatestFile))
            {
                var line = raw.Trim();
                if (line.StartsWith("Video path:", StringComparison.Ordinal))
                {
                    return line["Video path:".Length..].Trim().StartsWith("Intel Quick Sync", StringComparison.Ordinal)
                        ? "quick_sync"
                        : "software";
                }
            }
        }
        catch (Exception)
        {
        }

        return "software";
    }

    public static string SentAt(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static JsonObject Heartbeat(ShareContext ctx, string installId, DateTimeOffset now) => new()
    {
        ["installId"] = installId,
        ["version"] = Version(ctx),
        ["machine"] = Machine(ctx),
        ["video"] = Video(ctx),
        ["sentAt"] = SentAt(now),
    };

    /// <summary>
    /// The crash fields as stored in the queue (no installId, no sentAt). Null if the reason or process is
    /// not one the server accepts. Optional fields that are unknown or invalid are left out.
    /// </summary>
    public static JsonObject? CrashFields(
        ShareContext ctx, string reason, string process, string? excerpt,
        int? exitCode = null, string? signal = null, string? fromVersion = null, string? toVersion = null)
    {
        if (!Reasons.Contains(reason) || !ProcessRx.IsMatch(process))
        {
            return null;
        }

        var o = new JsonObject
        {
            ["version"] = Version(ctx),
            ["machine"] = Machine(ctx),
            ["video"] = Video(ctx),
            ["reason"] = reason,
            ["process"] = process,
            ["excerpt"] = ExcerptStripper.Strip(excerpt),
        };
        if (exitCode is not null)
        {
            o["exitCode"] = exitCode;
        }

        if (signal is not null && SignalRx.IsMatch(signal))
        {
            o["signal"] = signal;
        }

        if (UpdateReasons.Contains(reason))
        {
            if (IsVersion(fromVersion))
            {
                o["fromVersion"] = fromVersion;
            }

            if (IsVersion(toVersion))
            {
                o["toVersion"] = toVersion;
            }
        }

        return o;
    }

    /// <summary>
    /// A request body from a stored crash item. Rebuilt field by field, so a damaged or edited file can
    /// never put an unknown or wrongly typed field on the wire. Null if the item is not usable.
    /// </summary>
    public static JsonObject? CrashBody(JsonObject stored, string installId, DateTimeOffset now)
    {
        try
        {
            var reason = stored["reason"]?.GetValue<string>();
            var process = stored["process"]?.GetValue<string>();
            var version = stored["version"]?.GetValue<string>();
            var machine = stored["machine"]?.GetValue<string>();
            var video = stored["video"]?.GetValue<string>();
            if (reason is null || !Reasons.Contains(reason) || process is null || !ProcessRx.IsMatch(process)
                || !IsVersion(version) || machine is not ("pc" or "pi4" or "pi5" or "unknown")
                || video is not ("quick_sync" or "software"))
            {
                return null;
            }

            var body = new JsonObject
            {
                ["installId"] = installId,
                ["version"] = version,
                ["machine"] = machine,
                ["video"] = video,
                ["sentAt"] = SentAt(now),
                ["reason"] = reason,
                ["process"] = process,
                ["excerpt"] = ExcerptStripper.KeepEnd(stored["excerpt"]?.GetValue<string>() ?? string.Empty, ExcerptStripper.MaxBytes),
            };
            if (stored["exitCode"] is JsonValue code && code.TryGetValue<int>(out var exit))
            {
                body["exitCode"] = exit;
            }

            if (stored["signal"] is JsonValue sig && sig.TryGetValue<string>(out var signal) && SignalRx.IsMatch(signal))
            {
                body["signal"] = signal;
            }

            if (UpdateReasons.Contains(reason))
            {
                foreach (var key in new[] { "fromVersion", "toVersion" })
                {
                    if (stored[key] is JsonValue v && v.TryGetValue<string>(out var text) && IsVersion(text))
                    {
                        body[key] = text;
                    }
                }
            }

            return body;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
