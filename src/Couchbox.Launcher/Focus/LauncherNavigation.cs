using Couchbox.Launcher.HomeTiles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Install;
using Couchbox.Launcher.Share;

namespace Couchbox.Launcher.Focus;

/// <summary>
/// A page that learns remote buttons (Settings > Controls > Remote buttons): it is told the name of every key that is
/// not an arrow or OK, so it can show it and add it to the list.
/// </summary>
public interface IRemoteLearning
{
    void Pressed(string key);
}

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

/// <summary>A page that keeps the person on it for a moment: Back, Home and the Settings key do nothing while it says so (a Store app is finishing its install).</summary>
public interface IHoldsUserPage
{
    bool HoldsUser { get; }
}

/// <summary>Part of the shared app API: a page that can say whether Back may leave it (Retro Games while a game plays).</summary>
public interface IReadyToLeavePage
{
    bool ReadyToLeave { get; }
}

/// <summary>Part of the shared app API: a page that must be closed or stopped when Home is pressed on it.</summary>
public interface IClosablePage
{
    void Close();
}

public interface ILeaveForHomePage
{
    void LeaveForHome();
}

/// <summary>The ids the Retro Games page uses for the entries that open other screens (the screens remember which one to highlight on return).</summary>
public static class GamesEntryIds
{
    public const string RomsId = "roms-folder";
    public const string LibraryId = "games-library";
    public const string SettingsId = "games-settings";
    public const string ControllerMapId = "controller-map";
}

/// <summary>
/// A page that, for a moment, wants the next controller button for itself (Retro Games, Controls waiting for the button to use for a
/// spot). While <see cref="Capturing"/> the layout offers it every pad button press first; true means the press was taken and must not
/// do its normal job. Only a page that is showing can be capturing: the capture ends when the page is left.
/// </summary>
public interface IPadCapture
{
    bool Capturing { get; }

    /// <summary>The Gamepad API button number that went down. True if taken (not passed to the launcher); false for the Guide button, which still goes Home.</summary>
    bool TryCapture(int index, string? padId);
}

/// <summary>
/// A page that has to tell the Esc key of a keyboard or remote apart from a pad's Back button (both are NavCommand.Back).
/// Recording your own leave-game buttons is the one: the pad's Back may be one of the buttons being held.
/// </summary>
public interface IEscapeAware
{
    /// <summary>True if Esc was used (and nothing else should happen with it).</summary>
    bool HandleEscape();
}

/// <summary>
/// The home screen tiles are Store, Retro Games (once installed) and Settings, always last. Back returns to the tiles
/// and leaves the highlight where it was. Settings is a grid whose first tile is Status; Back from
/// any page returns to the grid with the same tile highlighted. On the Updates screen the arrows
/// move a highlight between its two buttons and Select presses one. The Network screen has its
/// own navigation (<see cref="INavPage"/>).
/// </summary>
public sealed class LauncherNavigation
{
    /// <summary>A generic Store piece app that has screens of its own (Weather): its id, name and first route ("/weather"). Settings live at route + "/settings".</summary>
    public sealed record PieceAppInfo(string Id, string Name, string Route);

    public const string SettingsId = "settings";

    public const string StoreId = "store";
    public const string GamesId = "games";
    public const string PlexId = "plex";
    public const string RecompsId = "recomps";
    public const string SteamId = "steam";

    /// <summary>The Home tile that is always first. Plex and Retro Games follow it once installed; Settings is always last.</summary>
    public static readonly string[] BaseTiles = [StoreId, SettingsId];

    private bool _gamesInstalled;
    private bool _plexInstalled;
    private bool _recompsInstalled;
    private IReadOnlyList<PieceAppInfo> _pieceApps = [];

    /// <summary>Lists the installed piece apps that have a route (set by the page layout). Null means none (tests).</summary>
    public Func<IReadOnlyList<PieceAppInfo>>? PieceAppsSource { get; set; }

    /// <summary>The installed generic piece apps as of the last <see cref="RefreshPieceApps"/> (Home and every address change read it again).</summary>
    public IReadOnlyList<PieceAppInfo> PieceApps => _pieceApps;

    /// <summary>The piece app whose screens are open (<see cref="LauncherScreen.PieceApp"/>).</summary>
    public string PieceAppId { get; private set; } = string.Empty;

    public void RefreshPieceApps()
    {
        LoadHomeOrder();
        _pieceApps = PieceAppsSource?.Invoke() ?? [];
        _appTiles = (AppTilesSource?.Invoke() ?? []).Where(t => t.IsValid() && _pieceApps.Any(a => a.Id == t.AppId)).DistinctBy(t => t.Id).ToList();
        Index = Math.Clamp(Index, 0, Tiles.Count - 1);
    }

    private IReadOnlyList<Apps.Host.AppHomeTile> _appTiles = [];

    /// <summary>Lists the Home tiles installed apps bring (Steam's games, 0.6.70). Null means none (tests).</summary>
    public Func<IReadOnlyList<Apps.Host.AppHomeTile>>? AppTilesSource { get; set; }

    /// <summary>Told which app tile was pressed, just before its app opens.</summary>
    public Action<string>? AppTileOpened { get; set; }

    /// <summary>Told when "Remove from Home" is chosen for an app tile.</summary>
    public Action<string>? AppTileRemoved { get; set; }

    /// <summary>The tiles apps bring, as of the last <see cref="RefreshPieceApps"/>.</summary>
    public IReadOnlyList<Apps.Host.AppHomeTile> AppTiles => _appTiles;

    public Apps.Host.AppHomeTile? AppTileOf(string id) => _appTiles.FirstOrDefault(t => t.Id == id);

    /// <summary>The tile whose "Remove from Home" question is on screen, or null.</summary>
    public string? RemovePromptId { get; private set; }

    /// <summary>0: Remove from Home, 1: Keep.</summary>
    public int RemovePromptIndex { get; private set; }

    public const string RemoveLabel = "Remove from Home";
    public const string KeepLabel = "Keep";
    public const string RemoveNote = "The game stays installed. You can put it back in Steam's settings.";

    /// <summary>Asks "Remove from Home?" for the focused tile when it can be removed. True when the question opened.</summary>
    public bool BeginRemovePrompt()
    {
        if (Screen != LauncherScreen.Home || AppTileOf(FocusId) is not { Removable: true })
        {
            return false;
        }

        RemovePromptId = FocusId;
        RemovePromptIndex = 1;
        Changed?.Invoke();
        return true;
    }

    private void ApplyRemovePrompt(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left or NavCommand.Up:
                RemovePromptIndex = 0;
                break;
            case NavCommand.Right or NavCommand.Down:
                RemovePromptIndex = 1;
                break;
            case NavCommand.Select:
                var id = RemovePromptId!;
                var remove = RemovePromptIndex == 0;
                RemovePromptId = null;
                if (remove)
                {
                    AppTileRemoved?.Invoke(id);
                    RefreshPieceApps();
                }

                break;
            case NavCommand.Back or NavCommand.Home or NavCommand.OpenSettings:
                RemovePromptId = null;
                break;
        }
    }

    /// <summary>A mouse click on one of the two buttons of the question.</summary>
    public void ChooseRemovePrompt(int index)
    {
        if (RemovePromptId is null)
        {
            return;
        }

        RemovePromptIndex = Math.Clamp(index, 0, 1);
        ApplyRemovePrompt(NavCommand.Select);
        Changed?.Invoke();
    }

    /// <summary>Open a piece app's own screens (the Store's Open, or its Home tile).</summary>
    public void OpenPieceApp(string id)
    {
        PieceAppId = id;
        Go(LauncherScreen.PieceApp);
    }

    private PieceAppInfo? CurrentPieceApp => _pieceApps.FirstOrDefault(a => a.Id == PieceAppId);

    public const string StatusMenuId = "status";
    public const string UpdatesMenuId = "updates";
    public const string NetworkMenuId = "network";
    public const string FoldersMenuId = "folders";
    public const string BluetoothMenuId = "bluetooth";
    public const string SoundMenuId = "sound";
    public const string ControlsMenuId = "controls";
    public const string BackgroundMenuId = "background";
    public const string HelpMenuId = "help";

    public const string PinMenuId = "pin";
    public const string DiagnosticMenuId = "diagnostic";
    public const string WebMenuId = "web";
    public const string NotificationsMenuId = "notifications";
    public const string InstallMenuId = "install";
    public const string RestartMenuId = "restart";
    public const string TailscaleMenuId = "tailscale";

    /// <summary>The Settings menu, top to bottom, without Install to this PC.</summary>
    public static readonly string[] MenuEntries = [StatusMenuId, UpdatesMenuId, NetworkMenuId, FoldersMenuId, BluetoothMenuId, SoundMenuId, ControlsMenuId, BackgroundMenuId, HelpMenuId, PinMenuId, DiagnosticMenuId, WebMenuId, NotificationsMenuId, RestartMenuId];


    /// <summary>Parental PIN sits here in the menu; Install, when offered, follows it.</summary>
    public const int StatusMenuIndex = 0;
    public const int UpdatesMenuIndex = 1;
    public const int NetworkMenuIndex = 2;
    public const int FoldersMenuIndex = 3;
    public const int BluetoothMenuIndex = 4;
    public const int SoundMenuIndex = 5;
    public const int ControlsMenuIndex = 6;
    public const int BackgroundMenuIndex = 7;
    public const int HelpMenuIndex = 8;
    public const int PinMenuIndex = 9;
    public const int DiagnosticMenuIndex = 10;
    public const int WebMenuIndex = 11;
    public const int NotificationsMenuIndex = 12;
    public const int RestartMenuIndex = 13;

    /// <summary>Tailscale, when it is installed, follows Restart; Install to this PC (index 14 then) follows it.</summary>
    public const int TailscaleMenuIndex = 14;

    public const int InstallMenuIndex = 14;

    private bool _installOffered;
    private bool _tailscaleInstalled;
    private readonly Pin.PinSession? _pin;

    // A new circuit (a reload, a reconnect) is a new visit: it never inherits an open Settings.
    public LauncherNavigation(Pin.PinSession? pin = null)
    {
        _pin = pin;
        _pin?.Lock();
    }

    /// <summary>A line for the Settings list after something finished, such as "PIN changed."</summary>
    public string? Notice { get; private set; }

    /// <summary>True on every Settings screen when a PIN session exists: they show only once the PIN is entered.</summary>
    public bool NeedsPin => _pin is not null
        && Screen is LauncherScreen.Settings or LauncherScreen.Status or LauncherScreen.CanRun or LauncherScreen.Updates or LauncherScreen.Network
            or LauncherScreen.Folders or LauncherScreen.Bluetooth or LauncherScreen.Sound or LauncherScreen.Help or LauncherScreen.Install or LauncherScreen.Restart or LauncherScreen.Pin
            or LauncherScreen.Diagnostic or LauncherScreen.WebSettings or LauncherScreen.WebAccounts or LauncherScreen.Tailscale or LauncherScreen.Notifications
            or LauncherScreen.Controls or LauncherScreen.ControlsMouse or LauncherScreen.ControlsController or LauncherScreen.ControlsRemote or LauncherScreen.BoxArt or LauncherScreen.Systems or LauncherScreen.Background or LauncherScreen.GameSettings
            or LauncherScreen.RomsFolder or LauncherScreen.GamesLibrary or LauncherScreen.AppUpdates or LauncherScreen.PlexSettings or LauncherScreen.RecompsFolder or LauncherScreen.RecompsSettings or LauncherScreen.PieceAppSettings;

    private bool PadShowing => NeedsPin && !_pin!.IsUnlocked;

    /// <summary>Show a line on the screen the person lands on next, until the next key press ("Removed Games.").</summary>
    public void SetNotice(string notice)
    {
        Notice = notice;
        Changed?.Invoke();
    }

    /// <summary>The PIN was changed: say so on the Settings list and put the highlight back there.</summary>
    public void PinChanged()
    {
        Screen = LauncherScreen.Settings;
        MenuIndex = MenuIndexOf(PinMenuId);
        Notice = "PIN changed.";
        Changed?.Invoke();
    }

    /// <summary>Any key or button press, for the PIN's 10-minute idle limit.</summary>
    public void NoteInput() => _pin?.Touch();

    // The PIN is asked once per Settings visit: back on Home means asking again next time.
    private void LockPinIfHome()
    {
        if (Screen is LauncherScreen.Home
            or LauncherScreen.Store or LauncherScreen.StoreApp or LauncherScreen.Games or LauncherScreen.Recomps or LauncherScreen.PieceApp)
        {
            _pin?.Lock();
        }
    }

    /// <summary>The Settings menu as it is now: a fourth entry only when Install to this PC is offered.</summary>
    public IReadOnlyList<string> Menu
    {
        get
        {
            // General Couchbox settings only: app settings (Retro Games, Box art) live inside their app.
            var menu = MenuEntries.ToList();
            if (_tailscaleInstalled)
            {
                menu.Add(TailscaleMenuId);
            }

            if (_installOffered)
            {
                menu.Add(InstallMenuId);
            }

            return menu;
        }
    }

    /// <summary>The index of a Settings menu entry now, or -1.</summary>
    public int MenuIndexOf(string id) => ((IList<string>)Menu.ToArray()).IndexOf(id);

    /// <summary>Set when Settings opens: the Tailscale entry shows only while the Tailscale app is installed.</summary>
    public void SetTailscaleInstalled(bool installed)
    {
        _tailscaleInstalled = installed;
        MenuIndex = Math.Clamp(MenuIndex, 0, Menu.Count - 1);
    }

    /// <summary>
    /// Answers whether the Retro Games app is installed (set by the page layout). The Retro Games settings and Box art pages
    /// are not usable without it: their addresses go to Home. Null (tests, no layout) means no check.
    /// </summary>
    public Func<bool>? GamesInstalledCheck { get; set; }

    /// <summary>Answers whether the Plex app is installed (set by the page layout). The Plex addresses are not usable without it: they go to Home. Null means no check.</summary>
    public Func<bool>? PlexInstalledCheck { get; set; }

    /// <summary>Answers whether the Recomps app is installed (set by the page layout). The Recomps addresses are not usable without it: they go to Home. Null means no check.</summary>
    public Func<bool>? RecompsInstalledCheck { get; set; }

    /// <summary>True when the last <see cref="SyncFromPath"/> sent a Retro Games or Plex only address to Home (the layout then moves the browser there).</summary>
    public bool GamesPathBlocked { get; private set; }

    /// <summary>Set when Settings opens (and once at startup) from the install detection.</summary>
    public void SetInstallOffered(bool offered)
    {
        _installOffered = offered;
        MenuIndex = Math.Clamp(MenuIndex, 0, Menu.Count - 1);
    }

    public const string CheckButtonId = "check";
    public const string UpdateButtonId = "update";
    public const string BetaButtonId = "beta";

    /// <summary>The buttons of the Updates screen, top to bottom: the two update buttons, then the "Include beta apps" switch (0.6.66).</summary>
    public static readonly string[] SettingsButtons = [CheckButtonId, UpdateButtonId, BetaButtonId];

    /// <summary>Home tiles per row (the CSS grid uses the same number).</summary>
    public const int HomeColumns = 4;

    public LauncherScreen Screen { get; private set; } = LauncherScreen.Home;

    /// <summary>The tiles that exist now in their natural order: Store, Plex, Retro Games, Recomps, the piece apps, then Settings.</summary>
    private List<string> NaturalTiles()
    {
        var tiles = new List<string> { StoreId };
        if (_plexInstalled)
        {
            tiles.Add(PlexId);
        }

        if (_gamesInstalled)
        {
            tiles.Add(GamesId);
        }

        if (_recompsInstalled)
        {
            tiles.Add(RecompsId);
        }

        tiles.AddRange(_pieceApps.Select(a => a.Id));
        tiles.Add(SettingsId);
        // Tiles apps bring (Steam's games) land at the very end, and move like any other tile.
        tiles.AddRange(_appTiles.Select(t => t.Id));
        return tiles;
    }

    /// <summary>
    /// The home tiles, left to right: the order the person saved (0.6.68, every tile can be moved), with new apps after it and
    /// removed ones gone; without a saved order Store, Plex, Retro Games and Recomps, the piece apps, then Settings.
    /// </summary>
    public IReadOnlyList<string> Tiles => HomeOrder.Merge(_order, NaturalTiles());

    private List<string> _order = [];

    /// <summary>Reads the saved Home order (null means none; tests).</summary>
    public Func<IReadOnlyList<string>>? HomeOrderSource { get; set; }

    /// <summary>Saves the Home order when reorder mode ends (null means do not save; tests).</summary>
    public Action<IReadOnlyList<string>>? HomeOrderSink { get; set; }

    /// <summary>True while Home is in reorder mode (hold Select on a tile). Back or Home saves and leaves it.</summary>
    public bool Reordering { get; private set; }

    /// <summary>The tile that is lifted in reorder mode, or null when none is (dropped).</summary>
    public string? GrabbedId { get; private set; }

    /// <summary>Reorder mode on, with the focused tile lifted. Only on Home.</summary>
    public void BeginReorder()
    {
        if (Screen != LauncherScreen.Home || Reordering)
        {
            return;
        }

        Reordering = true;
        GrabbedId = FocusId;
        Changed?.Invoke();
    }

    private void ReorderApply(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down:
                if (GrabbedId is null)
                {
                    ApplyToTiles(command);
                    break;
                }

                var tiles = Tiles.ToList();
                var from = tiles.IndexOf(GrabbedId);
                var to = HomeOrder.Target(from, tiles.Count, HomeColumns, command.ToString().ToLowerInvariant());
                if (from >= 0 && to != from)
                {
                    HomeOrder.Move(tiles, from, to);
                    _order = tiles;
                }

                Index = Math.Max(0, tiles.IndexOf(GrabbedId));
                break;
            case NavCommand.Select:
                GrabbedId = GrabbedId is null ? FocusId : null;
                break;
            case NavCommand.Back or NavCommand.Home:
                EndReorder();
                break;
        }
    }

    /// <summary>Drops a lifted tile where it is, saves the order and leaves reorder mode.</summary>
    public void EndReorder()
    {
        if (!Reordering)
        {
            return;
        }

        var focus = GrabbedId ?? FocusId;
        _order = Tiles.ToList();
        Reordering = false;
        GrabbedId = null;
        Index = Math.Max(0, Tiles.ToList().IndexOf(focus));
        HomeOrderSink?.Invoke(_order);
        Changed?.Invoke();
    }

    private void LoadHomeOrder()
    {
        if (!Reordering)
        {
            _order = HomeOrderSource?.Invoke()?.ToList() ?? _order;
        }
    }

    /// <summary>Set every time Home opens, from what is installed.</summary>
    public void SetPlexInstalled(bool installed)
    {
        _plexInstalled = installed;
        Index = Math.Clamp(Index, 0, Tiles.Count - 1);
    }

    /// <summary>
    /// Plex is over: back to Home with the Plex tile highlighted, and (when Plex did not open) a plain line there.
    /// Only acts while the Plex card is the screen, so a person who already went elsewhere is not pulled back.
    /// </summary>
    public void PlexClosed(string? notice)
    {
        if (Screen != LauncherScreen.Plex)
        {
            return;
        }

        _plexInstalled = true;
        Screen = LauncherScreen.Home;
        Page = null;
        Index = Tiles.ToList().IndexOf(PlexId);
        Notice = notice;
        Changed?.Invoke();
    }

    /// <summary>
    /// A piece app that ran full screen (Steam) is over, or hidden in the background: back to Home with its tile highlighted, and (when it did not
    /// open) a plain line there. Only acts while that app's page is the screen, so a person who already went elsewhere is not pulled back.
    /// </summary>
    public void PieceAppClosed(string id, string? notice, string? tileId = null)
    {
        if (Screen != LauncherScreen.PieceApp || PieceAppId != id)
        {
            return;
        }

        Screen = LauncherScreen.Home;
        Page = null;
        RefreshPieceApps();
        var index = Tiles.ToList().IndexOf(tileId is not null && AppTileOf(tileId) is not null ? tileId : id);
        if (index >= 0)
        {
            Index = index;
        }

        Notice = notice;
        Changed?.Invoke();
    }

    /// <summary>True once after coming back from Plex settings: Plex's Store page puts the highlight on its Settings button.</summary>
    public bool PlexSettingsReturns { get; private set; }

    public bool TakePlexSettingsReturn()
    {
        var was = PlexSettingsReturns;
        PlexSettingsReturns = false;
        return was;
    }

    /// <summary>Set when Back leaves the app updates screen for Plex settings: the Updates row there gets the highlight.</summary>
    public bool PlexSettingsReturnsToUpdates { get; private set; }

    /// <summary>True once after coming back from the app updates screen: the Plex settings page puts the highlight on its Updates row.</summary>
    public bool TakePlexSettingsUpdatesReturn()
    {
        var was = PlexSettingsReturnsToUpdates;
        PlexSettingsReturnsToUpdates = false;
        return was;
    }

    /// <summary>Open a piece app's settings (the Store page's Settings button of Steam); they ask for the PIN themselves.</summary>
    public void OpenPieceAppSettings(string id)
    {
        PieceAppId = id;
        Go(LauncherScreen.PieceAppSettings);
    }

    /// <summary>True once after coming back from Steam's settings: Steam's Store page puts the highlight on its Settings button.</summary>
    public bool SteamSettingsReturns { get; private set; }

    public bool TakeSteamSettingsReturn()
    {
        var was = SteamSettingsReturns;
        SteamSettingsReturns = false;
        return was;
    }

    /// <summary>Set when Back leaves the app updates screen for Steam's settings: the Updates row there gets the highlight.</summary>
    public bool SteamSettingsReturnsToUpdates { get; private set; }

    public bool TakeSteamSettingsUpdatesReturn()
    {
        var was = SteamSettingsReturnsToUpdates;
        SteamSettingsReturnsToUpdates = false;
        return was;
    }

    // Steam's screens are not a page that starts Steam: Back from its settings returns to its Store page, never to /steam (which would start it).
    // Any other piece app's settings return to the app.
    private void LeavePieceSettings()
    {
        if (PieceAppId == SteamId)
        {
            SteamSettingsReturns = true;
            StoreAppId = SteamId;
            Screen = LauncherScreen.StoreApp;
            return;
        }

        Screen = LauncherScreen.PieceApp;
    }

    // Back from Plex settings (or the PIN pad in front of it) returns to Plex's Store page with its Settings button highlighted.
    private void ReturnToPlexStore()
    {
        PlexSettingsReturns = true;
        StoreAppId = PlexId;
        Screen = LauncherScreen.StoreApp;
    }

    /// <summary>Set every time Home opens, from what is installed.</summary>
    public void SetRecompsInstalled(bool installed)
    {
        _recompsInstalled = installed;
        Index = Math.Clamp(Index, 0, Tiles.Count - 1);
    }

    /// <summary>The Recomps folder picker was left (Back from its main view, or Esc on the PIN pad in front of it): back to the Recomps grid.</summary>
    public bool RecompsFolderReturns { get; private set; }

    /// <summary>True once after coming back from the Recomps folder picker: the grid puts its highlight on the Folder button again.</summary>
    public bool TakeRecompsFolderReturn()
    {
        var was = RecompsFolderReturns;
        RecompsFolderReturns = false;
        return was;
    }

    /// <summary>True once after coming back from Recomps settings: Recomps' Store page puts the highlight on its Settings button.</summary>
    public bool RecompsSettingsReturns { get; private set; }

    public bool TakeRecompsSettingsReturn()
    {
        var was = RecompsSettingsReturns;
        RecompsSettingsReturns = false;
        return was;
    }

    /// <summary>Recomps settings were opened from the Settings chip of the Recomps grid: Back returns to the grid, not to the Store page.</summary>
    public bool RecompsSettingsFromGrid { get; private set; }

    /// <summary>True once after coming back from Recomps settings to the grid: the grid highlights its Settings chip.</summary>
    public bool RecompsSettingsGridReturns { get; private set; }

    public bool TakeRecompsSettingsGridReturn()
    {
        var was = RecompsSettingsGridReturns;
        RecompsSettingsGridReturns = false;
        return was;
    }

    /// <summary>The Settings chip of the Recomps grid: open Recomps settings (the PIN pad is in front) and come back to the grid.</summary>
    public void GoRecompsSettingsFromGrid()
    {
        Screen = LauncherScreen.RecompsSettings;
        RecompsSettingsFromGrid = true;
        Changed?.Invoke();
    }

    // Back from Recomps settings (or the PIN pad in front of it) returns to Recomps' Store page with its Settings button highlighted. Never to the grid: that would open RecompLauncher again.
    private void ReturnToRecompsStore()
    {
        if (RecompsSettingsFromGrid)
        {
            // Opened from the grid's Settings chip: back to the grid (Couchbox view; RecompLauncher view never shows the grid).
            RecompsSettingsFromGrid = false;
            RecompsSettingsGridReturns = true;
            Screen = LauncherScreen.Recomps;
            return;
        }

        RecompsSettingsReturns = true;
        StoreAppId = RecompsId;
        Screen = LauncherScreen.StoreApp;
    }

    private void ReturnToRecomps()
    {
        RecompsFolderReturns = true;
        Screen = LauncherScreen.Recomps;
    }

    /// <summary>Set every time Home opens, from what is installed.</summary>
    public void SetGamesInstalled(bool installed)
    {
        _gamesInstalled = installed;
        Index = Math.Clamp(Index, 0, Tiles.Count - 1);
    }

    /// <summary>Which Store tile has the highlight, kept for when the person comes back from an app's page.</summary>
    public int StoreIndex { get; set; }

    /// <summary>Which app the Store's app page shows ("games" unless another tile was opened).</summary>
    public string StoreAppId { get; set; } = GamesId;

    /// <summary>Which app the generic app updates screen (opened from that app's own settings, behind the PIN) is for.</summary>
    public string AppUpdatesId { get; private set; } = GamesId;

    /// <summary>Open the generic updates screen of an installed app (from that app's PIN-gated settings). The id must look like a Store id.</summary>
    public void OpenAppUpdates(string id)
    {
        AppUpdatesId = AppIdPattern.IsMatch(id) ? id : GamesId;
        Go(LauncherScreen.AppUpdates);
    }

    private static readonly System.Text.RegularExpressions.Regex AppIdPattern = new("^[a-z0-9][a-z0-9-]{0,30}$");

    /// <summary>Move to another screen from a page (the Store opening an app, Open starting the Games grid).</summary>
    public void Go(LauncherScreen screen)
    {
        RecompsSettingsFromGrid = false;
        Screen = screen;
        if (screen == LauncherScreen.Settings)
        {
            MenuIndex = FoldersMenuIndex;
        }

        Changed?.Invoke();
    }

    /// <summary>Set when Back leaves the ROMs folder picker, the Games library or Retro Games settings for Retro Games: the id of the entry that opened it ("roms-folder", "games-library" or "games-settings"). The Games page that opens next takes it.</summary>
    public string? GamesReturnEntry { get; private set; }

    /// <summary>The entry to highlight once after coming back from the picker or the library, or null. The Games page asks when it opens.</summary>
    public string? TakeGamesReturnEntry()
    {
        var was = GamesReturnEntry;
        GamesReturnEntry = null;
        return was;
    }

    // Back from Retro Games settings (or the PIN pad in front of it or in front of the ROMs folder picker or Games library) returns to Retro Games, Settings highlighted.
    private void ReturnToGames()
    {
        GamesReturnEntry = GamesEntryIds.SettingsId;
        GameSettingsReturnEntry = null;
        Screen = LauncherScreen.Games;
    }

    /// <summary>Set when Back leaves the Controller map, the ROMs folder picker or the Games library for Retro Games settings: the id of the row that opened it (the <see cref="GamesEntryIds"/> id). The settings page takes it when it opens.</summary>
    public string? GameSettingsReturnEntry { get; private set; }

    public string? TakeGameSettingsReturnEntry()
    {
        var was = GameSettingsReturnEntry;
        GameSettingsReturnEntry = null;
        return was;
    }

    // Back from the Controller map, the ROMs folder picker or the Games library returns to Retro Games settings with that row highlighted.
    private void ReturnToGameSettings()
    {
        GameSettingsReturnEntry = Screen switch
        {
            LauncherScreen.GamesLibrary => GamesEntryIds.LibraryId,
            LauncherScreen.ControllerMap => GamesEntryIds.ControllerMapId,
            _ => GamesEntryIds.RomsId,
        };
        Screen = LauncherScreen.GameSettings;
    }

    /// <summary>Set when Back leaves Box art for Retro Games settings: the Box art row there gets the highlight. The settings page takes it when it opens.</summary>
    public bool GameSettingsReturnsToBoxArt { get; private set; }

    /// <summary>Set when Back leaves the Systems page for Retro Games settings: the Systems row there gets the highlight.</summary>
    public bool GameSettingsReturnsToSystems { get; private set; }

    /// <summary>True once after coming back from Systems: the Retro Games settings page puts the highlight on its Systems row.</summary>
    public bool TakeGameSettingsSystemsReturn()
    {
        var was = GameSettingsReturnsToSystems;
        GameSettingsReturnsToSystems = false;
        return was;
    }

    /// <summary>Set when Back leaves the app updates screen for Retro Games settings: the Updates row there gets the highlight.</summary>
    public bool GameSettingsReturnsToUpdates { get; private set; }

    /// <summary>True once after coming back from the app updates screen: the Retro Games settings page puts the highlight on its Updates row.</summary>
    public bool TakeGameSettingsUpdatesReturn()
    {
        var was = GameSettingsReturnsToUpdates;
        GameSettingsReturnsToUpdates = false;
        return was;
    }

    /// <summary>True once after coming back from Box art: the Retro Games settings page puts the highlight on its Box art row.</summary>
    public bool TakeGameSettingsReturn()
    {
        var was = GameSettingsReturnsToBoxArt;
        GameSettingsReturnsToBoxArt = false;
        return was;
    }

    /// <summary>The system the Games page had filtered when Controls was opened (null for All): the Controller map starts on it. Taken once.</summary>
    public string? ControllerMapSystem { get; set; }

    /// <summary>The controller the Controller map had picked last this session (it starts on it again if it is still there).</summary>
    public Couchbox.Launcher.Apps.ControllerKey? ControllerMapController { get; set; }

    public string? TakeControllerMapSystem()
    {
        var was = ControllerMapSystem;
        ControllerMapSystem = null;
        return was;
    }

    public int Index { get; private set; }

    public string FocusId => Tiles[Index];

    /// <summary>Which Settings menu entry has the highlight.</summary>
    public int MenuIndex { get; private set; }

    public string MenuFocusId => Menu[Math.Clamp(MenuIndex, 0, Menu.Count - 1)];

    /// <summary>Which Updates button has the highlight. Only meaningful on the Updates screen.</summary>
    public int SettingsIndex { get; private set; }

    public string SettingsFocusId => SettingsButtons[SettingsIndex];

    private bool _updatesNotesShown;
    private bool _notesFocused;

    /// <summary>
    /// Set by the Updates page while its "What's new" panel is on screen. The panel is then one more stop above
    /// the buttons. When it goes away the highlight is back on a button.
    /// </summary>
    public bool UpdatesNotesShown
    {
        get => _updatesNotesShown;
        set
        {
            _updatesNotesShown = value;
            if (!value)
            {
                _notesFocused = false;
            }
        }
    }

    /// <summary>The highlight is on the "What's new" panel (never true while the panel is not shown).</summary>
    public bool NotesFocused => _notesFocused && _updatesNotesShown;

    /// <summary>Which button of the Controls page has the highlight (0 Mouse buttons, 1 Controller buttons, 2 Leave a game); kept for Back.</summary>
    public int ControlsIndex { get; set; }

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
            Index = Math.Clamp(index, 0, Tiles.Count - 1);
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
            MenuIndex = Math.Clamp(index, 0, Menu.Count - 1);
            Changed?.Invoke();
        }
    }

    /// <summary>The page of the Settings grid that has the highlight (derived: nothing else remembers it).</summary>
    public int MenuPage => SettingsGrid.PageOf(Math.Clamp(MenuIndex, 0, Menu.Count - 1));

    public int MenuPageCount => SettingsGrid.PageCount(Menu.Count);

    /// <summary>A mouse click on the page arrows: the highlight goes to the first tile of that page.</summary>
    public void FocusMenuPage(int page)
    {
        if (Screen == LauncherScreen.Settings && page >= 0 && page < MenuPageCount)
        {
            MenuIndex = page * SettingsGrid.PageSize;
            Changed?.Invoke();
        }
    }

    public void FocusSettingsButton(int index)
    {
        SettingsIndex = Math.Clamp(index, 0, SettingsButtons.Length - 1);
        _notesFocused = false;
        Changed?.Invoke();
    }

    public string Path => Screen switch
    {
        LauncherScreen.Status => "/status",
        LauncherScreen.CanRun => "/status/can-run",
        LauncherScreen.Settings => "/settings",
        LauncherScreen.Updates => "/settings/updates",
        LauncherScreen.Network => "/settings/network",
        LauncherScreen.Folders => "/settings/folders",
        LauncherScreen.Bluetooth => "/settings/bluetooth",
        LauncherScreen.Sound => "/settings/sound",
        LauncherScreen.Help => "/settings/help",
        LauncherScreen.Install => "/settings/install",
        LauncherScreen.Restart => "/settings/restart",
        LauncherScreen.Pin => "/settings/pin",
        LauncherScreen.Diagnostic => "/settings/diagnostic",
        LauncherScreen.WebSettings => "/settings/web",
        LauncherScreen.WebAccounts => "/settings/web/accounts",
        LauncherScreen.Notifications => "/settings/notifications",
        LauncherScreen.Tailscale => "/settings/tailscale",
        LauncherScreen.Controls => "/settings/controls",
        LauncherScreen.ControlsMouse => "/settings/controls/mouse",
        LauncherScreen.ControlsController => "/settings/controls/controller",
        LauncherScreen.ControlsRemote => "/settings/controls/remote",
        LauncherScreen.BoxArt => "/games/box-art",
        LauncherScreen.Systems => "/games/systems",
        LauncherScreen.Background => "/settings/background",
        LauncherScreen.RomsFolder => "/games/roms-folder",
        LauncherScreen.GameSettings => "/games/settings",
        LauncherScreen.AppUpdates => "/apps/" + AppUpdatesId + "/updates",
        LauncherScreen.GamesLibrary => "/games/library",
        LauncherScreen.ControllerMap => "/games/controller-map",
        LauncherScreen.Store => "/store",
        LauncherScreen.StoreApp => "/store/" + StoreAppId,
        LauncherScreen.Games => "/games",
        LauncherScreen.Plex => "/plex",
        LauncherScreen.PlexSettings => "/plex/settings",
        LauncherScreen.Recomps => "/recomps",
        LauncherScreen.RecompsFolder => "/recomps/folder",
        LauncherScreen.RecompsSettings => "/recomps/settings",
        LauncherScreen.PieceApp => CurrentPieceApp?.Route ?? "/",
        LauncherScreen.PieceAppSettings => CurrentPieceApp is { } piece ? piece.Route + "/settings" : "/",
        _ => "/",
    };

    private static string? AppUpdatesIdOf(string path)
    {
        const string head = "/apps/";
        const string tail = "/updates";
        if (!path.StartsWith(head, StringComparison.Ordinal) || !path.EndsWith(tail, StringComparison.Ordinal) || path.Length <= head.Length + tail.Length)
        {
            return null;
        }

        var id = path[head.Length..^tail.Length];
        return AppIdPattern.IsMatch(id) ? id : null;
    }

    // A piece app's address: its first route, or the route plus "/settings". Only for apps that are installed (the list is read again here).
    private (PieceAppInfo App, bool Settings)? PieceAppFor(string path)
    {
        foreach (var app in _pieceApps)
        {
            if (path == app.Route)
            {
                return (app, false);
            }

            if (path == app.Route + "/settings")
            {
                return (app, true);
            }
        }

        return null;
    }

    public void SyncFromPath(string path)
    {
        RefreshPieceApps();
        Screen = path switch
        {
            "/status" => LauncherScreen.Status,
            "/status/can-run" => LauncherScreen.CanRun,
            "/settings" => LauncherScreen.Settings,
            "/settings/updates" => LauncherScreen.Updates,
            "/settings/network" => LauncherScreen.Network,
            "/settings/folders" => LauncherScreen.Folders,
            "/settings/bluetooth" => LauncherScreen.Bluetooth,
            "/settings/sound" => LauncherScreen.Sound,
            "/settings/help" => LauncherScreen.Help,
            "/settings/install" => LauncherScreen.Install,
            "/settings/restart" => LauncherScreen.Restart,
            "/settings/pin" => LauncherScreen.Pin,
            "/settings/diagnostic" => LauncherScreen.Diagnostic,
            "/settings/web" => LauncherScreen.WebSettings,
            "/settings/web/accounts" => LauncherScreen.WebAccounts,
            "/settings/notifications" => LauncherScreen.Notifications,
            "/settings/tailscale" => LauncherScreen.Tailscale,
            "/settings/controls" => LauncherScreen.Controls,
            "/settings/controls/mouse" => LauncherScreen.ControlsMouse,
            "/settings/controls/controller" => LauncherScreen.ControlsController,
            "/settings/controls/remote" => LauncherScreen.ControlsRemote,
            "/games/box-art" => LauncherScreen.BoxArt,
            "/games/systems" => LauncherScreen.Systems,
            "/settings/background" => LauncherScreen.Background,
            "/games/roms-folder" => LauncherScreen.RomsFolder,
            "/games/settings" => LauncherScreen.GameSettings,
            "/games/library" => LauncherScreen.GamesLibrary,
            "/games/controller-map" => LauncherScreen.ControllerMap,
            "/store" => LauncherScreen.Store,
            "/games" => LauncherScreen.Games,
            "/plex" => LauncherScreen.Plex,
            "/plex/settings" => LauncherScreen.PlexSettings,
            "/recomps" => LauncherScreen.Recomps,
            "/recomps/folder" => LauncherScreen.RecompsFolder,
            "/recomps/settings" => LauncherScreen.RecompsSettings,
            _ when AppUpdatesIdOf(path) is not null => LauncherScreen.AppUpdates,
            _ when PieceAppFor(path) is not null => PieceAppFor(path)!.Value.Settings ? LauncherScreen.PieceAppSettings : LauncherScreen.PieceApp,
            _ when path.StartsWith("/store/", StringComparison.Ordinal) && AppIdPattern.IsMatch(path["/store/".Length..]) => LauncherScreen.StoreApp,
            _ => LauncherScreen.Home,
        };

        if (Screen is LauncherScreen.PieceApp or LauncherScreen.PieceAppSettings)
        {
            PieceAppId = PieceAppFor(path)!.Value.App.Id;
        }
        else if (Screen == LauncherScreen.StoreApp)
        {
            StoreAppId = path["/store/".Length..];
        }
        else if (Screen == LauncherScreen.AppUpdates)
        {
            AppUpdatesId = AppUpdatesIdOf(path)!;
        }

        // Retro Games settings and Box art belong to the Retro Games app: without it they are not there.
        GamesPathBlocked = false;
        if ((Screen is LauncherScreen.GameSettings or LauncherScreen.BoxArt or LauncherScreen.Systems || Screen == LauncherScreen.AppUpdates && AppUpdatesId == GamesId) && GamesInstalledCheck is { } installed && !installed())
        {
            Screen = LauncherScreen.Home;
            GamesPathBlocked = true;
        }

        // Plex and Plex settings belong to the Plex app: without it (a Pi, or removed) they are not there.
        if ((Screen is LauncherScreen.Plex or LauncherScreen.PlexSettings || Screen == LauncherScreen.AppUpdates && AppUpdatesId == PlexId) && PlexInstalledCheck is { } plexThere && !plexThere())
        {
            Screen = LauncherScreen.Home;
            GamesPathBlocked = true;
        }

        // Recomps and its folder picker belong to the Recomps app: without it (a Pi, or removed) they are not there.
        if (Screen is LauncherScreen.Recomps or LauncherScreen.RecompsFolder or LauncherScreen.RecompsSettings && RecompsInstalledCheck is { } recompsThere && !recompsThere())
        {
            Screen = LauncherScreen.Home;
            GamesPathBlocked = true;
        }

        LockPinIfHome();
        if (Screen is LauncherScreen.Status or LauncherScreen.CanRun)
        {
            MenuIndex = StatusMenuIndex;
        }
        else if (Screen == LauncherScreen.Updates)
        {
            MenuIndex = UpdatesMenuIndex;
        }
        else if (Screen == LauncherScreen.Network)
        {
            MenuIndex = NetworkMenuIndex;
        }
        else if (Screen == LauncherScreen.Folders)
        {
            MenuIndex = FoldersMenuIndex;
        }
        else if (Screen == LauncherScreen.Bluetooth)
        {
            MenuIndex = BluetoothMenuIndex;
        }
        else if (Screen is LauncherScreen.Controls or LauncherScreen.ControlsMouse or LauncherScreen.ControlsController or LauncherScreen.ControlsRemote)
        {
            MenuIndex = ControlsMenuIndex;
            if (Screen != LauncherScreen.Controls)
            {
                ControlsIndex = ControlsIndexOf(Screen);
            }
        }
        else if (Screen == LauncherScreen.Background)
        {
            MenuIndex = MenuIndexOf(BackgroundMenuId);
        }
        else if (Screen == LauncherScreen.Sound)
        {
            MenuIndex = MenuIndexOf(SoundMenuId);
        }
        else if (Screen == LauncherScreen.Help)
        {
            MenuIndex = MenuIndexOf(HelpMenuId);
        }
        else if (Screen == LauncherScreen.Install)
        {
            // The entry is only ever offered as the last one.
            _installOffered = true;
            MenuIndex = MenuIndexOf(InstallMenuId);
        }
        else if (Screen == LauncherScreen.Restart)
        {
            MenuIndex = MenuIndexOf(RestartMenuId);
        }
        else if (Screen == LauncherScreen.Tailscale)
        {
            // Only reachable once installed (Settings menu or the Store's Open), so the entry is there.
            _tailscaleInstalled = true;
            MenuIndex = MenuIndexOf(TailscaleMenuId);
        }
        else if (Screen == LauncherScreen.Pin)
        {
            MenuIndex = MenuIndexOf(PinMenuId);
        }
        else if (Screen == LauncherScreen.Diagnostic)
        {
            MenuIndex = MenuIndexOf(DiagnosticMenuId);
        }
        else if (Screen is LauncherScreen.WebSettings or LauncherScreen.WebAccounts)
        {
            MenuIndex = MenuIndexOf(WebMenuId);
        }
        else if (Screen == LauncherScreen.Notifications)
        {
            MenuIndex = MenuIndexOf(NotificationsMenuId);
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
    public bool ApplyText(string key) => (Screen is LauncherScreen.Network or LauncherScreen.Folders or LauncherScreen.StoreApp or LauncherScreen.WebAccounts or LauncherScreen.Tailscale or LauncherScreen.Games or LauncherScreen.Recomps or LauncherScreen.RecompsFolder or LauncherScreen.PieceApp or LauncherScreen.PieceAppSettings or LauncherScreen.BoxArt or LauncherScreen.Systems or LauncherScreen.Background or LauncherScreen.RomsFolder or LauncherScreen.GamesLibrary || Page is Pin.PinFlowModel) && Page?.HandleText(key) == true;

    /// <summary>The corner card an installed piece app may show on Home and the menu screens (set by the page layout; null in tests that do not use it).</summary>
    public Couchbox.Launcher.Apps.Host.PieceNotifications? PieceNotices { get; set; }

    /// <summary>True while a piece app's corner card is on screen and the keys are its to take: only on Home and the menu screens, and never over a PIN pad.</summary>
    public bool NoticeShowing => PieceNotices?.Current is not null
        && Screen is LauncherScreen.Home or LauncherScreen.Store or LauncherScreen.StoreApp or LauncherScreen.Settings or LauncherScreen.PieceApp or LauncherScreen.Games or LauncherScreen.Recomps
        && !PadShowing && Page is not Pin.PinFlowModel;

    /// <summary>
    /// OK on the card opens what it named (the app's screen), Back only closes it. Every other key does its normal job and the card stays.
    /// The page layout offers every key here first; true means the card took it and <see cref="Apply"/> is not called.
    /// </summary>
    public bool UseNotice(NavCommand command)
    {
        if (!NoticeShowing || command is not (NavCommand.Select or NavCommand.Back))
        {
            return false;
        }

        if (command == NavCommand.Back)
        {
            PieceNotices!.Dismiss();
            Changed?.Invoke();
            return true;
        }

        var app = PieceNotices!.Current!.AppId;
        PieceNotices.Open();
        if (_pieceApps.Any(a => a.Id == app) && !(Screen == LauncherScreen.PieceApp && PieceAppId == app))
        {
            OpenPieceApp(app);
        }

        Changed?.Invoke();
        return true;
    }

    public void Apply(NavCommand command)
    {
        if (RemovePromptId is not null)
        {
            if (Screen == LauncherScreen.Home)
            {
                ApplyRemovePrompt(command);
                Changed?.Invoke();
                return;
            }

            RemovePromptId = null;
        }

        // The Menu key on a game tile asks "Remove from Home?" (also while moving tiles). Anywhere else it is Settings, as always.
        if (command == NavCommand.OpenSettings && Screen == LauncherScreen.Home && AppTileOf(GrabbedId ?? FocusId) is { Removable: true } removable)
        {
            if (Reordering)
            {
                EndReorder();
            }

            Index = Math.Max(0, Tiles.ToList().IndexOf(removable.Id));
            if (BeginRemovePrompt())
            {
                return;
            }
        }

        if (Reordering)
        {
            if (Screen == LauncherScreen.Home)
            {
                ReorderApply(command);
                Changed?.Invoke();
                return;
            }

            EndReorder();
        }

        if (command is NavCommand.Home or NavCommand.OpenSettings && Page is IHoldsUserPage { HoldsUser: true })
        {
            return;
        }

        switch (command)
        {
            case NavCommand.Home:
                Notice = null;
                if (Screen == LauncherScreen.Recomps && Page is IReadyToLeavePage { ReadyToLeave: true })
                {
                    // Home always goes Home, even with the search keyboard open or a search on (Back would only clear those).
                    Screen = LauncherScreen.Home;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen is LauncherScreen.PieceApp or LauncherScreen.PieceAppSettings)
                {
                    // Home (and Guide) always go to Couchbox Home from a piece app, whatever level it is on (Back stays inside it).
                    (Page as IClosablePage)?.Close();
                    Screen = LauncherScreen.Home;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen == LauncherScreen.RecompsFolder)
                {
                    // Home always goes Home from the Recomps folder picker (Back would go up a folder first).
                    Screen = LauncherScreen.Home;
                    RecompsFolderReturns = false;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen == LauncherScreen.Games && Page is IReadyToLeavePage { ReadyToLeave: true })
                {
                    // Home always goes Home, even with the search keyboard open or a search on (Back would only clear those).
                    Screen = LauncherScreen.Home;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen is LauncherScreen.RomsFolder or LauncherScreen.GameSettings or LauncherScreen.BoxArt or LauncherScreen.Systems or LauncherScreen.AppUpdates)
                {
                    // Home always goes Home from the ROMs folder picker, Retro Games settings and Box art too (Back would go up a folder, step back or close a question first).
                    Screen = LauncherScreen.Home;
                    GamesReturnEntry = null;
                    GameSettingsReturnEntry = null;
                    GameSettingsReturnsToBoxArt = false;
                    GameSettingsReturnsToSystems = false;
                    GameSettingsReturnsToUpdates = false;
                    PlexSettingsReturnsToUpdates = false;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen == LauncherScreen.ControllerMap)
                {
                    // Home always goes Home from the Controller map, also while it waits for a button.
                    (Page as IClosablePage)?.Close();
                    Screen = LauncherScreen.Home;
                    GamesReturnEntry = null;
                    GameSettingsReturnEntry = null;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                if (Screen == LauncherScreen.GamesLibrary && Page is ILeaveForHomePage library)
                {
                    // Home always goes Home from every Games library screen. A look is stopped; a run goes on in the service.
                    library.LeaveForHome();
                    GameSettingsReturnEntry = null;
                    Screen = LauncherScreen.Home;
                    Page = null;
                    LockPinIfHome();
                    break;
                }

                BackUntil(false);
                break;
            case NavCommand.OpenSettings:
                Notice = null;
                OpenSettingsMenu();
                break;
            default:
                ApplyOne(command);
                break;
        }

        Changed?.Invoke();
    }

    private static int ControlsIndexOf(LauncherScreen screen) => screen switch
    {
        LauncherScreen.ControlsMouse => 0,
        LauncherScreen.ControlsController => 1,
        _ => 2,
    };

    private bool InSettings => Screen is LauncherScreen.Settings or LauncherScreen.Status or LauncherScreen.CanRun or LauncherScreen.Updates or LauncherScreen.Network
        or LauncherScreen.Folders or LauncherScreen.Bluetooth or LauncherScreen.Sound or LauncherScreen.Help or LauncherScreen.Install or LauncherScreen.Restart or LauncherScreen.Pin
        or LauncherScreen.Diagnostic or LauncherScreen.WebSettings or LauncherScreen.WebAccounts or LauncherScreen.Tailscale or LauncherScreen.Notifications
        or LauncherScreen.Controls or LauncherScreen.ControlsMouse or LauncherScreen.ControlsController or LauncherScreen.ControlsRemote or LauncherScreen.Background;

    // The remote's Home and Menu keys: press Back again and again through each screen's own Back handling, so a page
    // that keeps Back for itself (an install in progress, an open keyboard) keeps the person where they are.
    // Stops at Home, or at the Settings menu when stopAtSettings is set. Capped so it can never loop.
    private void BackUntil(bool stopAtSettings)
    {
        for (var i = 0; i < 12 && Screen != LauncherScreen.Home && !(stopAtSettings && Screen == LauncherScreen.Settings); i++)
        {
            var before = Screen;
            ApplyOne(NavCommand.Back);
            if (Screen == before)
            {
                return;
            }

            // The page of the screen just left is not the page of the one we are on now.
            Page = null;
        }
    }

    private void OpenSettingsMenu()
    {
        if (Screen == LauncherScreen.GamesLibrary && Page is ILeaveForHomePage library && !PadShowing)
        {
            // The Menu key leaves the Games library (a look is stopped; a run goes on in the service), then goes through Home to Settings.
            library.LeaveForHome();
            Screen = LauncherScreen.Home;
            Page = null;
            LockPinIfHome();
        }

        if (InSettings)
        {
            BackUntil(true);
            return;
        }

        BackUntil(false);
        if (Screen == LauncherScreen.Home)
        {
            // Home locked the PIN, so with a PIN session the pad shows first.
            Screen = LauncherScreen.Settings;
            MenuIndex = 0;
        }
    }

    private void ApplyOne(NavCommand command)
    {
        // Paging belongs to the Settings grid alone. Everywhere else (pages that read "anything but Back" as theirs,
        // the PIN pad, the tiles) it is dropped before any of them can see it.
        if (command is NavCommand.PagePrevious or NavCommand.PageNext && (Screen != LauncherScreen.Settings && Screen != LauncherScreen.PieceApp || PadShowing))
        {
            return;
        }

        Notice = null;
        if (PadShowing)
        {
            // The PIN pad is on screen instead of the page: the keys are the pad's, and Back leaves
            // Settings altogether. Nothing here reaches the page behind it.
            if (Page?.Handle(command) != true && command == NavCommand.Back)
            {
                if (Screen == LauncherScreen.AppUpdates && AppUpdatesId == SteamId)
                {
                    SteamSettingsReturnsToUpdates = true;
                    PieceAppId = SteamId;
                    Screen = LauncherScreen.PieceAppSettings;
                }
                else if (Screen == LauncherScreen.AppUpdates && AppUpdatesId == PlexId)
                {
                    // Entered from Plex settings: Esc on the pad goes back there, with the Updates row highlighted.
                    PlexSettingsReturnsToUpdates = true;
                    Screen = LauncherScreen.PlexSettings;
                }
                else if (Screen is LauncherScreen.RomsFolder or LauncherScreen.GamesLibrary or LauncherScreen.GameSettings or LauncherScreen.BoxArt or LauncherScreen.Systems or LauncherScreen.AppUpdates)
                {
                    // Entered from Retro Games: Esc on the pad goes back there, with that entry highlighted.
                    ReturnToGames();
                }
                else if (Screen == LauncherScreen.RecompsFolder)
                {
                    // Entered from Recomps: Esc on the pad goes back to its grid.
                    ReturnToRecomps();
                }
                else if (Screen == LauncherScreen.RecompsSettings)
                {
                    // Entered from Recomps' Store page: Esc on the pad goes back there, with Settings highlighted.
                    ReturnToRecompsStore();
                }
                else if (Screen == LauncherScreen.PieceAppSettings)
                {
                    // Entered from a piece app's screens (Steam: its Store page): Esc on the pad goes back there.
                    LeavePieceSettings();
                }
                else if (Screen == LauncherScreen.PlexSettings)
                {
                    // Entered from Plex's Store page: Esc on the pad goes back there, with Settings highlighted.
                    ReturnToPlexStore();
                }
                else
                {
                    Screen = LauncherScreen.Home;
                }
            }

            LockPinIfHome();
            return;
        }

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
            case LauncherScreen.Folders:
                // The add questions go back one at a time; Back from the list returns to Settings.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Bluetooth:
                // Pairing steps go back one at a time; Back from the list returns to Settings.
                if ((Page?.Handle(command) != true && command == NavCommand.Back) || Page is Bluetooth.BluetoothViewModel { LeaveRequested: true })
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
            case LauncherScreen.Sound:
                // The page moves between its rows and presses them; Back returns to the list with Sound output highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Pin:
                // The change flow owns the keys; Back from it returns to the list.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Diagnostic:
            case LauncherScreen.WebSettings:
            case LauncherScreen.Notifications:
            case LauncherScreen.Tailscale:
                // The page moves between its buttons and presses them; Back returns to the list.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.BoxArt:
                // The page owns its keyboard and confirm; Back from its list returns to Retro Games settings with the Box art row highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    GameSettingsReturnsToBoxArt = true;
                    Screen = LauncherScreen.GameSettings;
                }

                break;
            case LauncherScreen.Systems:
                // The page owns its rows and its warning; Back from its rows returns to Retro Games settings with the Systems row highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    GameSettingsReturnsToSystems = true;
                    Screen = LauncherScreen.GameSettings;
                }

                break;
            case LauncherScreen.AppUpdates:
                // The page owns its Update button; Back returns to the app's own settings (Retro Games or Plex settings) with the Updates row highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    if (AppUpdatesId == GamesId)
                    {
                        GameSettingsReturnsToUpdates = true;
                        Screen = LauncherScreen.GameSettings;
                    }
                    else if (AppUpdatesId == PlexId)
                    {
                        PlexSettingsReturnsToUpdates = true;
                        Screen = LauncherScreen.PlexSettings;
                    }
                    else if (AppUpdatesId == SteamId)
                    {
                        SteamSettingsReturnsToUpdates = true;
                        PieceAppId = SteamId;
                        Screen = LauncherScreen.PieceAppSettings;
                    }
                    else
                    {
                        Screen = LauncherScreen.Home;
                    }
                }

                break;
            case LauncherScreen.GameSettings:
                // The page owns its rows (and a recording); Back from its rows returns to Retro Games with the Settings button highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToGames();
                }

                break;
            case LauncherScreen.Recomps:
                // Back from the grid goes Home with Recomps highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Home;
                }

                break;
            case LauncherScreen.PieceApp:
                // The app owns its levels (tabs, dialogs, the radar); Back from its top level goes Home with its tile highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Home;
                }

                break;
            case LauncherScreen.PieceAppSettings:
                // The app's settings own their rows; Back from them returns to the app.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    LeavePieceSettings();
                }

                break;
            case LauncherScreen.RecompsFolder:
                // The page owns its folder browser (Back goes up one folder at a time); Back from its main view returns to the Recomps grid.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToRecomps();
                }

                break;
            case LauncherScreen.RecompsSettings:
                // The page owns its rows; Back from them returns to Recomps' Store page with the Settings button highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToRecompsStore();
                }

                break;
            case LauncherScreen.PlexSettings:
                // The page owns its confirm step; Back from its rows returns to Plex's Store page with the Settings button highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToPlexStore();
                }

                break;
            case LauncherScreen.RomsFolder:
                // The page owns its folder browser (Back goes up one folder at a time); Back from its main view returns to Retro Games settings.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToGameSettings();
                }

                break;
            case LauncherScreen.ControllerMap:
                // The page owns the keys while it waits for a controller button (Back cancels that); otherwise Back returns to Retro Games settings with Controls highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    (Page as IClosablePage)?.Close();
                    ReturnToGameSettings();
                }

                break;
            case LauncherScreen.GamesLibrary:
                // The library steps back through its own screens; Back from its main screen returns to Retro Games settings.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ReturnToGameSettings();
                }

                break;
            case LauncherScreen.Background:
                // The page owns its folder browser; Back from its main view returns to the menu with Background highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Controls:
                // The page moves between its two buttons; Back returns to the list with Controls highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.ControlsMouse:
            case LauncherScreen.ControlsController:
            case LauncherScreen.ControlsRemote:
                // The rows step their action; Back returns to Controls with this page's button highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    ControlsIndex = ControlsIndexOf(Screen);
                    Screen = LauncherScreen.Controls;
                }

                break;
            case LauncherScreen.WebAccounts:
                // The accounts page steps back through its own questions; Back from its list returns to Web settings.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.WebSettings;
                }

                break;
            case LauncherScreen.Restart:
                // The page moves between Cancel and Restart and presses them; Back (Esc, B) is Cancel: back to the list.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }
                else if (Page is RestartPageModel { LeaveRequested: true })
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Install:
                // Every key belongs to the page: it cancels (back to the menu) or, mid-install, ignores them.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
                }
                else if (Page is InstallModel { LeaveRequested: true })
                {
                    Screen = LauncherScreen.Settings;
                }

                break;
            case LauncherScreen.Store:
                // The grid moves and opens apps; Back is the launcher's, and goes Home with Store highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Home;
                }

                break;
            case LauncherScreen.StoreApp:
                // The page owns the keys (PIN pad, confirm, progress); Back from its details returns to the grid.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Store;
                }

                break;
            case LauncherScreen.Games:
                // Back from the grid goes Home with Games highlighted.
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Home;
                    GamesReturnEntry = null;
                }

                break;
            case LauncherScreen.Status:
                // "What this box can run" has the highlight: Select opens its screen.
                if (command == NavCommand.Select && Page is StatusReportModel { Focus: StatusButton.CanRun })
                {
                    Screen = LauncherScreen.CanRun;
                    break;
                }

                // The Status page scrolls and presses Refresh; it leaves Back to the launcher (to the Settings grid).
                if (Page?.Handle(command) != true && command == NavCommand.Back)
                {
                    Screen = LauncherScreen.Settings;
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

        LockPinIfHome();
    }

    // Screen position of a Home tile in half-tile steps: tile columns are 2 apart, and a short row is centred
    // (shifted right by half of what is missing from 4 tiles).
    private int HomeX(int index)
    {
        var row = index / HomeColumns;
        var inRow = Math.Min(HomeColumns, Tiles.Count - (row * HomeColumns));
        return ((index % HomeColumns) * 2) + (HomeColumns - inRow);
    }

    /// <summary>The tile in a Home row that is nearest (on screen) to a tile in another row; a tie goes to the left one.</summary>
    private int HomeTileInRow(int row, int from)
    {
        var x = HomeX(from);
        var first = row * HomeColumns;
        var last = Math.Min(Tiles.Count, first + HomeColumns) - 1;
        var best = first;
        for (var i = first + 1; i <= last; i++)
        {
            if (Math.Abs(HomeX(i) - x) < Math.Abs(HomeX(best) - x))
            {
                best = i;
            }
        }

        return best;
    }

    private void ApplyToTiles(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Max(0, Index - 1);
                }

                break;
            case NavCommand.Right:
                if (Screen == LauncherScreen.Home)
                {
                    Index = Math.Min(Tiles.Count - 1, Index + 1);
                }

                break;
            case NavCommand.Up:
                // One row up. A row with fewer than 4 tiles is centred on screen, so "above" means the tile that is
                // closest on screen; the first row stays put.
                if (Screen == LauncherScreen.Home && Index >= HomeColumns)
                {
                    Index = HomeTileInRow(Index / HomeColumns - 1, Index);
                }

                break;
            case NavCommand.Down:
                // One row down (nearest on screen); the last row stays put.
                if (Screen == LauncherScreen.Home && Index / HomeColumns < (Tiles.Count - 1) / HomeColumns)
                {
                    Index = HomeTileInRow(Index / HomeColumns + 1, Index);
                }

                break;
            case NavCommand.Select:
                if (Screen == LauncherScreen.Home)
                {
                    Screen = FocusId switch
                    {
                        SettingsId => LauncherScreen.Settings,
                        StoreId => LauncherScreen.Store,
                        PlexId => LauncherScreen.Plex,
                        GamesId => LauncherScreen.Games,
                        RecompsId => LauncherScreen.Recomps,
                        _ when _pieceApps.Any(a => a.Id == FocusId) => LauncherScreen.PieceApp,
                        _ when AppTileOf(FocusId) is not null => LauncherScreen.PieceApp,
                        _ => LauncherScreen.Home,
                    };
                    if (Screen == LauncherScreen.PieceApp)
                    {
                        if (AppTileOf(FocusId) is { } appTile)
                        {
                            PieceAppId = appTile.AppId;
                            AppTileOpened?.Invoke(appTile.Id);
                        }
                        else
                        {
                            PieceAppId = FocusId;
                        }
                    }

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
        var count = Menu.Count;
        MenuIndex = Math.Clamp(MenuIndex, 0, count - 1);
        var page = SettingsGrid.PageOf(MenuIndex);
        var row = SettingsGrid.RowOf(MenuIndex);
        var col = SettingsGrid.ColOf(MenuIndex);
        var lastOnPage = Math.Min(count - 1, ((page + 1) * SettingsGrid.PageSize) - 1);
        switch (command)
        {
            case NavCommand.Left:
                // Left of the first column turns back a page, landing at the end of the same row.
                if (col > 0)
                {
                    MenuIndex--;
                }
                else if (page > 0)
                {
                    MenuIndex = SettingsGrid.Landing(page - 1, row, SettingsGrid.Columns - 1, count);
                }

                break;
            case NavCommand.Right:
                // Right of the last column (or the last tile of the page) turns to the next page, at the start of the same row.
                if (col < SettingsGrid.Columns - 1 && MenuIndex < lastOnPage)
                {
                    MenuIndex++;
                }
                else if (page + 1 < MenuPageCount)
                {
                    MenuIndex = SettingsGrid.Landing(page + 1, row, 0, count);
                }

                break;
            case NavCommand.Up:
                if (row > 0)
                {
                    MenuIndex -= SettingsGrid.Columns;
                }

                break;
            case NavCommand.Down:
                // A shorter bottom row: land on its last tile. No bottom row at all: nothing.
                if (row < SettingsGrid.Rows - 1 && (page * SettingsGrid.PageSize) + SettingsGrid.Columns <= count - 1)
                {
                    MenuIndex = Math.Min(MenuIndex + SettingsGrid.Columns, lastOnPage);
                }

                break;
            case NavCommand.PagePrevious:
                if (page > 0)
                {
                    MenuIndex = SettingsGrid.Landing(page - 1, row, col, count);
                }

                break;
            case NavCommand.PageNext:
                if (page + 1 < MenuPageCount)
                {
                    MenuIndex = SettingsGrid.Landing(page + 1, row, col, count);
                }

                break;
            case NavCommand.Select:
                if (MenuFocusId == StatusMenuId)
                {
                    Screen = LauncherScreen.Status;
                }
                else if (MenuFocusId == UpdatesMenuId)
                {
                    Screen = LauncherScreen.Updates;
                    SettingsIndex = 0;
                    _notesFocused = false;
                }
                else if (MenuFocusId == NetworkMenuId)
                {
                    Screen = LauncherScreen.Network;
                }
                else if (MenuFocusId == FoldersMenuId)
                {
                    Screen = LauncherScreen.Folders;
                }
                else if (MenuFocusId == BluetoothMenuId)
                {
                    Screen = LauncherScreen.Bluetooth;
                }
                else if (MenuFocusId == SoundMenuId)
                {
                    Screen = LauncherScreen.Sound;
                }
                else if (MenuFocusId == ControlsMenuId)
                {
                    Screen = LauncherScreen.Controls;
                }
                else if (MenuFocusId == BackgroundMenuId)
                {
                    Screen = LauncherScreen.Background;
                }
                else if (MenuFocusId == HelpMenuId)
                {
                    Screen = LauncherScreen.Help;
                }
                else if (MenuFocusId == PinMenuId)
                {
                    Screen = LauncherScreen.Pin;
                }
                else if (MenuFocusId == DiagnosticMenuId)
                {
                    Screen = LauncherScreen.Diagnostic;
                }
                else if (MenuFocusId == WebMenuId)
                {
                    Screen = LauncherScreen.WebSettings;
                }
                else if (MenuFocusId == NotificationsMenuId)
                {
                    Screen = LauncherScreen.Notifications;
                }
                else if (MenuFocusId == TailscaleMenuId)
                {
                    Screen = LauncherScreen.Tailscale;
                }
                else if (MenuFocusId == InstallMenuId)
                {
                    Screen = LauncherScreen.Install;
                }
                else if (MenuFocusId == RestartMenuId)
                {
                    Screen = LauncherScreen.Restart;
                }

                break;
            case NavCommand.Back:
                Screen = LauncherScreen.Home;
                break;
        }
    }

    private void ApplyToUpdates(NavCommand command)
    {
        if (NotesFocused)
        {
            ApplyToNotes(command);
            return;
        }

        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                if (SettingsIndex == 0 && _updatesNotesShown)
                {
                    _notesFocused = true;
                }
                else
                {
                    SettingsIndex = Math.Max(0, SettingsIndex - 1);
                }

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

    // The highlight is on the "What's new" panel. The page's model scrolls it (Handle is true when it did,
    // or when there is nothing to do); Down at the bottom leaves for the first button. Select does nothing.
    private void ApplyToNotes(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                _ = Page?.Handle(command);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                if (Page?.Handle(command) != true)
                {
                    _notesFocused = false;
                    SettingsIndex = 0;
                }

                break;
        }
    }
}
