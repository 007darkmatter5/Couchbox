using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Steam;

/// <summary>
/// Steam's own settings (the Settings button of Steam's Store page, behind the PIN, never in the box's Settings): free space, "Steam is using X GB",
/// the library folder and the generic app Updates row. Nothing else.
/// </summary>
public sealed class SteamSettingsPageModel : INavPage
{
    public const string Title = "Steam settings";
    public const string UpdatesId = "updates";
    public const string UpdatesLabel = "Updates";

    private readonly Func<SteamStorageInfo> _measure;
    private readonly Func<PendingAppUpdate?>? _pendingUpdate;
    private readonly string _libraryDir;
    private SteamStorageInfo? _info;

    public SteamSettingsPageModel(Func<SteamStorageInfo>? measure = null, Func<PendingAppUpdate?>? pendingUpdate = null, string? libraryDir = null)
    {
        _libraryDir = libraryDir ?? SteamApp.LibraryDir;
        _measure = measure ?? (() => SteamStorage.Measure(_libraryDir));
        _pendingUpdate = pendingUpdate;
    }

    public event Action? Changed;

    /// <summary>Raised when the Updates row is pressed: open the generic updates screen for Steam.</summary>
    public event Action? UpdatesRequested;

    public IReadOnlyList<string> Lines =>
    [
        SteamStorage.FreeLine(_info ?? SteamStorageInfo.Unknown with { FreeBytes = SteamStorage.Disk(_libraryDir).Free, TotalBytes = SteamStorage.Disk(_libraryDir).Total }),
        SteamStorage.UsingLine(_info),
        SteamStorage.LibraryLine(_libraryDir),
    ];

    public IReadOnlyList<AppButton> Buttons => [new(UpdatesId, UpdatesText())];

    public string FocusId => UpdatesId;

    private string UpdatesText()
    {
        try
        {
            return UpdatesLabel + ": " + (_pendingUpdate?.Invoke()?.Reason ?? AppUpdatePageModel.UpToDateText);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return UpdatesLabel + ": " + AppUpdatePageModel.UpToDateText;
        }
    }

    /// <summary>Counts what the library holds, off the page's thread, then redraws. Safe to call more than once.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var info = await Task.Run(_measure, ct);
            _info = info;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Select:
                UpdatesRequested?.Invoke();
                return true;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                // The one row is always the highlighted one.
                return true;
            default:
                // Back (to Steam's Store page), Home and Menu are the launcher's.
                return false;
        }
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on the Updates row.</summary>
    public void Activate(string id)
    {
        if (id == UpdatesId)
        {
            UpdatesRequested?.Invoke();
        }
    }
}
