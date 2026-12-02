namespace Couchbox.Launcher.Share;

/// <summary>A stored answer. The install ID is never shown or logged.</summary>
public sealed record ShareChoice(bool Sharing, string? InstallId, string ChangedAt);
