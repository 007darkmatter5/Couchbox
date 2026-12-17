using Couchbox.Launcher.Apps;

namespace Couchbox.Tests;

/// <summary>The game engines a test GamePlayer plays with: Retro Games brings RetroArch (0.6.50), so a test that launches a game gives it that engine.</summary>
public static class EngineKit
{
    public static Func<IReadOnlyList<IGameEngine>> RetroArch(AppsPaths apps, ControllerMapStore? maps = null, Func<GameEntry, N64Plan?>? n64 = null) =>
        () => [new RetroArchEngine(apps, maps, n64)];
}
