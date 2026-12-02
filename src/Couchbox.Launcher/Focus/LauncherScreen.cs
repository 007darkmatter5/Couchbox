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

    /// <summary>Settings, Help improve Couchbox (also the first-boot ask).</summary>
    Help,
}
