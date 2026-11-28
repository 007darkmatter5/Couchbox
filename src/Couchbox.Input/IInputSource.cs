namespace Couchbox.Input;

public interface IInputSource
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>
    /// Set when this source is a placeholder for a later milestone.
    /// </summary>
    string? UnavailableReason { get; }

    IReadOnlyList<InputDeviceInfo> Devices { get; }
    event Action<NavAction, SourceInfo>? Emitted;
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}
