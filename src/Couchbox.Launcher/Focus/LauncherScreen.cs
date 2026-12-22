namespace Couchbox.Launcher.Focus;

public enum LauncherScreen
{
    Home,
    Status,

    /// <summary>Status, What this box can run.</summary>
    CanRun,

    /// <summary>The Settings menu: Updates and Network.</summary>
    Settings,

    /// <summary>Settings, Updates (what Settings used to be).</summary>
    Updates,

    /// <summary>Settings, Network.</summary>
    Network,

    /// <summary>Settings, Network folders.</summary>
    Folders,

    /// <summary>Settings, Bluetooth (add and forget devices).</summary>
    Bluetooth,

    /// <summary>Settings, Notifications (TV toasts over everything), behind the PIN.</summary>
    Notifications,

    /// <summary>Settings, Sound output (the default output for everything).</summary>
    Sound,

    /// <summary>Settings, Help improve Couchbox (also the first-boot ask).</summary>
    Help,

    /// <summary>Settings, Controls (the two buttons).</summary>
    Controls,

    /// <summary>Settings, Controls, Mouse buttons.</summary>
    ControlsMouse,

    /// <summary>Settings, Controls, Controller buttons.</summary>
    ControlsController,

    /// <summary>Settings, Controls, Remote buttons.</summary>
    ControlsRemote,

    /// <summary>Retro Games, Settings, Box art (the optional ScreenScraper login), behind the PIN. Only while Retro Games is installed.</summary>
    BoxArt,

    /// <summary>Retro Games, Settings, Systems (what this box can play, and an on/off switch for each system), behind the PIN. Only while Retro Games is installed.</summary>
    Systems,

    /// <summary>Settings, Background (the Home picture).</summary>
    Background,

    /// <summary>Retro Games, ROMs folder, behind the PIN (which folder of the Games network folder holds the games).</summary>
    RomsFolder,

    /// <summary>Retro Games, Settings (leave a game, record your own buttons, test game sound, Box art), behind the PIN. Only while Retro Games is installed.</summary>
    GameSettings,

    /// <summary>An installed app's own updates screen ("Retro Games updates"), opened from that app's PIN-gated settings. Generic: any Store app can use it.</summary>
    AppUpdates,

    /// <summary>Retro Games, Games library, behind the PIN (tidy up my library, Needs attention, Undo, Import).</summary>
    GamesLibrary,

    /// <summary>Retro Games, Controls: which button of your controller each button of a console's pad reads (no PIN).</summary>
    ControllerMap,

    /// <summary>Settings, Install to this PC (only offered when running from a USB disk).</summary>
    Install,

    /// <summary>Settings, Restart (restart the whole box, after a Cancel / Restart question).</summary>
    Restart,

    /// <summary>Settings, Parental PIN (change the PIN).</summary>
    Pin,

    /// <summary>Settings, Diagnostic mode (remote help over SSH, time limited).</summary>
    Diagnostic,

    /// <summary>Settings, Web settings (the page for a computer on the home network).</summary>
    WebSettings,

    /// <summary>Settings, Web settings, Accounts (the usernames that sign in on a computer).</summary>
    WebAccounts,

    /// <summary>Settings, Tailscale (only once the Tailscale app is installed from the Store).</summary>
    Tailscale,

    /// <summary>The Store: a grid of things to install.</summary>
    Store,

    /// <summary>One app in the Store (Games): details, install, remove.</summary>
    StoreApp,

    /// <summary>The Games grid (only once Games is installed).</summary>
    Games,

    /// <summary>The "Opening Plex…" card behind Plex (only once Plex is installed). Back on Home when Plex is over.</summary>
    Plex,

    /// <summary>Plex settings (Sign out of Plex), behind the PIN. Reached from the Settings button of Plex's Store page. Only while Plex is installed.</summary>
    PlexSettings,

    /// <summary>The Recomps grid (only once Recomps is installed). Same shape as the Retro Games grid.</summary>
    Recomps,

    /// <summary>Recomps, Recomps folder (which folder of the Games network folder holds the recomps), behind the PIN. The only setting. Only while Recomps is installed.</summary>
    RecompsFolder,

    /// <summary>Recomps settings (the Interface mode: Couchbox view or RecompLauncher view), behind the PIN. Reached from the Settings button of Recomps' Store page. It never starts RecompLauncher. Only while Recomps is installed.</summary>
    RecompsSettings,
    /// <summary>A Store piece app's own screens (0.6.58+ hook, used by Weather): the app's first route, with a Home tile. Only while the app is installed.</summary>
    PieceApp,

    /// <summary>A Store piece app's settings (its first route plus "/settings"), behind the PIN. Only while the app is installed.</summary>
    PieceAppSettings,
}
