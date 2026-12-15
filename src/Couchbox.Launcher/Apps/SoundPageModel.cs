using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>One line of Settings > Sound output.</summary>
public sealed record SoundPageRow(string? Id, string Name, string? Detail, bool InUse);

/// <summary>
/// Settings > Sound output (0.6.44, behind the PIN like every Settings page): the default output for everything. The first row is
/// "Automatic" (the box's own pick: the TV over HDMI), then every output the box finds by its plain name. Select picks one; it is saved
/// at once and the root helper switches ALSA's default output within a couple of seconds. An output that is unplugged falls back to
/// automatic by itself and comes back when it is plugged in again. The list is read again every few seconds (a USB interface plugged in
/// appears without a restart); <see cref="Refresh"/> keeps the highlight on the same output.
/// </summary>
public sealed class SoundPageModel : INavPage
{
    public const string Title = "Sound output";
    public const string HelpText = "Where sound goes for everything on this box. Each app can pick its own in its own settings.";
    public const string AutomaticName = "Automatic";
    public const string AutomaticDetail = "TV over HDMI first";
    public const string NoneText = "No sound output was found on this box.";
    public const string SaveFailedText = "Couldn't save that. Nothing changed.";

    private readonly SoundChoiceStore _store;
    private readonly SoundPaths _paths;
    private string? _focusKey = ""; // "" = the Automatic row, else an output id
    private IReadOnlyList<SoundPageRow> _rows = [];

    public SoundPageModel(SoundChoiceStore store, SoundPaths? paths = null)
    {
        _store = store;
        _paths = paths ?? SoundPaths.Default;
        Refresh();
    }

    public event Action? Changed;

    /// <summary>The line under the list: what was just chosen, or why nothing was.</summary>
    public string? Status { get; private set; }

    public IReadOnlyList<SoundPageRow> Rows => _rows;

    public int Focus => Math.Max(0, IndexOfKey(_focusKey));

    public string? FocusId => _rows.Count == 0 ? null : _rows[Focus].Id;

    private int IndexOfKey(string? key) => _rows.ToList().FindIndex(r => (r.Id ?? "") == (key ?? ""));

    /// <summary>The output ALSA's default is on now ("card:device"), from the helper's own output file.</summary>
    private string? InUseId()
    {
        var values = SoundTestService.ReadKeyValues(_paths.OutputFile);
        return values is not null && values.TryGetValue("state", out var state) && state == "ok"
            && values.TryGetValue("card", out var card) && values.TryGetValue("device", out var device)
            ? card + ":" + device
            : null;
    }

    /// <summary>Reads the list and the choice again (the page calls this every few seconds). Keeps the highlight where it is.</summary>
    public void Refresh()
    {
        var outputs = SoundOutputs.Read(_paths);
        var chosen = _store.Load().Default;
        var inUse = InUseId();
        var rows = new List<SoundPageRow>
        {
            new(null, AutomaticName, AutomaticDetail, chosen is null),
        };
        // "In use" is the row ALSA's default is really on (a chosen output that is unplugged leaves it on the automatic pick).
        foreach (var o in outputs)
        {
            rows.Add(new SoundPageRow(o.Id, o.Name, o.Id == chosen ? "Your choice" + (o.Id == inUse ? " · in use" : "") : o.Id == inUse ? "In use" : null, o.Id == chosen));
        }

        _rows = rows;
        if (IndexOfKey(_focusKey) < 0)
        {
            _focusKey = "";
        }

        if (outputs.Count == 0 && Status is null)
        {
            Status = NoneText;
        }
        else if (outputs.Count > 0 && Status == NoneText)
        {
            Status = null;
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                MoveFocus(-1);
                break;
            case NavCommand.Down:
                MoveFocus(1);
                break;
            case NavCommand.Select:
                Choose(Focus);
                break;
            default:
                // Back, Home, Menu (and sideways) are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a row.</summary>
    public void Activate(int index)
    {
        if (index >= 0 && index < _rows.Count)
        {
            _focusKey = _rows[index].Id ?? "";
            Choose(index);
            Changed?.Invoke();
        }
    }

    private void MoveFocus(int by)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        _focusKey = _rows[Math.Clamp(Focus + by, 0, _rows.Count - 1)].Id ?? "";
    }

    private void Choose(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        var row = _rows[index];
        if (!_store.SetDefault(row.Id))
        {
            Status = SaveFailedText;
            return;
        }

        Status = row.Id is null ? "Sound goes to the box's automatic pick (TV over HDMI first)." : "Sound for everything now goes to " + row.Name + ".";
        Refresh();
    }
}
