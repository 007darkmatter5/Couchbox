namespace Couchbox.Launcher.Settings;

public sealed record UpdateBody(string? State, string? Target, string? Message, string? Log)
{
    public string? Phase { get; init; }

    public long Written { get; init; }

    public long Total { get; init; }
}

public sealed record UpdateView
{
    public string State { get; init; } = "idle";

    public string Message { get; init; } = "";

    public string Log { get; init; } = "";

    public string Target { get; init; } = "";

    public string ApplyLabel { get; init; } = "Update now";

    public bool ShowApply { get; init; }

    public bool ShowReboot { get; init; }

    public bool ShowCheck { get; init; } = true;

    public int Percent { get; init; }

    public string Stage { get; init; } = "";

    public DateTimeOffset LastUpdated { get; init; }

    public string Warning { get; init; } = "";

    public bool StopPolling { get; init; }

    public bool FocusReboot { get; init; }

    public static UpdateView Idle(string message) => new() { Message = message };
}

/// <summary>
/// Same rules as the classic Settings page: keep the last progress when a
/// refresh fails, and ask for a reboot when the install is done.
/// </summary>
public static class UpdateScreen
{
    public static UpdateView Reduce(UpdateView view, UpdateBody? body, DateTimeOffset now)
    {
        var next = view with
        {
            LastUpdated = now,
            Warning = "",
            StopPolling = false,
            FocusReboot = false,
        };
        if (body is null)
        {
            return next with { Warning = "Could not refresh the status." };
        }

        next = next with
        {
            State = string.IsNullOrEmpty(body.State) ? next.State : body.State,
            Target = string.IsNullOrEmpty(body.Target) ? next.Target : body.Target,
            Log = string.IsNullOrEmpty(body.Log) ? next.Log : body.Log,
        };
        if (next.State == "running")
        {
            var progress = UpdateProgress.Measure(body.Phase, body.Written, body.Total, "running", view.Percent);
            return next with
            {
                ShowApply = false,
                ShowReboot = false,
                ShowCheck = false,
                Percent = progress.Percent,
                Stage = progress.Stage,
                Message = progress.Stage,
            };
        }

        if (next.State == "done")
        {
            var version = string.IsNullOrEmpty(next.Target) ? "the update" : next.Target;
            return next with
            {
                ShowApply = false,
                ShowReboot = true,
                ShowCheck = false,
                Percent = 100,
                Stage = "Ready to restart",
                Message = "Installed " + version + ". Reboot to start it.",
                StopPolling = true,
                FocusReboot = true,
            };
        }

        if (next.State == "error")
        {
            return next with
            {
                ShowApply = true,
                ShowReboot = false,
                Message = string.IsNullOrEmpty(body.Message) ? "The update did not install." : body.Message,
                StopPolling = true,
            };
        }

        if (!string.IsNullOrEmpty(body.Message))
        {
            next = next with { Message = body.Message };
        }

        return next;
    }
}
