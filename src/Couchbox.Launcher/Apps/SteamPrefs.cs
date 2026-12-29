using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Steam's own choices (0.6.70), kept in the Steam app's folder on the data partition (steam/prefs.json): whether Steam stays running hidden for
/// faster game launches (off by default), and which games the person took off Home. Never throws: a missing or damaged file means the defaults.
/// </summary>
public sealed class SteamPrefs(AppsPaths apps)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();

    public string File => Path.Combine(apps.PieceDir(SteamApp.Id), "prefs.json");

    /// <summary>Raised after a choice is saved.</summary>
    public event Action? Changed;

    public bool KeepRunning => Load().KeepRunning;

    public IReadOnlyCollection<string> HiddenGames => Load().HiddenGames;

    /// <summary>The order the games were first seen in (a game installed later goes last), so a new game's tile lands at the end of Home.</summary>
    public IReadOnlyList<string> GameOrder => Load().GameOrder;

    /// <summary>Saves the order without telling anyone (it only follows what is installed).</summary>
    public void SetGameOrder(IReadOnlyList<string> order) => Update(p => p with { GameOrder = order.ToList() }, notify: false);

    public bool IsHidden(string appId) => Load().HiddenGames.Contains(appId, StringComparer.Ordinal);

    public void SetKeepRunning(bool on) => Update(p => p with { KeepRunning = on });

    /// <summary>Takes a game's tile off Home (or puts it back). The game itself is never touched.</summary>
    public void SetHidden(string appId, bool hidden) => Update(p =>
    {
        var list = p.HiddenGames.Where(id => id != appId).ToList();
        if (hidden)
        {
            list.Add(appId);
        }

        return p with { HiddenGames = list };
    });

    private void Update(Func<Data, Data> change, bool notify = true)
    {
        lock (_lock)
        {
            var next = change(Load());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                var temp = File + ".tmp";
                System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(new { keepRunning = next.KeepRunning, hiddenGames = next.HiddenGames, gameOrder = next.GameOrder }, Json));
                System.IO.File.Move(temp, File, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("couchbox-steam: could not save Steam's choices");
                return;
            }
        }

        if (notify)
        {
            Changed?.Invoke();
        }
    }

    private Data Load()
    {
        try
        {
            var info = new FileInfo(File);
            if (!info.Exists || info.Length > 256 * 1024)
            {
                return Data.Default;
            }

            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(File));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Data.Default;
            }

            var keep = doc.RootElement.TryGetProperty("keepRunning", out var k) && k.ValueKind == JsonValueKind.True;
            var hidden = new List<string>();
            if (doc.RootElement.TryGetProperty("hiddenGames", out var h) && h.ValueKind == JsonValueKind.Array)
            {
                hidden.AddRange(h.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Length is > 0 and <= 12 && s.All(char.IsAsciiDigit)).Distinct());
            }

            var order = new List<string>();
            if (doc.RootElement.TryGetProperty("gameOrder", out var o) && o.ValueKind == JsonValueKind.Array)
            {
                order.AddRange(o.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Length is > 0 and <= 12 && s.All(char.IsAsciiDigit)).Distinct().Take(5000));
            }

            return new Data(keep, hidden, order);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return Data.Default;
        }
    }

    private sealed record Data(bool KeepRunning, List<string> HiddenGames, List<string> GameOrder)
    {
        public static Data Default => new(false, [], []);
    }
}
