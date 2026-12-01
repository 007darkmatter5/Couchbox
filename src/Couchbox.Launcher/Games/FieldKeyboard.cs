using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Games;

/// <summary>
/// One on-screen keyboard for every text field. Letters have Shift.
/// A second page has the characters a path or a share login needs.
/// The pad, a remote, and a keyboard all use these same keys.
/// </summary>
public sealed class FieldKeyboard
{
    public const string SymbolCharacters = "/\\:.-_&!@$#()'";
    private static readonly string[] LetterRows = ["qwertyuiop", "asdfghjkl", "zxcvbnm"];
    private static readonly string[] SymbolRows = ["/\\:.-_&!@$", "#()'123456", "7890"];

    private bool _shift;
    private bool _symbols;
    private int _index;

    public bool OnSymbols => _symbols;

    public void Reset()
    {
        _shift = false;
        _symbols = false;
        _index = 0;
    }

    public string CurrentId
    {
        get
        {
            var keys = Keys();
            return keys[Math.Clamp(_index, 0, keys.Count - 1)].Id;
        }
    }

    public void Focus(string id)
    {
        var keys = Keys();
        for (var i = 0; i < keys.Count; i++)
        {
            if (keys[i].Id == id)
            {
                _index = i;
                return;
            }
        }
    }

    public void Move(NavCommand command)
    {
        var keys = Keys();
        _index = LauncherNavigation.Move(keys, Math.Clamp(_index, 0, keys.Count - 1), command);
    }

    /// <summary>
    /// What the highlighted key does. A letter follows Shift.
    /// Shift and the symbols page change the board and type nothing.
    /// </summary>
    public KeyStroke Press()
    {
        var keys = Keys();
        var id = keys[Math.Clamp(_index, 0, keys.Count - 1)].Id["key:".Length..];
        if (id == "shift")
        {
            _shift = !_shift;
            return KeyStroke.None;
        }

        if (id == "symbols")
        {
            _symbols = !_symbols;
            _index = 0;
            return KeyStroke.None;
        }

        if (id == "delete")
        {
            return KeyStroke.Delete;
        }

        if (id == "done")
        {
            return KeyStroke.Done;
        }

        if (id == "space")
        {
            return KeyStroke.Character(" ");
        }

        if (_shift && id.Length == 1 && char.IsLetter(id[0]))
        {
            return KeyStroke.Character(id.ToUpperInvariant());
        }

        return KeyStroke.Character(id);
    }

    public IReadOnlyList<FocusTarget> Keys()
    {
        var list = new List<FocusTarget>();
        var rows = _symbols ? SymbolRows : LetterRows;
        var row = 0;
        foreach (var letters in rows)
        {
            for (var column = 0; column < letters.Length; column++)
            {
                var ch = letters[column].ToString();
                var label = !_symbols && _shift ? ch.ToUpperInvariant() : ch;
                list.Add(new FocusTarget("key:" + ch, label, row, column));
            }

            row++;
        }

        var columnNext = 0;
        if (!_symbols)
        {
            list.Add(new FocusTarget("key:shift", _shift ? "abc" : "ABC", row, columnNext++));
        }

        list.Add(new FocusTarget("key:symbols", _symbols ? "ABC" : "123", row, columnNext++));
        list.Add(new FocusTarget("key:space", "space", row, columnNext++));
        list.Add(new FocusTarget("key:delete", "delete", row, columnNext++));
        list.Add(new FocusTarget("key:done", "done", row, columnNext));
        return list;
    }
}

public readonly record struct KeyStroke(string Kind, string Text)
{
    public static KeyStroke None { get; } = new("", "");

    public static KeyStroke Delete { get; } = new("delete", "");

    public static KeyStroke Done { get; } = new("done", "");

    public bool IsCharacter => Kind == "char";

    public static KeyStroke Character(string text) => new("char", text);
}
