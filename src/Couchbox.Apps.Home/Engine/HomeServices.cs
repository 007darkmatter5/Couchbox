using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;

namespace Couchbox.Apps.Home;

/// <summary>Everything Home's pages and web page share: the saved files, the one connection to Home Assistant, the doorbell, the camera pictures.</summary>
public sealed class HomeServices : IDisposable
{
    public const string AppId = "home";

    public HomeServices(string appsDir, IHaTransportFactory transports, PieceNotifications notices, Func<bool>? installed = null, TimeProvider? time = null, HttpMessageHandler? cameraHandler = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        Dir = Path.Combine(appsDir, AppId);
        Transports = transports;
        Files = new HomeFiles(Dir);
        Installed = installed ?? (() => true);
        Time = time ?? TimeProvider.System;
        Notices = notices;
        // Not installed (removed while the launcher still runs): no sign-in is offered, so the connection goes quiet and no card can appear.
        Client = new HaClient(transports, () => Installed() ? Files.LoadConnection() : null, delay, Console.Error.WriteLine);
        Files.ConnectionChanged += Client.CredentialsChanged;
        Cameras = new CameraProxy(() => Installed() ? Files.LoadConnection() : null, cameraHandler);
        Doorbell = new DoorbellWatcher(Client, Files, notices, Installed, Time);
        RemoveChoice = new HomeRemoveChoice(this);
    }

    public string Dir { get; }

    public IHaTransportFactory Transports { get; }

    public HomeFiles Files { get; }

    public Func<bool> Installed { get; }

    public TimeProvider Time { get; }

    public PieceNotifications Notices { get; }

    public HaClient Client { get; }

    public CameraProxy Cameras { get; }

    public DoorbellWatcher Doorbell { get; }

    public HomeRemoveChoice RemoveChoice { get; }

    public void Dispose()
    {
        Doorbell.Dispose();
        Client.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(4));
    }
}

/// <summary>
/// The question the Store asks on Remove: keep the Home Assistant connection (address, token, hidden rooms, doorbell) for a reinstall, or forget it.
/// The removal itself deletes the app; the connection lives in APPS/home/keep, which the removal leaves alone.
/// </summary>
public sealed class HomeRemoveChoice(HomeServices home) : IPieceRemoveChoice
{
    public string AppId => HomeServices.AppId;

    public string Question => "Remove Home from this box? Home can keep the Home Assistant address and sign-in you saved, so adding it again connects right away. Forget them too?";

    public string KeepLabel => "Remove, keep connection";

    public string ForgetLabel => "Remove and forget connection";

    public void Forget() => home.Files.ForgetAll();
}
