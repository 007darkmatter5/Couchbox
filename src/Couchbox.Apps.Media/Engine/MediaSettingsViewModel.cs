using Couchbox.Launcher.Focus;

namespace Couchbox.Apps.Media;

/// <summary>One line of the TV's Media settings: which service and how it is doing.</summary>
public sealed record ServiceRow(MediaService Service, string Name, string Status, bool Good);

/// <summary>
/// Media's own settings on the TV (the launcher asks for the PIN before this page shows). Read only: the status of each connection and a note that connections are
/// added on the Couchbox web page. No key is shown or typed here.
/// </summary>
public sealed class MediaSettingsViewModel : INavPage
{
    public const string Title = "Media settings";
    public const string Note = "To add or change your media apps, open the Couchbox web page on a phone or computer, then Settings, then Media.";

    private readonly MediaHub _hub;
    private readonly Func<IReadOnlyList<string>> _webAddresses;
    private IReadOnlyDictionary<MediaService, ServiceHealth>? _health;

    public MediaSettingsViewModel(MediaHub hub, Func<IReadOnlyList<string>>? webAddresses = null)
    {
        _hub = hub;
        _webAddresses = webAddresses ?? (() => []);
        Work = LoadAsync();
    }

    public Task Work { get; private set; }

    public event Action? Changed;

    public IReadOnlyList<string> WebAddresses => _webAddresses();

    public bool Checking => _health is null;

    public IReadOnlyList<ServiceRow> Rows
    {
        get
        {
            var configured = _hub.Configured;
            return MediaServices.All.Select(s =>
            {
                var saved = configured.Contains(s);
                var health = saved && _health is not null ? _health.GetValueOrDefault(s, ServiceHealth.CantReach) : saved ? ServiceHealth.Ok : ServiceHealth.NotSetUp;
                var text = saved && _health is null ? "Checking…" : MediaMessages.StatusLine(s, saved, health);
                return new ServiceRow(s, MediaServices.Name(s), text, saved && health == ServiceHealth.Ok && _health is not null);
            }).ToList();
        }
    }

    public async Task LoadAsync()
    {
        _health = null;
        Changed?.Invoke();
        _health = await _hub.ProbeAsync();
        Changed?.Invoke();
    }

    public bool HandleText(string key) => false;

    public bool Handle(NavCommand command) => command is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Select;
}
