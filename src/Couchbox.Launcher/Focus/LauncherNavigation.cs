using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Share;

namespace Couchbox.Launcher.Focus;

/// <summary>
/// A page that wants keys before the launcher's own navigation sees them (the Network page,
/// which has sub-screens and an on-screen keyboard).
/// </summary>
public interface INavPage
{
    /// <summary>True if the page used the command, including Back that only closes something inside the page.</summary>
    bool Handle(NavCommand command);

    /// <summary>A key from a physical keyboard: one character, or "Backspace". True if used.</summary>
    bool HandleText(string key);
}

/// <summary>
/// Two tiles on the home screen, Status and Settings. Back returns to the tiles and leaves the
/// highlight where it was. Settings is a menu of two entries, Updates and Network; Back from
/// either returns to the menu with the same entry highlighted. On the Updates screen the arrows
/// move a highlight between its two buttons and Select presses one. The Network screen has its
/// own navigation (<see cref="INavPage"/>).
/// </summary>
public sealed class LauncherNavigation
{
    public const string StatusId = "status";
    public const string SettingsId = "settings";

    public static readonly string[] Tiles = [StatusId, SettingsId];

    public const string UpdatesMenuId = "updates";
    public const string NetworkMenuId = "network";
    public const string HelpMenuId = "help";

    /// <summary>The Settings menu, top to bottom.</summary>
    public static readonly string[] MenuEntries = [UpdatesMenuId, NetworkMenuId, HelpMenuId];

    public const string CheckButtonId = "check";
    public const string UpdateButtonId = "update";

    /// <summary>The two buttons of the Updates screen, top to bottom.</summary>
    public static readonly string[] SettingsButtons = [CheckButtonId, UpdateButtonId];

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    public int Index { get; private set; }

    public string FocusId => Tiles[Index];

    /// <summary>Which Settings menu entry has the highlight.</summary>
    public int MenuIndex { get; private set; }

    public string MenuFocusId => MenuEntries[MenuIndex];

    /// <summary>Which Updates button has the highlight. Only meaningful on the Updates screen.</summary>
    public int SettingsIndex { get; private set; }

    public string SettingsFocusId => SettingsButtons[SettingsIndex];

    /// <summary>Set by the Network or Status page while it is showing.</summary>
    public INavPage? Page { get; set; }

    /// <summary>Raised when Select is pressed on the Updates screen, with the focused button's id.</summary>
    public event Action<string>? SettingsActivated;

    /// <summary>Raised after Apply or FocusTile so views that read the highlight can re-render.</summary>
    public event Action? Changed;

    public void FocusTile(int index)
    {
        if (Screen == LauncherScreen.Home)
        {
            Index = Math.Clamp(index, 0, Tiles.Length - 1);
            Changed?.Invoke();
        }
    }

    /// <summary>A mouse click on "What this box can run".</summary>
    public void OpenCanRun()
    {
        if (Screen == LauncherScreen.Status)
        {
            Screen = LauncherScreen.CanRun;
            Changed?.Invoke();
        }
    }

    public void FocusMenu(int index)
    {
        if (Screen == LauncherScreen.Settings)
        {
            MenuIndex = Math.Clamp(index, 0, MenuEntries.Length - 1);
            Changed?.Invoke();
        }
    }

    public void FocusSettingsButton(int index)
    {
        SettingsIndex = Math.Clamp(index, 0, SettingsButtons.Length - 1);
        Changed?.Invoke();
    }

    public string Path => Screen switch
    {
        LauncherScreen.Status => "/status",
        LauncherScreen.CanRun => "/status/can-run",
        LauncherScreen.Settings => "/settings",
        LauncherScreen.Updates => "/settings/updates",
        LauncherScreen.Network => "/settings/network",
        LauncherScreen.Help => "/settings/help",
        _ => "/",
    };

    public void SyncFromPath(string path)
    {
        Screen = path switch
        {
            "/status" => LauncherScreen.Status,
            "/status/can-run" => LauncherScreen.CanRun,
            "/settings" => LauncherScreen.Settings,
            "/settings/updates" => LauncherScreen.Updates,
            "/settings/network" => LauncherScreen.Network,
            "/settings/help" => LauncherScreen.Help,
            _ => LauncherScreen.Home,
        };

        if (Screen == LauncherScreen.Updates)
        {
            MenuIndex = 0;
        }
        else if (Screen == LauncherScreen.Network)
        {
            MenuIndex = 1;
        }
        else if (Screen == LauncherScreen.Help)
        {
            MenuIndex = 2;
        }
    }

    /// <summary>Leave the Help screen: to the tiles after the first-boot ask, otherwise to the Settings menu.</summary>
    public void LeaveHelp()
    {
        if (Screen == LauncherScreen.Help)
        {
            Screen = Page is ShareChoiceModel model && model.Leave() ? LauncherScreen.Home : LauncherScreen.Settings;
            Changed?.Invoke();
        }
    }

    /// <summary>Offer a physical-keyboard key to the page that is showing. True if it was used.</summary>
    public bool ApplyText(string key) => Screen == LauncherScreen.Network && Page?.HandleText(key) == true;

    public void Apply(NavCommand command)
    {
        switch (Screen)
        {
            case LauncherScreen.Updates:
                if (command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }
                else
                {
                    ApplyToUpdates(command);
                }

                break;
            case LauncherScreen.Network:
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Help:
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }
                else if (Page is ShareChoiceModel { LeaveRequested: true })
                {
                    LeaveHelp();
                }

                break;
            case LauncherScreen.Status:
                // "What this box can run" has the highlight: Select opens its screen.
                if (command == NavCommand.Select && Page is StatusReportModel { Focus: StatusButton.CanRun })
                {
                    Screen = LauncherScreen.CanRun;
                    break;
                }

                // The Status page scrolls and presses Refresh; it leaves Back to the launcher.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Home;
                }

                break;
            case LauncherScreen.CanRun:
                // The page only scrolls; Back returns to Status (a new Status page starts on Refresh report).
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Status;
                }

                break;
            case LauncherScreen.Settings:
                ApplyToMenu(command);
                break;
            default:
                ApplyToTiles(command);
                break;
        }

        Changed?.Invoke();
    }

    private void ApplyToTiles(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Max(0, Index - 1);
                }

                break;
            case NavCommand.Right:
            case NavCommand.Down:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Min(Tiles.Length - 1, Index + 1);
                }

                break;
            case NavCommand.Select:
                if (Screen == LauncherScreen.Home)
                {
                    Screen = FocusId == SettingsId ? LauncherScreen.Settings : LauncherScreen.Status;
                    MenuIndex = 0;
                }

                break;
            case NavCommand.Back:
                Screen = LauncherScreen.Home;
                break;
        }
    }

    private void ApplyToMenu(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                MenuIndex = Math.Max(0, MenuIndex - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                MenuIndex = Math.Min(MenuEntries.Length - 1, MenuIndex + 1);
                break;
            case NavCommand.Select:
                if (MenuFocusId == UpdatesMenuId)
                {
                    Screen = LauncherScreen.Updates;
                    SettingsIndex = 0;
                }
                else if (MenuFocusId == NetworkMenuId)
                {
                    Screen = LauncherScreen.Network;
                }
                else if (MenuFocusId == HelpMenuId)
                {
                    Screen = LauncherScreen.Help;
                }

                break;
            case NavCommand.Back:
                Screen = LauncherScreen.Home;
                break;
        }
    }

    private void ApplyToUpdates(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                SettingsIndex = Math.Max(0, SettingsIndex - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                SettingsIndex = Math.Min(SettingsButtons.Length - 1, SettingsIndex + 1);
                break;
            case NavCommand.Select:
                SettingsActivated?.Invoke(SettingsFocusId);
                break;
        }
    }
}
