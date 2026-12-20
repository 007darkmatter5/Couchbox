using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Weather;

public enum FinderStage
{
    /// <summary>The ZIP number pad (the first thing shown).</summary>
    Zip,

    /// <summary>The on-screen keyboard for a town name.</summary>
    Name,

    /// <summary>Several places matched: pick one.</summary>
    Results,
}

/// <summary>
/// "Add a location" for a TV: a ZIP number pad (driven by arrows and OK), a button for the on-screen keyboard (town name), and a list when
/// several towns match. Used by the first-launch card and by Weather settings. Never needs a physical keyboard (one works, too).
/// </summary>
public sealed class PlaceFinder
{
    public const int PadRows = 4;
    public const int PadColumns = 3;

    private static readonly string[][] Pad =
    [
        ["1", "2", "3"],
        ["4", "5", "6"],
        ["7", "8", "9"],
        ["⌫", "0", "Go"],
    ];

    private readonly GeocodingService _geo;
    private IReadOnlyList<GeoPlace> _results = [];

    public PlaceFinder(GeocodingService geo) => _geo = geo;

    public event Action? Changed;

    /// <summary>A place was chosen.</summary>
    public event Action<GeoPlace>? Picked;

    public FinderStage Stage { get; private set; } = FinderStage.Zip;

    public string Zip { get; private set; } = string.Empty;

    /// <summary>Pad focus: rows 0-3 of the pad, then row 4 = the "Search by town name" button.</summary>
    public int Row { get; private set; }

    public int Column { get; private set; } = 1;

    public KeyboardModel? Keyboard { get; private set; }

    public IReadOnlyList<GeoPlace> Results => _results;

    public int ResultIndex { get; private set; }

    public bool Busy { get; private set; }

    public string? Message { get; private set; }

    public static IReadOnlyList<string> PadLabels(int row) => Pad[row];

    public bool NameButtonFocused => Stage == FinderStage.Zip && Row == PadRows;

    public void Reset()
    {
        Stage = FinderStage.Zip;
        Zip = string.Empty;
        Row = 0;
        Column = 1;
        Keyboard = null;
        _results = [];
        Message = null;
        Busy = false;
        Changed?.Invoke();
    }

    /// <summary>True when Back would leave the finder (nothing typed, on the first stage): the owner decides what that means.</summary>
    public bool AtRoot => Stage == FinderStage.Zip && Keyboard is null && Zip.Length == 0 && !Busy;

    public bool Handle(NavCommand command)
    {
        if (Busy)
        {
            return true;
        }

        if (Keyboard is { } keyboard)
        {
            var outcome = keyboard.Apply(command);
            if (outcome == KeyboardOutcome.Done)
            {
                var text = keyboard.Text;
                Keyboard = null;
                Stage = FinderStage.Name;
                _ = SearchAsync(text);
            }
            else if (outcome == KeyboardOutcome.Cancelled)
            {
                Keyboard = null;
                Stage = FinderStage.Zip;
            }

            Changed?.Invoke();
            return true;
        }

        switch (Stage)
        {
            case FinderStage.Results:
                return HandleResults(command);
            default:
                return HandlePad(command);
        }
    }

    private bool HandleResults(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                ResultIndex = Math.Max(0, ResultIndex - 1);
                break;
            case NavCommand.Down:
                ResultIndex = Math.Min(_results.Count - 1, ResultIndex + 1);
                break;
            case NavCommand.Select:
                if (ResultIndex >= 0 && ResultIndex < _results.Count)
                {
                    Picked?.Invoke(_results[ResultIndex]);
                }

                return true;
            case NavCommand.Back:
                Stage = FinderStage.Zip;
                Message = null;
                break;
            default:
                return true;
        }

        Changed?.Invoke();
        return true;
    }

    private bool HandlePad(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
                if (Row < PadRows)
                {
                    Column = Math.Max(0, Column - 1);
                }

                break;
            case NavCommand.Right:
                if (Row < PadRows)
                {
                    Column = Math.Min(PadColumns - 1, Column + 1);
                }

                break;
            case NavCommand.Up:
                Row = Math.Max(0, Row - 1);
                break;
            case NavCommand.Down:
                Row = Math.Min(PadRows, Row + 1);
                break;
            case NavCommand.Select:
                PressFocused();
                break;
            case NavCommand.Back:
                if (Zip.Length > 0)
                {
                    Zip = Zip[..^1];
                    Message = null;
                    break;
                }

                return false;
            default:
                return true;
        }

        Changed?.Invoke();
        return true;
    }

    public void Click(int row, int column)
    {
        if (Busy || Stage != FinderStage.Zip || Keyboard is not null)
        {
            return;
        }

        Row = row;
        Column = Math.Clamp(column, 0, PadColumns - 1);
        PressFocused();
        Changed?.Invoke();
    }

    /// <summary>A click or touch on a key of the on-screen keyboard.</summary>
    public void ClickKey(int row, int column)
    {
        if (Keyboard is not { } keyboard || Busy)
        {
            return;
        }

        var outcome = keyboard.Click(row, column);
        if (outcome == KeyboardOutcome.Done)
        {
            var text = keyboard.Text;
            Keyboard = null;
            Stage = FinderStage.Name;
            _ = SearchAsync(text);
        }
        else if (outcome == KeyboardOutcome.Cancelled)
        {
            Keyboard = null;
        }

        Changed?.Invoke();
    }

    public void ClickResult(int index)
    {
        if (Stage == FinderStage.Results && index >= 0 && index < _results.Count)
        {
            ResultIndex = index;
            Picked?.Invoke(_results[index]);
        }
    }

    private void PressFocused()
    {
        if (Row == PadRows)
        {
            Keyboard = new KeyboardModel("Town name, or Town, ST", string.Empty, numeric: false, secret: false, allowReveal: false, maxLength: 40);
            Message = null;
            return;
        }

        var key = Pad[Row][Column];
        switch (key)
        {
            case "⌫":
                if (Zip.Length > 0)
                {
                    Zip = Zip[..^1];
                }

                Message = null;
                break;
            case "Go":
                if (Zip.Length != 5)
                {
                    Message = GeocodingService.BadZipText;
                }
                else
                {
                    _ = SearchAsync(Zip);
                }

                break;
            default:
                if (Zip.Length < 5)
                {
                    Zip += key;
                }

                Message = null;
                if (Zip.Length == 5)
                {
                    // The fifth digit moves the highlight to Go, so one more OK looks it up.
                    Row = 3;
                    Column = 2;
                }

                break;
        }
    }

    /// <summary>A physical keyboard: digits and Backspace on the pad, letters when the keyboard is open.</summary>
    public bool HandleText(string key)
    {
        if (Busy)
        {
            return true;
        }

        if (Keyboard is { } keyboard)
        {
            var used = keyboard.TypeFromKeyboard(key);
            if (keyboard.Outcome == KeyboardOutcome.Done)
            {
                var text = keyboard.Text;
                Keyboard = null;
                Stage = FinderStage.Name;
                _ = SearchAsync(text);
            }

            Changed?.Invoke();
            return used;
        }

        if (Stage != FinderStage.Zip)
        {
            return false;
        }

        if (key.Length == 1 && char.IsAsciiDigit(key[0]) && Zip.Length < 5)
        {
            Zip += key;
            Message = null;
            if (Zip.Length == 5)
            {
                // Like the pad: the fifth digit puts the highlight on Go.
                Row = 3;
                Column = 2;
            }
        }
        else if (key == "Backspace" && Zip.Length > 0)
        {
            Zip = Zip[..^1];
        }
        else if (key == "Enter" && Zip.Length == 5)
        {
            _ = SearchAsync(Zip);
        }
        else
        {
            return false;
        }

        Changed?.Invoke();
        return true;
    }

    public async Task SearchAsync(string text)
    {
        Busy = true;
        Message = "Looking it up…";
        Changed?.Invoke();
        var result = await _geo.SearchAsync(text);
        Busy = false;
        if (result.Places.Count == 1)
        {
            Message = null;
            Picked?.Invoke(result.Places[0]);
            return;
        }

        if (result.Places.Count > 1)
        {
            _results = result.Places;
            ResultIndex = 0;
            Stage = FinderStage.Results;
            Message = "Pick the right one.";
        }
        else
        {
            Message = result.Message;
            Stage = FinderStage.Zip;
        }

        Changed?.Invoke();
    }

    /// <summary>Called by the owner when the place was saved (or not): back to a clean pad.</summary>
    public void Done(string? message = null)
    {
        Reset();
        Message = message;
        Changed?.Invoke();
    }
}
