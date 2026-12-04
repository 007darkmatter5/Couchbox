using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>
/// Keys for "What this box can run": the arrows scroll (Up and Down a chunk, Left and Right a page),
/// Select does nothing, and Back is left to the launcher (it returns to Status).
/// </summary>
public sealed class CanRunScrollModel : INavPage
{
    public event Action<ReportScroll>? ScrollRequested;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
                ScrollRequested?.Invoke(new ReportScroll(-1, false));
                return true;
            case NavCommand.Down:
                ScrollRequested?.Invoke(new ReportScroll(1, false));
                return true;
            case NavCommand.Left:
                ScrollRequested?.Invoke(new ReportScroll(-1, true));
                return true;
            case NavCommand.Right:
                ScrollRequested?.Invoke(new ReportScroll(1, true));
                return true;
            case NavCommand.Select:
                return true;
            default:
                return false;
        }
    }

    public bool HandleText(string key) => false;
}
