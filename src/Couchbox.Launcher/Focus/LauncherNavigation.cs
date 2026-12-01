namespace Couchbox.Launcher.Focus;

public enum LauncherScreen
{
    Home,
    Plex,
    Games,
    Status,
    Settings,
    System,
}

/// <summary>
/// One back stack for the launcher. Esc pops a single level. Home clears the
/// stack. A screen never writes over a page the person has already left.
/// </summary>
public sealed class LauncherNavigation
{
    private readonly Stack<Frame> _back = new();

    public static IReadOnlyList<FocusTarget> HomeTargets { get; } =
    [
        new("plex", "Plex", 0, 0),
        new("games", "Games", 0, 1),
        new("status", "Status", 0, 2),
        new("settings", "Settings", 0, 3),
    ];

    public static IReadOnlyList<FocusTarget> PiHomeTargets { get; } =
    [
        new("games", "Games", 0, 0),
        new("status", "Status", 0, 1),
        new("settings", "Settings", 0, 2),
    ];

    public static IReadOnlyList<FocusTarget> UsbInstallTargets { get; } =
    [
        new("usb-install", "Install Couchbox onto the USB disk", 0, 0),
        new("usb-skip", "Not now", 1, 0),
    ];

    public void UseBoard(string board)
    {
        if (board != "rpi4" || Screen != LauncherScreen.Home || _back.Count != 0)
        {
            return;
        }

        if (Targets.Count > 0 && Targets[0].Id == "plex")
        {
            Targets = PiHomeTargets;
            Index = 0;
        }
    }

    public static IReadOnlyList<FocusTarget> SettingsMenu { get; } =
    [
        new("cat-system", "System", 0, 0),
        new("cat-launcher", "Launcher", 1, 0),
        new("cat-look", "Look", 2, 0),
        new("settings-check", "Check for updates", 0, 1),
    ];

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    public int Index { get; private set; }

    public int Depth => _back.Count;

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
                ClearToHome();
                return "home";
            case NavCommand.Back:
                if (_back.Count == 0)
                {
                    return null;
                }

                Pop();
                return null;
            case NavCommand.Select:
                return Select();
            default:
                return null;
        }
    }

    public void ShowGames()
    {
        if (Screen == LauncherScreen.Games)
        {
            return;
        }

        Push();
        Open(LauncherScreen.Games);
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
            if (id is "usb-install" or "usb-skip")
            {
                return id;
            }

            Push();
            Open(id switch
            {
                "games" => LauncherScreen.Games,
                "status" => LauncherScreen.Status,
                "settings" => LauncherScreen.Settings,
                _ => LauncherScreen.Plex,
            });
            return null;
        }

        if (id == "back")
        {
            Pop();
            return null;
        }

        return id;
    }

    private void Open(LauncherScreen screen)
    {
        Screen = screen;
        Targets = DefaultTargets(screen);
        Index = 0;
    }

    private void Push() => _back.Push(new Frame(Screen, Index, Targets));

    private void Pop()
    {
        if (_back.Count == 0)
        {
            return;
        }

        var frame = _back.Pop();
        Screen = frame.Screen;
        Targets = frame.Targets;
        Index = frame.Index;
    }

    private void ClearToHome()
    {
        Frame? home = null;
        while (_back.Count > 0)
        {
            var frame = _back.Pop();
            if (frame.Screen == LauncherScreen.Home)
            {
                home = frame;
            }
        }

        if (home is null)
        {
            return;
        }

        Screen = home.Screen;
        Targets = home.Targets;
        Index = home.Index;
    }

    public static IReadOnlyList<FocusTarget> DefaultTargets(LauncherScreen screen) => screen switch
    {
        LauncherScreen.Plex =>
        [
            new("plex-install", "Download Plex HTPC", 0, 0),
            new("plex-web", "Open Plex Web", 1, 0),
            new("back", "Back", 2, 0),
        ],
        LauncherScreen.Games => [new("search", "Search", 0, 0)],
        LauncherScreen.Status =>
        [
            new("status-refresh", "Save report", 0, 0),
            new("back", "Back", 1, 0),
        ],
        LauncherScreen.Settings => SettingsMenu,
        LauncherScreen.System =>
        [
            new("settings-check", "Check for updates", 0, 0),
            new("back", "Back", 1, 0),
        ],
        _ => HomeTargets,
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

    private sealed record Frame(LauncherScreen Screen, int Index, IReadOnlyList<FocusTarget> Targets);
}
