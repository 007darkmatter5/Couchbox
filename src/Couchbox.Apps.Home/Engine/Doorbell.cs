using Couchbox.Launcher.Apps.Host;

namespace Couchbox.Apps.Home;

/// <summary>
/// Watches the doorbell press (or person detected) entities the person picked in Home's settings and puts a corner card on Couchbox's Home and menu screens.
/// No chime. One card per ring: a second trigger inside the same ring (a person sensor flapping, a press and a detection together) is the same ring, and it never
/// stretches the 30 seconds. A card closed with Back does not come back for the same ring.
/// </summary>
public sealed class DoorbellWatcher : IDisposable
{
    public static readonly TimeSpan ShowFor = TimeSpan.FromSeconds(30);

    public const string Headline = "Someone is at the door";

    private readonly HaClient _client;
    private readonly HomeFiles _files;
    private readonly PieceNotifications _notices;
    private readonly TimeProvider _time;
    private readonly Func<bool> _installed;
    private readonly object _gate = new();
    private DateTimeOffset? _ringStart;
    private int _ringNumber;

    public DoorbellWatcher(HaClient client, HomeFiles files, PieceNotifications notices, Func<bool>? installed = null, TimeProvider? time = null)
    {
        _client = client;
        _files = files;
        _notices = notices;
        _installed = installed ?? (() => true);
        _time = time ?? TimeProvider.System;
        _client.StateChanged += OnChange;
    }

    public int Rings { get; private set; }

    /// <summary>Entities that can say "someone is there": a binary sensor or similar that turns on, or an event entity that fires.</summary>
    public static bool CanTrigger(string entityId) => entityId.StartsWith("binary_sensor.", StringComparison.Ordinal) || entityId.StartsWith("event.", StringComparison.Ordinal);

    /// <summary>True when this change is a ring: a sensor turning on, or an event entity getting a new event. The first snapshot and a thing coming back from "unavailable" are not rings.</summary>
    public static bool IsRing(HaStateChange change)
    {
        if (change.Initial || change.New is null || change.Old is null)
        {
            return false;
        }

        if (change.New.EntityId.StartsWith("event.", StringComparison.Ordinal))
        {
            return change.New.State is not ("unavailable" or "unknown") && change.Old.State != change.New.State && change.Old.State != "unavailable";
        }

        return change.New.State == "on" && change.Old.State == "off";
    }

    private void OnChange(HaStateChange change)
    {
        if (!IsRing(change) || !_installed())
        {
            return;
        }

        var settings = _files.LoadSettings().Doorbell;
        if (!settings.Ready || !settings.Triggers.Contains(change.EntityId, StringComparer.Ordinal))
        {
            return;
        }

        Trigger(settings.Camera!);
    }

    /// <summary>A ring: shows the card (unless this ring already did).</summary>
    public bool Trigger(string cameraId)
    {
        int ring;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (_ringStart is { } start && now - start < ShowFor)
            {
                return false;
            }

            _ringStart = now;
            ring = ++_ringNumber;
        }

        var name = _client.Get(cameraId)?.FriendlyName ?? HaState.Pretty(cameraId);
        var posted = _notices.Post(new PieceNotice(HomeServices.AppId, "ring-" + ring, name, Headline, HomeEndpoints.CameraUrl(cameraId), cameraId, ShowFor));
        if (posted)
        {
            Rings++;
        }

        return posted;
    }

    public void Dispose() => _client.StateChanged -= OnChange;
}
