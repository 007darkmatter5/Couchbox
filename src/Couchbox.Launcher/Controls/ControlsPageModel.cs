using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Controls;

/// <summary>Which of the three Controls pages a <see cref="ControlsPageModel"/> drives.</summary>
public enum ControlsPageKind
{
    Menu,
    Mouse,
    Controller,
    Remote,
}

/// <summary>One line on a Controls page that the highlight can stop on.</summary>
public sealed record ControlsRow(string Label, string? Value, bool IsReset);

/// <summary>
/// Keys for the Controls pages. The Controls page has two buttons. The Mouse and Controller pages have one row per
/// button (Select steps its action forward, Left/Right step it back/forward) and a Reset to defaults button.
/// Every change is saved at once. Back is left to the launcher.
/// </summary>
public sealed class ControlsPageModel : INavPage, IRemoteLearning
{
    public const string RefusedText = "Keep at least one button for Back or Select.";
    public const string DpadText = "D-pad: Moves the highlight";
    public const string MouseTitle = "Mouse buttons";
    public const string ControllerTitle = "Controller buttons";
    public const string RemoteTitle = "Remote buttons";
    public const string RemoteRefusedText = "Keep at least one button for Back or Home.";
    public const string RemotePrompt = "Press a button on the remote to find it in the list.";
    public const string RemoteNote = "The arrows and OK always work. This is for the TV remote and Bluetooth remotes, in these menus only (not in a game).";
    public const string RemoteUnsupportedText = "That button can't be used: the remote doesn't say which button it is.";
    public const string RemoteFullText = "Too many extra buttons are saved. Use Reset to defaults to start again.";

    private static readonly ControlAction[] Cycle = [.. ControlCommands.Actions];

    /// <summary>The mouse rows and their words; the computer page uses the same ones.</summary>
    public static readonly (MouseButton Button, string Label)[] MouseRows =
    [
        (MouseButton.Left, "Left click"),
        (MouseButton.Right, "Right click"),
        (MouseButton.Middle, "Middle click"),
        (MouseButton.Back, "Back button (side)"),
        (MouseButton.Forward, "Forward button (side)"),
    ];

    public static readonly (PadButton Button, string Label)[] PadRows =
    [
        (PadButton.A, "A"),
        (PadButton.B, "B"),
        (PadButton.X, "X"),
        (PadButton.Y, "Y"),
        (PadButton.LB, "LB"),
        (PadButton.RB, "RB"),
        (PadButton.BackView, "Back / View"),
        (PadButton.Start, "Start"),
        (PadButton.Guide, "Guide"),
    ];

    private readonly ControlsStore _store;
    private readonly LauncherNavigation _nav;

    private readonly bool _gamesInstalled;

    /// <summary>The pad page lists the Leave a game combo (read-only) only while the Games app is installed. Retro Games settings live in Retro Games.</summary>
    public ControlsPageModel(ControlsPageKind kind, ControlsStore store, LauncherNavigation nav, bool gamesInstalled = false)
    {
        Kind = kind;
        _store = store;
        _nav = nav;
        _gamesInstalled = gamesInstalled;
        Focus = kind == ControlsPageKind.Menu ? Math.Clamp(nav.ControlsIndex, 0, MenuCount - 1) : 0;
    }

    private static int MenuCount => 3;

    public ControlsPageKind Kind { get; }

    public int Focus { get; private set; }

    /// <summary>Shown until the next move: the way-out rule refused a change.</summary>
    public string? Message { get; private set; }

    public event Action? Changed;

    public string Title => Kind switch
    {
        ControlsPageKind.Mouse => MouseTitle,
        ControlsPageKind.Controller => ControllerTitle,
        ControlsPageKind.Remote => RemoteTitle,
        _ => "Controls",
    };

    /// <summary>What the highlight can stop on, top to bottom. On a buttons page the last one is Reset to defaults.</summary>
    public IReadOnlyList<ControlsRow> Rows
    {
        get
        {
            var map = _store.Current;
            return Kind switch
            {
                ControlsPageKind.Menu =>
                [
                    new(MouseTitle, null, false),
                    new(ControllerTitle, null, false),
                    new(RemoteTitle, null, false),
                ],
                ControlsPageKind.Mouse =>
                [
                    .. MouseRows.Select(r => new ControlsRow(r.Label, Name(map.Get(r.Button)), false)),
                    new("Reset to defaults", null, true),
                ],
                ControlsPageKind.Remote =>
                [
                    .. RemoteButtons(map).Select(b => new ControlsRow(b.Label, map.GetRemote(b.Keys[0]).Name(), false)),
                    new("Reset to defaults", null, true),
                ],
                _ =>
                [
                    .. PadRows.Select(r => new ControlsRow(r.Label, Name(map.Get(r.Button)), false)),
                    new("Reset to defaults", null, true),
                ],
            };
        }
    }

    /// <summary>
    /// The "What each choice does" list beside the rows (read-only, never a focus stop). The pad page adds Leave a game while
    /// the Games app is installed, since that combo is made of pad buttons; the mouse page has only the five actions.
    /// </summary>
    public IReadOnlyList<ControlCommand> Commands => Kind == ControlsPageKind.Remote
        ? [.. RemoteActions.All.Select(a => new ControlCommand(a.Name(), a.Description()))]
        : ControlCommands.All(includeLeave: Kind == ControlsPageKind.Controller && _gamesInstalled);

    /// <summary>The fixed things no row changes. Only the pad page has a D-pad.</summary>
    public string? CommandsNote => Kind switch
    {
        ControlsPageKind.Controller => ControlCommands.FixedText,
        ControlsPageKind.Remote => RemoteNote,
        _ => null,
    };

    /// <summary>The last remote button pressed on the Remote buttons page, by name ("Channel up"); null until one is.</summary>
    public string? LastPressed { get; private set; }

    /// <summary>The Remote buttons page lists the keys of each button; the first one decides what the row shows.</summary>
    public static IReadOnlyList<RemoteButton> RemoteButtons(ControlsMap map) =>
    [
        .. RemoteKeys.Known.Select(b => new RemoteButton(b.Label, [.. b.Keys.Where(map.HasRemoteKey)])).Where(b => b.Keys.Length > 0),
        .. map.LearnedKeys.Select(k => new RemoteButton(RemoteKeys.Label(k), [k])),
    ];

    /// <inheritdoc />
    public void Pressed(string key)
    {
        Message = null;
        if (Kind != ControlsPageKind.Remote || RemoteKeys.IsFixed(key))
        {
            return;
        }

        var map = _store.Current;
        if (!map.HasRemoteKey(key))
        {
            if (!RemoteKeys.IsLearnable(key))
            {
                LastPressed = null;
                Message = RemoteUnsupportedText;
                Changed?.Invoke();
                return;
            }

            var copy = map.Clone();
            if (!copy.LearnRemote(key))
            {
                LastPressed = null;
                Message = RemoteFullText;
                Changed?.Invoke();
                return;
            }

            _store.Save(copy);
            map = copy;
        }

        LastPressed = RemoteKeys.Label(key);
        var rows = RemoteButtons(map);
        var index = rows.ToList().FindIndex(b => b.Keys.Contains(key));
        if (index >= 0)
        {
            Focus = index;
        }

        Changed?.Invoke();
    }

    public static string Name(ControlAction action) => action.ToString();

    public static string Text(ControlsRow row) => row.Value is null ? row.Label : row.Label + ": " + row.Value;

    public void FocusRow(int index)
    {
        Focus = Math.Clamp(index, 0, Rows.Count - 1);
        Changed?.Invoke();
    }

    /// <summary>A click or Select on a row.</summary>
    public void Press(int index)
    {
        Focus = Math.Clamp(index, 0, Rows.Count - 1);
        Message = null;
        Select();
        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        Message = null;
        var count = Rows.Count;
        switch (command)
        {
            case NavCommand.Up:
                Focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Down:
                Focus = Math.Min(count - 1, Focus + 1);
                break;
            case NavCommand.Left:
            case NavCommand.Right:
                if (Kind == ControlsPageKind.Menu || Rows[Focus].IsReset)
                {
                    // Two buttons, or the Reset button: the arrows just move.
                    Focus = Math.Clamp(Focus + (command == NavCommand.Left ? -1 : 1), 0, count - 1);
                }
                else
                {
                    Step(command == NavCommand.Right ? 1 : -1);
                }

                break;
            case NavCommand.Select:
                Select();
                break;
            default:
                // Back, Home and Menu are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    private void Select()
    {
        if (Kind == ControlsPageKind.Menu)
        {
            _nav.ControlsIndex = Focus;
            _nav.Go(Focus switch
            {
                0 => LauncherScreen.ControlsMouse,
                1 => LauncherScreen.ControlsController,
                _ => LauncherScreen.ControlsRemote,
            });
            return;
        }

        if (Rows[Focus].IsReset)
        {
            var copy = _store.Current.Clone();
            if (Kind == ControlsPageKind.Mouse)
            {
                copy.ResetMouse();
            }
            else if (Kind == ControlsPageKind.Remote)
            {
                copy.ResetRemote();
                LastPressed = null;
                Focus = 0;
            }
            else
            {
                copy.ResetController();
            }

            _store.Save(copy);
            return;
        }

        Step(1);
    }

    private void Step(int by)
    {
        var copy = _store.Current.Clone();
        bool ok;
        if (Kind == ControlsPageKind.Mouse)
        {
            var button = MouseRows[Focus].Button;
            ok = copy.TrySet(button, Next(copy.Get(button), by));
        }
        else if (Kind == ControlsPageKind.Remote)
        {
            var buttons = RemoteButtons(copy);
            if (Focus >= buttons.Count)
            {
                return;
            }

            var keys = buttons[Focus].Keys;
            var all = RemoteActions.All;
            var next = all[(all.ToList().IndexOf(copy.GetRemote(keys[0])) + by + all.Count) % all.Count];
            ok = copy.TrySetRemote(keys, next);
            if (!ok)
            {
                Message = RemoteRefusedText;
                return;
            }
        }
        else
        {
            var button = PadRows[Focus].Button;
            ok = copy.TrySet(button, Next(copy.Get(button), by));
        }

        if (ok)
        {
            _store.Save(copy);
        }
        else
        {
            Message = RefusedText;
        }
    }

    private static ControlAction Next(ControlAction current, int by)
    {
        var i = Array.IndexOf(Cycle, current);
        return Cycle[(i + by + Cycle.Length) % Cycle.Length];
    }
}
