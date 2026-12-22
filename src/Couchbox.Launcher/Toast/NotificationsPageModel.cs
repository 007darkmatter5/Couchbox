using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Toast;

/// <summary>One line of Settings > Notifications: what it is, what it is set to, and what pressing it does.</summary>
public sealed record NotificationsRow(string Id, string Name, string Value);

/// <summary>
/// Settings > Notifications on the TV (behind the PIN like every Settings page). Everything works with the remote or a controller:
/// Up and Down move between the rows, OK changes the one that is highlighted (an on/off row flips, a choice row goes to its next
/// choice, "Send a test" sends one). Each change is saved and applied at once. The address and the token are on the Web settings page.
/// </summary>
public sealed class NotificationsPageModel : INavPage
{
    public const string Title = "Notifications";
    public const string HelpText = "Show a small card on the TV, over Plex and games too, when Radarr, Sonarr, Lidarr or Home Assistant have news. The address to give them is on the Web settings page.";
    public const string SaveFailedText = "Couldn't save that. Nothing changed.";

    public const string RowMaster = "master";
    public const string RowCorner = "corner";
    public const string RowDuration = "duration";
    public const string RowChime = "chime";
    public const string RowQuiet = "quiet";
    public const string RowQuietFrom = "quiet-from";
    public const string RowQuietTo = "quiet-to";
    public const string RowPlex = "plex";
    public const string RowGame = "game";
    public const string RowRadarr = "radarr";
    public const string RowSonarr = "sonarr";
    public const string RowLidarr = "lidarr";
    public const string RowHome = "homeassistant";
    public const string RowApps = "apps";
    public const string RowTest = "test";

    private readonly ToastController _controller;
    private int _focus;

    public NotificationsPageModel(ToastController controller) => _controller = controller;

    public event Action? Changed;

    /// <summary>The line under the list: what was just done, or why nothing showed.</summary>
    public string? Status { get; private set; }

    /// <summary>The last change in flight (tests wait for it).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public int Focus => Math.Clamp(_focus, 0, Rows.Count - 1);

    public IReadOnlyList<NotificationsRow> Rows
    {
        get
        {
            var s = _controller.Settings;
            var rows = new List<NotificationsRow>
            {
                new(RowMaster, "Show notifications on the TV", OnOff(s.Enabled)),
                new(RowCorner, "Where on the screen", CornerName(s.Corner)),
                new(RowDuration, "How long", s.DurationSeconds + " seconds"),
                new(RowChime, "Soft chime", OnOff(s.Chime)),
                new(RowQuiet, "Quiet hours", OnOff(s.QuietHours)),
            };
            if (s.QuietHours)
            {
                rows.Add(new(RowQuietFrom, "Quiet hours start", ToastSettings.Clock(s.QuietFromMinutes)));
                rows.Add(new(RowQuietTo, "Quiet hours end", ToastSettings.Clock(s.QuietToMinutes)));
            }

            rows.Add(new(RowPlex, "Hide while Plex is playing", OnOff(s.HideWhilePlexPlaying)));
            rows.Add(new(RowGame, "Hide while a game is running", OnOff(s.HideWhileGame)));
            rows.Add(new(RowRadarr, "Radarr (movies)", OnOff(s.Radarr)));
            rows.Add(new(RowSonarr, "Sonarr (TV shows)", OnOff(s.Sonarr)));
            rows.Add(new(RowLidarr, "Lidarr (music)", OnOff(s.Lidarr)));
            rows.Add(new(RowHome, "Home Assistant", OnOff(s.HomeAssistant)));
            rows.Add(new(RowApps, "Couchbox apps", OnOff(s.Apps)));
            rows.Add(new(RowTest, "Send a test notification", ""));
            return rows;
        }
    }

    public string FocusId => Rows[Focus].Id;

    public static string OnOff(bool on) => on ? "On" : "Off";

    public static string CornerName(ToastCorner c) => c switch
    {
        ToastCorner.TopLeft => "Top left",
        ToastCorner.BottomRight => "Bottom right",
        ToastCorner.BottomLeft => "Bottom left",
        _ => "Top right",
    };

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                _focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Down:
                _focus = Math.Min(Rows.Count - 1, Focus + 1);
                break;
            case NavCommand.Select:
                Choose(Focus);
                break;
            default:
                // Back, Home, Menu (and sideways) are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a row.</summary>
    public void Activate(int index)
    {
        if (index >= 0 && index < Rows.Count)
        {
            _focus = index;
            Choose(index);
            Changed?.Invoke();
        }
    }

    private void Choose(int index)
    {
        var id = Rows[index].Id;
        if (id == RowTest)
        {
            var result = _controller.SendTest();
            Status = _controller.Settings.Enabled ? ToastService.Describe(result) : "Turn notifications on first.";
            return;
        }

        Func<ToastSettings, ToastSettings>? change = id switch
        {
            RowMaster => s => s with { Enabled = !s.Enabled },
            RowCorner => s => s with { Corner = (ToastCorner)(((int)s.Corner + 1) % 4) },
            RowDuration => s => s with { DurationSeconds = ToastSettings.Durations[(Array.IndexOf(ToastSettings.Durations, s.DurationSeconds) + 1) % ToastSettings.Durations.Length] },
            RowChime => s => s with { Chime = !s.Chime },
            RowQuiet => s => s with { QuietHours = !s.QuietHours },
            RowQuietFrom => s => s with { QuietFromMinutes = (s.QuietFromMinutes + 60) % 1440 },
            RowQuietTo => s => s with { QuietToMinutes = (s.QuietToMinutes + 60) % 1440 },
            RowPlex => s => s with { HideWhilePlexPlaying = !s.HideWhilePlexPlaying },
            RowGame => s => s with { HideWhileGame = !s.HideWhileGame },
            RowRadarr => s => s with { Radarr = !s.Radarr },
            RowSonarr => s => s with { Sonarr = !s.Sonarr },
            RowLidarr => s => s with { Lidarr = !s.Lidarr },
            RowHome => s => s with { HomeAssistant = !s.HomeAssistant },
            RowApps => s => s with { Apps = !s.Apps },
            _ => null,
        };
        if (change is null)
        {
            return;
        }

        Pending = Task.Run(async () =>
        {
            var error = await _controller.UpdateAsync(change);
            Status = error;
            Changed?.Invoke();
        });
    }
}
