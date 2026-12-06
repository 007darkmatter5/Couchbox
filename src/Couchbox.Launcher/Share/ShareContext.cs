using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Share;

/// <summary>Everything sending touches, in one place so tests can swap paths, clock, handler and timeout.</summary>
public sealed class ShareContext
{
    public const string IntakeUrl = "https://couchbox-intake.lv426.cloud";

    public ShareChoicePaths Share { get; init; } = ShareChoicePaths.Default;

    public UpdatePaths Update { get; init; } = UpdatePaths.Default;

    public DiagnosticsPaths Diagnostics { get; init; } = DiagnosticsPaths.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Null means a normal network handler.</summary>
    public HttpMessageHandler? Handler { get; init; }

    public string BaseUrl { get; init; } = IntakeUrl;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>pc, pi4, pi5 or null. Null here means ask UpdatePaths.</summary>
    public Func<string?>? Target { get; init; }

    public static ShareContext Default { get; } = new();

    public string? DetectTarget() => Target is null ? Update.DetectTarget() : Target();
}
