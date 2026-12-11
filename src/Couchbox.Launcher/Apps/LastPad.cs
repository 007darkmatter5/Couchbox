using Couchbox.Launcher.Controls;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// The controller that is player 1 in a game (0.6.40): the one last used in the launcher, as RetroArch can be told to find it.
/// Chromium's gamepad id ("Xbox Wireless Controller (Vendor: 045e Product: 0b4f)") gives the vendor and product ids; an id without them
/// gives only a name. Anything that is not safe to write between quotes in a settings file gives nothing.
/// </summary>
public sealed record PlayerOnePad(string? Ids, string? Name)
{
    /// <summary>The player 1 pad for a browser gamepad id, or null when there is nothing safe to tell RetroArch.</summary>
    public static PlayerOnePad? From(string? padId)
    {
        if (string.IsNullOrWhiteSpace(padId))
        {
            return null;
        }

        var text = padId.Trim();
        var cut = text.IndexOf(" (", StringComparison.Ordinal);
        var name = cut > 0 ? text[..cut].Trim() : text;
        var safeName = ControllerKey.NameIsSafe(name) ? name : null;
        if (PadTable.ParseId(text) is { } ids && ids.Split(':') is [var vendor, var product]
            && ControllerKey.HexId.IsMatch(vendor) && ControllerKey.HexId.IsMatch(product))
        {
            return new PlayerOnePad(ids, safeName);
        }

        // No ids in it: the exact name is all RetroArch can match (it only counts when it is the kernel's name too).
        return safeName is null || text.Contains("Vendor:", StringComparison.OrdinalIgnoreCase) ? null : new PlayerOnePad(null, safeName);
    }

    /// <summary>The value for input_player1_reserved_device: "vvvv:pppp Name" (RetroArch reads the ids and ignores the rest), else the name.</summary>
    public string ReservedDevice => Ids is null ? Name! : Name is null ? Ids : Ids + " " + Name;

    /// <summary>What goes in the log: the ids (four hex digits each), never a name.</summary>
    public string Describe => Ids ?? "name only";
}

/// <summary>The gamepad id of the last pad button pressed in the launcher (any press that reaches it, used or not). Thread safe.</summary>
public sealed class LastPad
{
    private readonly object _gate = new();
    private string? _id;

    public void Note(string? padId)
    {
        if (string.IsNullOrWhiteSpace(padId))
        {
            return;
        }

        lock (_gate)
        {
            _id = padId;
        }
    }

    public string? Id
    {
        get
        {
            lock (_gate)
            {
                return _id;
            }
        }
    }

    /// <summary>Player 1 for the next game, or null when no pad was pressed yet (or its id says nothing safe).</summary>
    public PlayerOnePad? PlayerOne => PlayerOnePad.From(Id);
}
