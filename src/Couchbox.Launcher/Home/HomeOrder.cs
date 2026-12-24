namespace Couchbox.Launcher.HomeTiles;

/// <summary>
/// The order of the Home tiles (0.6.68). Pure functions: merge a saved order with the tiles that exist now, and move one tile
/// through the grid. Every tile can be moved, Store and Settings included.
/// </summary>
public static class HomeOrder
{
    /// <summary>
    /// The tiles to show: saved ids that still exist, in saved order (unknown and repeated ids are dropped), then every tile
    /// that is not in the saved order, in its natural order (a new app lands at the end; Store and Settings are never missing).
    /// </summary>
    public static List<string> Merge(IEnumerable<string>? saved, IReadOnlyList<string> natural)
    {
        var present = new HashSet<string>(natural);
        var result = new List<string>(natural.Count);
        var seen = new HashSet<string>();
        foreach (var id in saved ?? [])
        {
            if (present.Contains(id) && seen.Add(id))
            {
                result.Add(id);
            }
        }

        foreach (var id in natural)
        {
            if (seen.Add(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    /// <summary>
    /// Where a tile at <paramref name="index"/> goes for an arrow press in a grid of <paramref name="columns"/>, or the same index
    /// when it cannot move (the edge of the grid). Left and Right shift by one, Up and Down by one row (a short last row clamps to its end).
    /// </summary>
    public static int Target(int index, int count, int columns, string direction)
    {
        var target = direction switch
        {
            "left" => index - 1,
            "right" => index + 1,
            "up" => index - columns,
            "down" => index + columns,
            _ => index,
        };
        if (target < 0 || target == index)
        {
            return index;
        }

        if (target >= count)
        {
            // Down from a full row into a shorter last row lands on its last tile; Right never wraps past the end.
            return direction == "down" && (index / columns) < ((count - 1) / columns) ? count - 1 : index;
        }

        return target;
    }

    /// <summary>Takes the tile at <paramref name="from"/> out and puts it at <paramref name="to"/>; the tiles between shift by one.</summary>
    public static void Move(List<string> tiles, int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= tiles.Count || to >= tiles.Count)
        {
            return;
        }

        var id = tiles[from];
        tiles.RemoveAt(from);
        tiles.Insert(to, id);
    }
}
