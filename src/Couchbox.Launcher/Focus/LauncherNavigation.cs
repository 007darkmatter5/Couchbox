namespace Couchbox.Launcher.Focus;

public enum LauncherScreen
{
    Home,
    Plex,
    Games,
    Status,
    Settings,
}

/// <summary>
/// One focus loop for every screen. Pages ask this where focus goes.
/// They do not special-case a theme or a device.
/// </summary>
public sealed class LauncherNavigation
{
    public static IReadOnlyList<FocusTarget> HomeTargets { get; } =
    [
        new("plex", "Plex", 0, 0),
        new("games", "Games", 0, 1),
        new("status", "Status", 0, 2),
        new("settings", "Settings", 0, 3),
    ];

    private int _homeIndex;

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    public int Index { get; private set; }

    public IReadOnlyList<FocusTarget> Targets { get; private set; } = HomeTargets;

    public string FocusId => Targets[Math.Clamp(Index, 0, Math.Max(0, Targets.Count - 1))].Id;

    public void FocusIdAt(string id)
    {
        for (var i = 0; i < Targets.Count; i++)
        {
            if (Targets[i].Id == id)
            {
                Index = i;
                return;
            }
        }
    }

    public string? Apply(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Right:
            case NavCommand.Up:
            case NavCommand.Down:
                Index = Move(Targets, Index, command);
                return null;
            case NavCommand.Home:
                GoHome();
                return "home";
            case NavCommand.Back:
                if (Screen == LauncherScreen.Home)
                {
                    return null;
                }

                GoHome();
                return null;
            case NavCommand.Select:
                return Select();
            default:
                return null;
        }
    }

    public void SetTargets(IReadOnlyList<FocusTarget> targets, string? preferId = null)
    {
        var id = preferId ?? (Targets.Count == 0 ? "" : FocusId);
        Targets = targets.Count == 0 ? HomeTargets : targets;
        FocusIdAt(id);
        if (FocusId != id)
        {
            Index = 0;
        }
    }

    private string? Select()
    {
        var id = FocusId;
        if (Screen == LauncherScreen.Home)
        {
            _homeIndex = Index;
            Screen = id switch
            {
                "games" => LauncherScreen.Games,
                "status" => LauncherScreen.Status,
                "settings" => LauncherScreen.Settings,
                _ => LauncherScreen.Plex,
            };
            Targets = PlaceholderTargets(Screen);
            Index = 0;
            return null;
        }

        if (id == "back")
        {
            GoHome();
            return null;
        }

        return id;
    }

    private void GoHome()
    {
        Screen = LauncherScreen.Home;
        Targets = HomeTargets;
        Index = Math.Clamp(_homeIndex, 0, HomeTargets.Count - 1);
    }

    public static IReadOnlyList<FocusTarget> PlaceholderTargets(LauncherScreen screen) => screen switch
    {
        LauncherScreen.Plex =>
        [
            new("plex-install", "Download Plex HTPC", 0, 0),
            new("plex-web", "Open Plex Web", 1, 0),
            new("back", "Back", 2, 0),
        ],
        LauncherScreen.Games => [new("back", "Back", 0, 0)],
        LauncherScreen.Status =>
        [
            new("status-refresh", "Save report", 0, 0),
            new("back", "Back", 1, 0),
        ],
        _ => [new("back", "Back", 0, 0)],
    };

    public static int Move(IReadOnlyList<FocusTarget> items, int index, NavCommand direction)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        index = Math.Clamp(index, 0, items.Count - 1);
        var current = items[index];
        var best = -1;
        var bestScore = int.MaxValue;
        for (var i = 0; i < items.Count; i++)
        {
            if (i == index)
            {
                continue;
            }

            var dx = items[i].Column - current.Column;
            var dy = items[i].Row - current.Row;
            var ok = direction switch
            {
                NavCommand.Left => dx < 0,
                NavCommand.Right => dx > 0,
                NavCommand.Up => dy < 0,
                NavCommand.Down => dy > 0,
                _ => false,
            };
            if (!ok)
            {
                continue;
            }

            var primary = direction is NavCommand.Left or NavCommand.Right ? Math.Abs(dx) : Math.Abs(dy);
            var secondary = direction is NavCommand.Left or NavCommand.Right ? Math.Abs(dy) : Math.Abs(dx);
            var score = (primary * 10) + (secondary * 4);
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        return best < 0 ? index : best;
    }
}
