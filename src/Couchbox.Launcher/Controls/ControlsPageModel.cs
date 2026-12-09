using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Controls;

/// <summary>Which of the three Controls pages a <see cref="ControlsPageModel"/> drives.</summary>
public enum ControlsPageKind
{
    Menu,
    Mouse,
    Controller,
}

/// <summary>One line on a Controls page that the highlight can stop on.</summary>
public sealed record ControlsRow(string Label, string? Value, bool IsReset);

/// <summary>
/// Keys for the Controls pages. The Controls page has two buttons (a third, Leave a game, while Games is installed). The Mouse and Controller pages have one row per
/// button (Select steps its action forward, Left/Right step it back/forward) and a Reset to defaults button.
/// Every change is saved at once. Back is left to the launcher.
/// </summary>
public sealed class ControlsPageModel : INavPage
{
    public const string RefusedText = "Keep at least one button for Back or Select.";
    public const string DpadText = "D-pad: Moves the highlight";
    public const string MouseTitle = "Mouse buttons";
    public const string ControllerTitle = "Controller buttons";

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

    public const string LeaveGameTitle = "Leave a game";

    private readonly bool _gamesInstalled;

    /// <summary>The Controls menu has a third button, Leave a game, only while the Games app is installed.</summary>
    public ControlsPageModel(ControlsPageKind kind, ControlsStore store, LauncherNavigation nav, bool gamesInstalled = false)
    {
        Kind = kind;
        _store = store;
        _nav = nav;
        _gamesInstalled = gamesInstalled;
        Focus = kind == ControlsPageKind.Menu ? Math.Clamp(nav.ControlsIndex, 0, MenuCount - 1) : 0;
    }

    private int MenuCount => _gamesInstalled ? 3 : 2;

    public ControlsPageKind Kind { get; }

    public int Focus { get; private set; }

    /// <summary>Shown until the next move: the way-out rule refused a change.</summary>
    public string? Message { get; private set; }

    public event Action? Changed;

    public string Title => Kind switch
    {
        ControlsPageKind.Mouse => MouseTitle,
        ControlsPageKind.Controller => ControllerTitle,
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
                    .. _gamesInstalled ? [new ControlsRow(LeaveGameTitle, null, false)] : Array.Empty<ControlsRow>(),
                ],
                ControlsPageKind.Mouse =>
                [
                    .. MouseRows.Select(r => new ControlsRow(r.Label, Name(map.Get(r.Button)), false)),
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
    public IReadOnlyList<ControlCommand> Commands => ControlCommands.All(includeLeave: Kind == ControlsPageKind.Controller && _gamesInstalled);

    /// <summary>The fixed things no row changes. Only the pad page has a D-pad.</summary>
    public string? CommandsNote => Kind == ControlsPageKind.Controller ? ControlCommands.FixedText : null;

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
                _ => LauncherScreen.GameSettings,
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
