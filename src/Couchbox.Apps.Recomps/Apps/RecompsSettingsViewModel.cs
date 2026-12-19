using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Recomps settings (the Settings button of Recomps' Store page, behind the PIN): the Interface mode. One row, Couchbox view (the default) or
/// RecompLauncher view; Select, Left or Right changes it and it is saved at once. This page never starts RecompLauncher.
/// </summary>
public sealed class RecompsSettingsViewModel(RecompsInterfaceStore store) : INavPage
{
    public const string Title = "Recomps settings";
    public const string InterfaceId = "interface";
    public const string InterfaceLabel = "Interface";
    public const string CouchboxViewText = "Couchbox view";
    public const string RecompLauncherViewText = "RecompLauncher view";
    public const string CouchboxViewHelp = "Opening Recomps shows Couchbox's simple grid of your recomps.";
    public const string RecompLauncherViewHelp = "Opening Recomps shows RecompLauncher's own full-screen Big Picture screen for your recomps folder.";
    public const string SwitchBackText = "To switch back later, open Store → Recomps → Settings.";
    public const string SavedCouchboxText = "Recomps will open in Couchbox view.";
    public const string SavedRecompLauncherText = "Recomps will open in RecompLauncher view.";
    public const string NotSavedText = "Couldn't save that. Try again.";

    public event Action? Changed;

    public RecompsInterfaceMode Mode { get; private set; } = store.Load();

    public string? Status { get; private set; }

    public static string ModeText(RecompsInterfaceMode mode) => mode == RecompsInterfaceMode.RecompLauncher ? RecompLauncherViewText : CouchboxViewText;

    public string InterfaceButtonText => InterfaceLabel + ": " + ModeText(Mode);

    public string Help => Mode == RecompsInterfaceMode.RecompLauncher ? RecompLauncherViewHelp : CouchboxViewHelp;

    public IReadOnlyList<AppButton> Buttons => [new(InterfaceId, InterfaceButtonText)];

    public string FocusId => InterfaceId;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Select:
            case NavCommand.Left:
            case NavCommand.Right:
                Toggle();
                return true;
            case NavCommand.Up:
            case NavCommand.Down:
                // One row: nothing to move to.
                return true;
            default:
                // Back (to the Store page), Home and Menu are the launcher's.
                return false;
        }
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on the row.</summary>
    public void Activate(string id)
    {
        if (id == InterfaceId)
        {
            Toggle();
        }
    }

    public void Set(RecompsInterfaceMode mode)
    {
        if (store.Save(mode))
        {
            Mode = mode;
            Status = mode == RecompsInterfaceMode.RecompLauncher ? SavedRecompLauncherText : SavedCouchboxText;
        }
        else
        {
            Status = NotSavedText;
        }

        Changed?.Invoke();
    }

    private void Toggle() => Set(Mode == RecompsInterfaceMode.RecompLauncher ? RecompsInterfaceMode.Couchbox : RecompsInterfaceMode.RecompLauncher);
}
