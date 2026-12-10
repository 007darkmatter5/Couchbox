using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>What has the highlight on the Controller map page.</summary>
public enum MapFocusKind
{
    Chip,
    Spot,
    Reset,
}

/// <summary>One line of the list beside the picture: "A: right button (Xbox B)".</summary>
public sealed record MapLine(string ButtonId, string Text);

/// <summary>
/// Retro Games, Controls: a row of system chips, the console's pad drawn with a spot for each button you can set, and a line for
/// each spot saying which button of your controller it reads. Enter on a spot waits for the next controller button (it is taken
/// by <see cref="TryCapture"/> before the launcher can use it); a button already used by another spot of the same console swaps
/// with it. The d-pad is drawn but never set. Back (remote or Esc) cancels a wait, or else leaves; so does the page's 10 seconds.
/// Only this page's own map changes: the launcher's buttons and the leave-a-game buttons are not touched.
/// </summary>
public sealed class ControllerMapViewModel : INavPage, IPadCapture
{
    public const int WaitSeconds = 10;
    public const string ConnectText = "Connect a controller to set buttons.";
    public const string NothingPressedText = "Nothing pressed.";
    public const string CancelledText = "Cancelled.";
    public const string NotSavedText = "That could not be saved, so it only lasts until you leave this page.";
    public const string ResetLabel = "Reset";
    public const string NoSystemsText = "No systems to set up yet.";

    private readonly ControllerMapStore _store;
    private readonly Dictionary<string, ControllerMap> _maps = new();
    private readonly Dictionary<string, string> _lastSpot = new();

    public ControllerMapViewModel(IReadOnlyList<GameSystem> systems, ControllerMapStore store, string? preselect)
    {
        _store = store;
        Pads = ControllerPads.All.OrderBy(p => IndexIn(systems, p.SystemId)).Where(p => IndexIn(systems, p.SystemId) < int.MaxValue).ToList();
        foreach (var pad in Pads)
        {
            _maps[pad.SystemId] = store.Get(pad.SystemId) ?? new ControllerMap(pad);
        }

        SelectedIndex = Math.Max(0, Pads.ToList().FindIndex(p => p.SystemId == preselect));
        Focus = MapFocusKind.Chip;
        ChipIndex = SelectedIndex;
    }

    private static int IndexIn(IReadOnlyList<GameSystem> systems, string id)
    {
        for (var i = 0; i < systems.Count; i++)
        {
            if (systems[i].Id == id)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    public event Action? Changed;

    /// <summary>A wait began (the page starts its 10 second timer) or ended (it stops it).</summary>
    public event Action<bool>? WaitChanged;

    /// <summary>The systems that have a picture, in the catalog's order.</summary>
    public IReadOnlyList<SystemPad> Pads { get; }

    public int SelectedIndex { get; private set; }

    public SystemPad? Pad => Pads.Count == 0 ? null : Pads[SelectedIndex];

    public ControllerMap? Map => Pad is { } pad ? _maps[pad.SystemId] : null;

    public MapFocusKind Focus { get; private set; }

    public int ChipIndex { get; private set; }

    /// <summary>The button id the highlight is on (while <see cref="Focus"/> is Spot).</summary>
    public string? SpotId { get; private set; }

    /// <summary>The button id that is waiting for a press on the controller, or null.</summary>
    public string? Waiting { get; private set; }

    public string? Message { get; private set; }

    /// <summary>True while a standard-mapped controller is connected (the page asks the browser about once a second).</summary>
    public bool PadReady { get; private set; }

    public bool Capturing => Waiting is not null;

    public string ResetText => Pad is { } pad ? ResetLabel + " " + pad.Name : ResetLabel;

    /// <summary>No typing on this page.</summary>
    public bool HandleText(string key) => false;

    /// <summary>One line per mappable spot: "A: right button (Xbox B)".</summary>
    public IReadOnlyList<MapLine> Lines =>
        Pad is { } pad && Map is { } map
            ? pad.Buttons.Select(b => new MapLine(b.Id, b.Label + ": " + ControllerPads.Position(map.PositionOf(b.Id))!.Text)).ToList()
            : [];

    /// <summary>The page asks the browser whether a standard controller is connected. If it goes away mid-wait the wait ends.</summary>
    public void SetPadReady(bool ready)
    {
        if (PadReady == ready)
        {
            return;
        }

        PadReady = ready;
        if (!ready && Waiting is not null)
        {
            EndWait(ConnectText);
        }
        else
        {
            Changed?.Invoke();
        }
    }

    // ---- capture --------------------------------------------------------------------------

    /// <summary>
    /// A controller button went down while a wait is on. Buttons 0 to 11 are taken (and never reach the launcher). The d-pad is ignored
    /// but still not passed on. The Guide button (16) is not taken: it goes Home as always. False means the launcher may use it.
    /// </summary>
    public bool TryCapture(int index, string? padId)
    {
        if (Waiting is not { } buttonId || Pad is not { } pad || Map is not { } map)
        {
            return false;
        }

        if (index == 16)
        {
            return false;
        }

        if (ControllerPads.PositionOfIndex(index) is not { } place)
        {
            return true;
        }

        map.Set(buttonId, place.Name);
        var saved = _store.Save(map);
        var label = pad.Name + " " + pad.Find(buttonId)!.Label;
        _lastSpot[pad.SystemId] = buttonId;
        EndWait(label + " is now your " + place.Text + ".", saved ? null : NotSavedText);
        return true;
    }

    private void EndWait(string message, string? extra = null)
    {
        Waiting = null;
        Message = extra is null ? message : message + " " + extra;
        WaitChanged?.Invoke(false);
        Changed?.Invoke();
    }

    /// <summary>The 10 seconds ran out.</summary>
    public void TimeOut()
    {
        if (Waiting is not null)
        {
            EndWait(NothingPressedText);
        }
    }

    // ---- input ----------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        if (Waiting is not null)
        {
            // Only Back does anything while waiting; the rest is ignored (and still ours), and the prompt stays.
            if (command == NavCommand.Back)
            {
                EndWait(CancelledText);
            }

            return true;
        }

        Message = null;

        var used = true;
        switch (command)
        {
            case NavCommand.Back:
                return false;
            case NavCommand.Select:
                Press();
                break;
            case NavCommand.Left:
            case NavCommand.Right:
            case NavCommand.Up:
            case NavCommand.Down:
                Move(command);
                break;
            default:
                used = false;
                break;
        }

        Changed?.Invoke();
        return used;
    }

    private void Press()
    {
        switch (Focus)
        {
            case MapFocusKind.Chip:
                Choose(ChipIndex);
                break;
            case MapFocusKind.Reset:
                ResetSelected();
                break;
            default:
                if (SpotId is { } id)
                {
                    BeginWait(id);
                }

                break;
        }
    }

    private void Choose(int index)
    {
        if (index >= 0 && index < Pads.Count)
        {
            SelectedIndex = index;
            ChipIndex = index;
            SpotId = null;
        }
    }

    private void ResetSelected()
    {
        if (Pad is not { } pad || Map is not { } map)
        {
            return;
        }

        map.Reset();
        var saved = _store.Save(map);
        Message = pad.Name + " is back to the standard layout." + (saved ? string.Empty : " " + NotSavedText);
    }

    private void BeginWait(string buttonId)
    {
        if (Pad is not { } pad || pad.Find(buttonId) is not { } button)
        {
            return;
        }

        SpotId = buttonId;
        Focus = MapFocusKind.Spot;
        if (!PadReady)
        {
            Message = ConnectText;
            return;
        }

        Waiting = buttonId;
        Message = "Press the button on your controller for " + pad.Name + " " + button.Label + ". Back on the remote cancels.";
        WaitChanged?.Invoke(true);
    }

    private SystemButton? CurrentSpot => Pad?.Find(SpotId ?? string.Empty);

    private void Move(NavCommand command)
    {
        if (Pad is not { } pad)
        {
            return;
        }

        switch (Focus)
        {
            case MapFocusKind.Chip:
                if (command == NavCommand.Left)
                {
                    ChipIndex = Math.Max(0, ChipIndex - 1);
                }
                else if (command == NavCommand.Right)
                {
                    ChipIndex = Math.Min(Pads.Count - 1, ChipIndex + 1);
                }
                else if (command == NavCommand.Down)
                {
                    Focus = MapFocusKind.Spot;
                    SpotId = EnterSpot(pad);
                }

                break;
            case MapFocusKind.Reset:
                if (command == NavCommand.Up)
                {
                    Focus = MapFocusKind.Spot;
                    SpotId = EnterSpot(pad);
                }

                break;
            default:
                var from = CurrentSpot;
                if (from is null)
                {
                    SpotId = EnterSpot(pad);
                    break;
                }

                var next = Nearest(pad, from, command);
                if (next is not null)
                {
                    SpotId = next.Id;
                }
                else if (command == NavCommand.Up)
                {
                    _lastSpot[pad.SystemId] = from.Id;
                    Focus = MapFocusKind.Chip;
                    ChipIndex = SelectedIndex;
                }
                else if (command == NavCommand.Down)
                {
                    _lastSpot[pad.SystemId] = from.Id;
                    Focus = MapFocusKind.Reset;
                }

                break;
        }
    }

    // Coming down from the chips or up from Reset: the spot you were on, else the pad's entry spot, else the top-most one (left-most first).
    private string EnterSpot(SystemPad pad) =>
        _lastSpot.TryGetValue(pad.SystemId, out var last) && pad.Find(last) is not null
            ? last
            : pad.EntryId is { } entry && pad.Find(entry) is not null ? entry : pad.Buttons.OrderBy(b => b.Y).ThenBy(b => b.X).First().Id;

    /// <summary>The spot that lies in the direction, preferring the ones straight ahead. Every spot can be reached.</summary>
    private static SystemButton? Nearest(SystemPad pad, SystemButton from, NavCommand command)
    {
        return Neighbor(pad, from.Id, command);
    }

    /// <summary>The spot next to this one in the direction (null: none; the highlight then leaves for the chips or Reset).</summary>
    public static SystemButton? Neighbor(SystemPad pad, string fromId, NavCommand command)
    {
        if (pad.Find(fromId) is not { } from)
        {
            return null;
        }

        SystemButton? best = null;
        var bestScore = double.MaxValue;
        foreach (var strict in new[] { true, false })
        {
            foreach (var other in pad.Buttons)
            {
                if (other.Id == from.Id)
                {
                    continue;
                }

                var dx = other.X - from.X;
                var dy = other.Y - from.Y;
                var (primary, side) = command switch
                {
                    NavCommand.Left => (-dx, Math.Abs(dy)),
                    NavCommand.Right => (dx, Math.Abs(dy)),
                    NavCommand.Up => (-dy, Math.Abs(dx)),
                    _ => (dy, Math.Abs(dx)),
                };
                if (primary <= 1 || (strict && primary < side / 2))
                {
                    continue;
                }

                var score = primary + (2 * side);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = other;
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    // ---- mouse ----------------------------------------------------------------------------

    /// <summary>A click on a system chip.</summary>
    public void ClickChip(int index)
    {
        if (Waiting is not null || index < 0 || index >= Pads.Count)
        {
            return;
        }

        Message = null;
        Focus = MapFocusKind.Chip;
        ChipIndex = index;
        Choose(index);
        Changed?.Invoke();
    }

    /// <summary>A click on a spot of the picture (or its line): the same as Enter on it.</summary>
    public void ClickSpot(string buttonId)
    {
        if (Waiting is not null || Pad?.Find(buttonId) is null)
        {
            return;
        }

        Message = null;
        BeginWait(buttonId);
        Changed?.Invoke();
    }

    /// <summary>A click on Reset.</summary>
    public void ClickReset()
    {
        if (Waiting is not null)
        {
            return;
        }

        Focus = MapFocusKind.Reset;
        ResetSelected();
        Changed?.Invoke();
    }

    /// <summary>The page is closing: no wait outlives it.</summary>
    public void Close()
    {
        if (Waiting is not null)
        {
            Waiting = null;
            WaitChanged?.Invoke(false);
        }
    }
}

/// <summary>How long the Controller map waits for a button (tests use a short one). Not registered: the page uses 10 seconds.</summary>
public sealed record ControllerWaitOptions(TimeSpan Timeout);
