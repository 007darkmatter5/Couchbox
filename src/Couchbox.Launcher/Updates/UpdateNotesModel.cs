using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Updates;

/// <summary>
/// Keys for the "What's new" panel on Settings > Updates while it has the highlight. Up and Left scroll the
/// panel up (at the top they do nothing), Down and Right scroll it down. Handle says false for Down and Right
/// when the panel is already at the bottom (or has nothing to scroll), so the launcher moves on to the buttons.
/// The page keeps <see cref="AtTop"/> and <see cref="AtBottom"/> up to date from what the browser reports.
/// </summary>
public sealed class UpdateNotesModel : INavPage
{
    /// <summary>-1 for up, 1 for down.</summary>
    public event Action<int>? ScrollRequested;

    public bool AtTop { get; set; } = true;

    /// <summary>True until the page has measured the panel, so Down simply moves on to the buttons.</summary>
    public bool AtBottom { get; set; } = true;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                if (!AtTop)
                {
                    ScrollRequested?.Invoke(-1);
                }

                return true;
            case NavCommand.Down:
            case NavCommand.Right:
                if (AtBottom)
                {
                    return false;
                }

                ScrollRequested?.Invoke(1);
                return true;
            case NavCommand.Select:
                return true;
            default:
                return false;
        }
    }

    public bool HandleText(string key) => false;
}
