namespace Couchbox.Launcher.Share;

/// <summary>
/// Puts a crash item in the queue. Used by the root exit hooks and the updater. Does nothing when
/// sharing is off, never throws, and never changes what the caller does.
/// </summary>
public static class CrashRecorder
{
    public static bool IsOn(ShareContext ctx)
    {
        try
        {
            return new ShareChoiceService(ctx.Share, ctx.Time).Read() is { Sharing: true, InstallId: not null } c
                && SharePayload.IsInstallId(c.InstallId);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void Record(
        ShareContext ctx, string reason, string process, string? excerpt,
        int? exitCode = null, string? signal = null, string? fromVersion = null, string? toVersion = null)
    {
        try
        {
            if (!IsOn(ctx))
            {
                return;
            }

            var fields = SharePayload.CrashFields(ctx, reason, process, excerpt, exitCode, signal, fromVersion, toVersion);
            if (fields is not null)
            {
                new ShareQueue(ctx).AddCrash(fields);
            }
        }
        catch (Exception)
        {
            // Missing or unwritable queue: silently do nothing.
        }
    }
}
