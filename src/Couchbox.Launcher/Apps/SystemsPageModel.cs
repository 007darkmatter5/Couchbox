using System.Globalization;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hardware;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Retro Games settings, Systems (behind the PIN): one row for each system Retro Games plays, with its tag (Works, Cautioned or
/// Won't work), the reason in plain words and an on/off switch, then a "Check this box again" button. Up and Down move; Select flips
/// the switch (Left switches off, Right switches on); switching a Won't work system on asks once more first. Back leaves (it first
/// takes back a warning). A person's switch is kept for good; the tags are only advice.
/// </summary>
public sealed class SystemsPageModel : INavPage, IDisposable
{
    public const string Title = "Systems";
    public const string IntroText = "Choose which game systems Retro Games shows. A switched-off system is hidden everywhere in Retro Games; its games are not deleted.";
    public const string RecheckLabel = "Check this box again";
    public const string CheckingText = "Checking this box…";
    public const string NotSavedText = "Couldn't save that. Nothing changed.";
    public const string CheckFailedText = "Couldn't check this box. The old answer is still shown.";

    private readonly SystemSwitches _switches;
    private string? _confirmId;

    public SystemsPageModel(SystemSwitches switches)
    {
        _switches = switches;
        _switches.Changed += OnChanged;
    }

    public int Focus { get; private set; }

    /// <summary>The line under the rows: a warning, or what just happened.</summary>
    public string? Status { get; private set; }

    public event Action? Changed;

    public IReadOnlyList<SystemRow> Rows => _switches.Rows();

    /// <summary>The row after the systems: the "Check this box again" button.</summary>
    public int RecheckIndex => Rows.Count;

    public bool Checking => _switches.Hardware.Running;

    /// <summary>What the check is doing now, in plain words.</summary>
    public string? Progress => Checking ? _switches.Hardware.Stage ?? CheckingText : null;

    /// <summary>The button's text: it says what it is doing while it works.</summary>
    public string RecheckText => Checking ? Progress! : RecheckLabel;

    /// <summary>"Intel Core Ultra 5 225H, Intel Arc graphics, 32 GB memory": what the tags were worked out from.</summary>
    public string HardwareLine
    {
        get
        {
            if (_switches.Hardware.Current is not { } h)
            {
                return CheckingText;
            }

            var cpu = Shorten(h.Cpu.Model);
            var gpu = h.Gpu.Name is { Length: > 0 } g ? Shorten(g) is var n && (n.Contains("graphics", StringComparison.OrdinalIgnoreCase) || n.Contains("GPU", StringComparison.Ordinal)) ? n : Shorten(g) + " graphics" : "no graphics found";
            var gb = Math.Max(1, (long)Math.Round(h.RamMb / 1024.0));
            return string.Create(CultureInfo.InvariantCulture, $"{(cpu.Length > 0 ? cpu : "Processor not recognised")}, {gpu}, {gb} GB memory");
        }
    }

    public static string Shorten(string name)
    {
        var s = name.Replace("(R)", string.Empty, StringComparison.Ordinal).Replace("(TM)", string.Empty, StringComparison.Ordinal).Replace("(tm)", string.Empty, StringComparison.Ordinal);
        var at = s.IndexOf(" @ ", StringComparison.Ordinal);
        if (at > 0)
        {
            s = s[..at];
        }

        var rev = s.IndexOf(" Rev ", StringComparison.Ordinal);
        if (rev > 0)
        {
            s = s[..rev];
        }

        s = s.Replace(" CPU", string.Empty, StringComparison.Ordinal);
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The row text for the switch.</summary>
    public static string SwitchText(SystemRow row) => row.On ? "On" : "Off";

    /// <summary>True while a Won't work row waits for a second press.</summary>
    public bool ConfirmPending => _confirmId is not null;

    public string? ConfirmId => _confirmId;

    public static string WarningText(string name) => $"This box probably can't run {name}. Press again to switch it on anyway.";

    private void OnChanged() => Changed?.Invoke();

    public void FocusRow(int index)
    {
        Focus = Math.Clamp(index, 0, RecheckIndex);
        Changed?.Invoke();
    }

    /// <summary>A click on a row or on the button.</summary>
    public void Press(int index)
    {
        Focus = Math.Clamp(index, 0, RecheckIndex);
        Select();
        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                MoveTo(Math.Max(0, Focus - 1));
                break;
            case NavCommand.Down:
                MoveTo(Math.Min(RecheckIndex, Focus + 1));
                break;
            case NavCommand.Left:
                Switch(false);
                break;
            case NavCommand.Right:
                Switch(true);
                break;
            case NavCommand.Select:
                Select();
                break;
            case NavCommand.Back when _confirmId is not null:
                // Back first takes the warning back; the next Back leaves.
                _confirmId = null;
                Status = null;
                break;
            default:
                // Back, Home and Menu are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    private void MoveTo(int index)
    {
        Focus = index;
        _confirmId = null;
        Status = null;
    }

    private void Select()
    {
        if (Focus == RecheckIndex)
        {
            Recheck();
            return;
        }

        if (RowAt(Focus) is { } row)
        {
            Apply(row, !row.On);
        }
    }

    // Left and Right on a system row: off and on.
    private void Switch(bool on)
    {
        if (Focus < RecheckIndex && RowAt(Focus) is { } row && row.On != on)
        {
            Apply(row, on);
        }
    }

    private SystemRow? RowAt(int index) => Rows is var rows && index >= 0 && index < rows.Count ? rows[index] : null;

    private void Apply(SystemRow row, bool on)
    {
        if (on && row.Tag == SystemTag.WontWork && _confirmId != row.Id)
        {
            _confirmId = row.Id;
            Status = WarningText(row.Name);
            return;
        }

        _confirmId = null;
        Status = _switches.Set(row.Id, on) ? null : NotSavedText;
    }

    private void Recheck()
    {
        if (Checking)
        {
            return;
        }

        _confirmId = null;
        Status = null;
        _ = _switches.Hardware.RunAsync();
    }

    public void Dispose() => _switches.Changed -= OnChanged;
}
