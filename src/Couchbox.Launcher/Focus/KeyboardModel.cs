namespace Couchbox.Launcher.Focus;

public enum KeyboardLayout
{
    Letters,
    Symbols,
    Numeric,
}

public enum KeyAction
{
    Char,
    Backspace,
    Shift,
    Symbols,
    Letters,
    Space,
    Reveal,
    Done,
}

public sealed record KeyboardKey(string Label, KeyAction Action, char Value = '\0');

public enum KeyboardOutcome
{
    /// <summary>Still open.</summary>
    None,

    /// <summary>Done: use <see cref="KeyboardModel.Text"/>.</summary>
    Done,

    /// <summary>Esc: close and keep the field's old value.</summary>
    Cancelled,
}

/// <summary>
/// An on-screen keyboard you drive with arrows, Enter and Esc. The text being typed is its own
/// copy; the field only changes when the person chooses Done.
/// </summary>
public sealed class KeyboardModel
{
    private const int DefaultMaxLength = 64;

    private KeyboardLayout _layout;

    /// <param name="allowReveal">False for a password that must never be shown: no Show key at all.</param>
    /// <param name="maxLength">How many characters the field takes.</param>
    public KeyboardModel(string label, string initial, bool numeric, bool secret, bool allowReveal = true, int maxLength = DefaultMaxLength)
    {
        Label = label;
        Text = initial;
        Secret = secret;
        AllowReveal = allowReveal;
        MaxLength = maxLength;
        Numeric = numeric;
        _layout = numeric ? KeyboardLayout.Numeric : KeyboardLayout.Letters;
    }

    public string Label { get; }

    public string Text { get; private set; }

    public bool Numeric { get; }

    /// <summary>A password: shown as dots unless Show is on.</summary>
    public bool Secret { get; }

    public bool AllowReveal { get; }

    public int MaxLength { get; }

    public bool Revealed { get; private set; }

    public bool Shift { get; private set; }

    public KeyboardLayout Layout => _layout;

    public int Row { get; private set; }

    public int Column { get; private set; }

    public KeyboardOutcome Outcome { get; private set; }

    /// <summary>What the typed-text line shows.</summary>
    public string Display => Secret && !Revealed ? new string('•', Text.Length) : Text;

    public IReadOnlyList<IReadOnlyList<KeyboardKey>> Rows => BuildRows();

    public KeyboardKey Focused => Rows[Row][Column];

    /// <summary>Arrows move over the keys. Select presses one. Back cancels.</summary>
    public KeyboardOutcome Apply(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
                Column = Math.Max(0, Column - 1);
                break;
            case NavCommand.Right:
                Column = Math.Min(Rows[Row].Count - 1, Column + 1);
                break;
            case NavCommand.Up:
                Row = Math.Max(0, Row - 1);
                ClampColumn();
                break;
            case NavCommand.Down:
                Row = Math.Min(Rows.Count - 1, Row + 1);
                ClampColumn();
                break;
            case NavCommand.Select:
                Press(Focused);
                break;
            case NavCommand.Back:
                Outcome = KeyboardOutcome.Cancelled;
                break;
        }

        return Outcome;
    }

    /// <summary>Put the highlight on a key (a mouse click) and press it.</summary>
    public KeyboardOutcome Click(int row, int column)
    {
        if (row >= 0 && row < Rows.Count && column >= 0 && column < Rows[row].Count)
        {
            Row = row;
            Column = column;
            Press(Focused);
        }

        return Outcome;
    }

    /// <summary>A key from a physical keyboard. Returns true if it was used.</summary>
    public bool TypeFromKeyboard(string key)
    {
        if (key == "Backspace")
        {
            Backspace();
            return true;
        }

        if (key.Length == 1 && Accepts(key[0]))
        {
            Append(key[0]);
            return true;
        }

        return false;
    }

    private void Press(KeyboardKey key)
    {
        switch (key.Action)
        {
            case KeyAction.Char:
                Append(Shift && char.IsLetter(key.Value) ? char.ToUpperInvariant(key.Value) : key.Value);
                break;
            case KeyAction.Space:
                Append(' ');
                break;
            case KeyAction.Backspace:
                Backspace();
                break;
            case KeyAction.Shift:
                Shift = !Shift;
                break;
            case KeyAction.Symbols:
                SwitchTo(KeyboardLayout.Symbols);
                break;
            case KeyAction.Letters:
                SwitchTo(KeyboardLayout.Letters);
                break;
            case KeyAction.Reveal:
                Revealed = AllowReveal && !Revealed;
                break;
            case KeyAction.Done:
                Outcome = KeyboardOutcome.Done;
                break;
        }
    }

    private bool Accepts(char c) =>
        Numeric ? c is (>= '0' and <= '9') or '.' : c is >= ' ' and <= '~';

    private void Append(char c)
    {
        if (Text.Length < MaxLength)
        {
            Text += c;
        }
    }

    private void Backspace()
    {
        if (Text.Length > 0)
        {
            Text = Text[..^1];
        }
    }

    private void SwitchTo(KeyboardLayout layout)
    {
        _layout = layout;
        Row = Math.Min(Row, Rows.Count - 1);
        ClampColumn();
    }

    private void ClampColumn() => Column = Math.Min(Column, Rows[Row].Count - 1);

    private static KeyboardKey Ch(char c) => new(c.ToString(), KeyAction.Char, c);

    private static KeyboardKey[] Chars(string text) => text.Select(Ch).ToArray();

    private IReadOnlyList<IReadOnlyList<KeyboardKey>> BuildRows()
    {
        var backspace = new KeyboardKey("⌫", KeyAction.Backspace);
        var done = new KeyboardKey("Done", KeyAction.Done);
        if (_layout == KeyboardLayout.Numeric)
        {
            return
            [
                Chars("123"),
                Chars("456"),
                Chars("789"),
                [Ch('.'), Ch('0'), backspace],
                [done],
            ];
        }

        var bottom = new List<KeyboardKey>
        {
            _layout == KeyboardLayout.Letters
                ? new KeyboardKey("?123", KeyAction.Symbols)
                : new KeyboardKey("ABC", KeyAction.Letters),
            new KeyboardKey("Space", KeyAction.Space),
        };
        if (Secret && AllowReveal)
        {
            bottom.Add(new KeyboardKey(Revealed ? "Hide" : "Show", KeyAction.Reveal));
        }

        bottom.Add(done);

        if (_layout == KeyboardLayout.Symbols)
        {
            return
            [
                Chars("1234567890"),
                Chars("!@#$%^&*()"),
                Chars("-_=+[]{}\\|"),
                [.. Chars(";:'\",./?"), backspace],
                Chars("<>`~"),
                bottom,
            ];
        }

        var shift = new KeyboardKey(Shift ? "⇧ ON" : "⇧", KeyAction.Shift);
        return
        [
            Chars("1234567890"),
            Chars(Shift ? "QWERTYUIOP" : "qwertyuiop"),
            Chars(Shift ? "ASDFGHJKL" : "asdfghjkl"),
            [shift, .. Chars(Shift ? "ZXCVBNM" : "zxcvbnm"), backspace],
            bottom,
        ];
    }
}
