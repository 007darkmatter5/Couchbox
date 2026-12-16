using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>What has the highlight on the Controller map page.</summary>
public enum MapFocusKind
{
    Chip,
    Spot,
    Reset,
    Picker,
}

/// <summary>One line of the list beside the picture: "A: right button (Xbox B)".</summary>
public sealed record MapLine(string ButtonId, string Text);

public enum PickerState
{
    /// <summary>Plugged in or on, right now.</summary>
    Connected,

    /// <summary>Not here now, but it has a saved map: it can be looked at and reset.</summary>
    SavedOnly,

    /// <summary>Paired over Bluetooth but switched off: shown, not selectable.</summary>
    PairedOff,
}

/// <summary>One controller of the picker row. <see cref="Key"/> is null for a paired controller that is off (games never saw it).</summary>
public sealed record PickerEntry(ControllerKey? Key, string Name, PickerState State, int Count, bool KnownToGames)
{
    public bool Selectable => State != PickerState.PairedOff;
}

/// <summary>
/// Retro Games, Controls: a row of the controllers the box sees, a row of system chips, the console's pad drawn with a spot for each
/// button you can set, and a line for each spot saying which button of that controller it reads. Enter on a spot waits for the next
/// button of the picked controller (it is taken by <see cref="TryCapture"/> before the launcher can use it); a button already used by
/// another spot of the same console swaps with it. The d-pad is drawn but never set. Back (remote or Esc) cancels a wait, or else
/// leaves; so does the page's 10 seconds. Only this page's own maps change: the launcher's buttons and the leave-a-game buttons are not touched.
/// </summary>
public sealed class ControllerMapViewModel : INavPage, IPadCapture, IClosablePage
{
    public const int WaitSeconds = 10;
    public const string ConnectText = "Connect a controller to set buttons.";
    public const string PressFirstText = "Press any button on this controller once, then pick the button again.";
    public const string NotConnectedText = "This controller is not connected. Turn it on to change its buttons.";
    public const string NothingPressedText = "Nothing pressed.";
    public const string CancelledText = "Cancelled.";
    public const string NotSavedText = "That could not be saved, so it only lasts until you leave this page.";
    public const string ResetLabel = "Reset";
    public const string NoSystemsText = "No systems to set up yet.";
    public const string NoControllerText = "No controller found. Plug one in or turn it on, and it shows up here.";
    public const string UnknownControllerText = "Games don't know this controller yet, so its buttons can't be set here.";
    public const string TurnOnText = "Turn it on to set its buttons.";
    public const string LimitsText = "Controllers of the same kind share one map. A controller can show up twice: once on a cable, once wireless.";

    private readonly ControllerMapStore _store;
    private readonly IControllerSource _source;
    private readonly Dictionary<(ControllerKey, string), ControllerMap> _maps = new();
    private readonly Dictionary<string, string> _lastSpot = new();
    private IReadOnlyList<string> _padIds = [];
    private IReadOnlyList<string> _pairedOff = [];
    private IReadOnlyList<ConnectedController> _connected = [];
    private ControllerKey? _selected;

    public ControllerMapViewModel(IReadOnlyList<GameSystem> systems, ControllerMapStore store, IControllerSource source, string? preselect, ControllerKey? preselectController = null)
    {
        _store = store;
        _source = source;
        Pads = ControllerPads.All.OrderBy(p => IndexIn(systems, p.SystemId)).Where(p => IndexIn(systems, p.SystemId) < int.MaxValue).ToList();
        SelectedIndex = Math.Max(0, Pads.ToList().FindIndex(p => p.SystemId == preselect));
        Focus = MapFocusKind.Chip;
        ChipIndex = SelectedIndex;
        _selected = preselectController;
        Refresh(source.Connected());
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

    /// <summary>Connected controllers first (the one on the lowest event number first), then ones with a saved map that are away, then paired ones that are off.</summary>
    public IReadOnlyList<PickerEntry> Entries { get; private set; } = [];

    public ControllerKey? SelectedKey => _selected;

    public PickerEntry? SelectedEntry => _selected is null ? null : Entries.FirstOrDefault(e => e.Key == _selected);

    /// <summary>Index into <see cref="Entries"/> of the entry the highlight is on (while <see cref="Focus"/> is Picker).</summary>
    public int PickerIndex { get; private set; }

    /// <summary>True when the picked controller's buttons can be set (or looked at): a controller games know.</summary>
    public bool CanMap => SelectedEntry is { Key: not null, KnownToGames: true } or { State: PickerState.SavedOnly };

    public ControllerMap? Map => Pad is { } pad && CanMap && _selected is { } key ? MapOf(key, pad) : null;

    private ControllerMap MapOf(ControllerKey key, SystemPad pad)
    {
        if (!_maps.TryGetValue((key, pad.SystemId), out var map))
        {
            map = _store.Get(key, pad.SystemId) ?? ControllerMap.StartFor(pad, key);
            _maps[(key, pad.SystemId)] = map;
        }

        return map;
    }

    public MapFocusKind Focus { get; private set; }

    public int ChipIndex { get; private set; }

    /// <summary>The button id the highlight is on (while <see cref="Focus"/> is Spot).</summary>
    public string? SpotId { get; private set; }

    /// <summary>The button id that is waiting for a press on the controller, or null.</summary>
    public string? Waiting { get; private set; }

    public string? Message { get; private set; }

    /// <summary>True while the picked controller is connected and the browser can see it (the page asks the browser about once a second).</summary>
    public bool PadReady => SelectedEntry is { State: PickerState.Connected, Key: { } key } && _padIds.Any(key.MatchesPadId);

    public bool Capturing => Waiting is not null;

    public string ResetText => Pad is { } pad ? ResetLabel + " " + pad.Name : ResetLabel;

    /// <summary>No typing on this page.</summary>
    public bool HandleText(string key) => false;

    /// <summary>One line per mappable spot: "A: right button (Xbox B)".</summary>
    public IReadOnlyList<MapLine> Lines =>
        Pad is { } pad && Map is { } map
            ? pad.Buttons.Select(b => new MapLine(b.Id, b.Label + ": " + ControllerPads.Position(map.PositionOf(b.Id))!.Text)).ToList()
            : [];

    // ---- the controllers --------------------------------------------------------------------

    private static string Normal(string name) => string.Join(' ', name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool Similar(string a, string b)
    {
        var x = Normal(a);
        var y = Normal(b);
        return x.Length > 0 && y.Length > 0 && (x == y || x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal));
    }

    /// <summary>
    /// The controllers the box sees now (the page asks about once a second). A controller that goes away mid-wait ends the wait; one
    /// that is picked and goes away with no saved map is dropped from the row and the first one is picked.
    /// </summary>
    public void Refresh(IReadOnlyList<ConnectedController> connected)
    {
        _connected = connected;
        _store.AdoptLegacy(connected.OrderBy(c => c.Event).FirstOrDefault()?.Key);
        var entries = new List<PickerEntry>();
        foreach (var c in connected.OrderBy(c => c.Event).ThenBy(c => c.Key.Name, StringComparer.Ordinal))
        {
            entries.Add(new PickerEntry(c.Key, c.Friendly, PickerState.Connected, c.Count, c.KnownToGames));
        }

        foreach (var record in _store.LoadAll())
        {
            if (!connected.Any(c => c.Key == record.Key))
            {
                entries.Add(new PickerEntry(record.Key, _source.FriendlyName(record.Key), PickerState.SavedOnly, 0, true));
            }
        }

        foreach (var name in _pairedOff)
        {
            // Already connected (the radio's name and the kernel's may differ a little): not listed twice.
            if (Normal(name).Length > 0 && !entries.Any(e => e.State == PickerState.Connected && (Similar(e.Name, name) || (e.Key is not null && Similar(e.Key.Name, name)))))
            {
                entries.Add(new PickerEntry(null, name, PickerState.PairedOff, 0, false));
            }
        }

        var changed = !entries.SequenceEqual(Entries);
        Entries = entries;
        var before = _selected;
        if (_selected is null || !Entries.Any(e => e.Key == _selected))
        {
            _selected = (Entries.FirstOrDefault(e => e.State == PickerState.Connected) ?? Entries.FirstOrDefault(e => e.Selectable))?.Key;
        }

        if (!Entries.Any(e => e.Selectable) && Focus == MapFocusKind.Picker)
        {
            Focus = MapFocusKind.Chip;
        }

        if (_selected != before)
        {
            changed = true;
            SpotId = null;
            if (Focus is MapFocusKind.Spot or MapFocusKind.Reset && !CanMap)
            {
                Focus = MapFocusKind.Chip;
            }
        }

        PickerIndex = Math.Clamp(PickerIndex, 0, Math.Max(0, Entries.Count - 1));
        if (Waiting is not null && !PadReady)
        {
            EndWait(SelectedEntry is { State: PickerState.Connected } ? PressFirstText : ConnectText);
        }
        else if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Paired controllers that are switched off (names), from the Bluetooth helper. Nothing else about them is kept.</summary>
    public void SetPairedOff(IReadOnlyList<string> names)
    {
        if (_pairedOff.SequenceEqual(names))
        {
            return;
        }

        _pairedOff = names;
        Refresh(_connected);
    }

    /// <summary>The browser's connected controllers (their ids, standard mapping only). If the picked one goes away mid-wait the wait ends.</summary>
    public void SetPadIds(IReadOnlyList<string> ids)
    {
        var was = PadReady;
        _padIds = ids;
        if (was != PadReady)
        {
            if (!PadReady && Waiting is not null)
            {
                EndWait(SelectedEntry is { State: PickerState.Connected } ? PressFirstText : ConnectText);
            }
            else
            {
                Changed?.Invoke();
            }
        }
    }

    private IReadOnlyList<int> Selectable => Entries.Select((e, i) => (e, i)).Where(p => p.e.Selectable).Select(p => p.i).ToList();

    private void ChooseController(int entryIndex)
    {
        if (entryIndex < 0 || entryIndex >= Entries.Count || !Entries[entryIndex].Selectable)
        {
            return;
        }

        _selected = Entries[entryIndex].Key;
        PickerIndex = entryIndex;
        SpotId = null;
    }

    // ---- capture --------------------------------------------------------------------------

    /// <summary>
    /// A controller button went down while a wait is on. Buttons 0 to 11 of the picked controller are taken (and never reach the
    /// launcher). The d-pad is ignored but still not passed on, and so is any button of another controller. The Guide button (16) is
    /// not taken: it goes Home as always. False means the launcher may use it.
    /// </summary>
    public bool TryCapture(int index, string? padId)
    {
        if (Waiting is not { } buttonId || Pad is not { } pad || Map is not { } map || _selected is not { } key)
        {
            return false;
        }

        if (index == 16)
        {
            return false;
        }

        if (!key.MatchesPadId(padId) || ControllerPads.PositionOfIndex(index) is not { } place)
        {
            return true;
        }

        map.Set(buttonId, place.Name);
        var saved = _store.Save(key, map);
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
            case MapFocusKind.Picker:
                ChooseController(PickerIndex);
                break;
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
        if (Pad is not { } pad || Map is not { } map || _selected is not { } key)
        {
            return;
        }

        map.Reset();
        var saved = _store.Save(key, map);
        Message = SelectedEntry!.Name + " " + pad.Name + " is back to the standard layout." + (saved ? string.Empty : " " + NotSavedText);
    }

    private void BeginWait(string buttonId)
    {
        if (Pad is not { } pad || pad.Find(buttonId) is not { } button || !CanMap)
        {
            return;
        }

        SpotId = buttonId;
        Focus = MapFocusKind.Spot;
        if (!PadReady)
        {
            Message = SelectedEntry is { State: PickerState.Connected } ? PressFirstText : NotConnectedText;
            return;
        }

        Waiting = buttonId;
        Message = "Press the button on " + SelectedEntry!.Name + " for " + pad.Name + " " + button.Label + ". Back on the remote cancels.";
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
            case MapFocusKind.Picker:
                var order = Selectable;
                var at = order.ToList().IndexOf(PickerIndex);
                if (command == NavCommand.Left && at > 0)
                {
                    PickerIndex = order[at - 1];
                }
                else if (command == NavCommand.Right && at >= 0 && at < order.Count - 1)
                {
                    PickerIndex = order[at + 1];
                }
                else if (command == NavCommand.Down)
                {
                    Focus = MapFocusKind.Chip;
                    ChipIndex = SelectedIndex;
                }

                break;
            case MapFocusKind.Chip:
                if (command == NavCommand.Left)
                {
                    ChipIndex = Math.Max(0, ChipIndex - 1);
                }
                else if (command == NavCommand.Right)
                {
                    ChipIndex = Math.Min(Pads.Count - 1, ChipIndex + 1);
                }
                else if (command == NavCommand.Up && Entries.Any(e => e.Selectable))
                {
                    Focus = MapFocusKind.Picker;
                    var selected = Entries.ToList().FindIndex(e => e.Key is not null && e.Key == _selected);
                    PickerIndex = selected >= 0 ? selected : Selectable[0];
                }
                else if (command == NavCommand.Down && CanMap)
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

    /// <summary>A click on a controller of the picker row (an index into <see cref="Entries"/>).</summary>
    public void ClickEntry(int index)
    {
        if (Waiting is not null || index < 0 || index >= Entries.Count || !Entries[index].Selectable)
        {
            return;
        }

        Message = null;
        Focus = MapFocusKind.Picker;
        ChooseController(index);
        Changed?.Invoke();
    }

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
