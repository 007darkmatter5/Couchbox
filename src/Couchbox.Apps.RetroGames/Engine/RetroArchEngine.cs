namespace Couchbox.Launcher.Apps;

/// <summary>
/// The RetroArch runner of Retro Games (moved out of Couchbox in 0.6.50, Retro Games 1.2): the settings file written before every game, the
/// per-console controller profiles, the Nintendo 64 and arcade preparation, and the sandboxed flatpak command. Plays every system that has no engine of its own.
/// </summary>
public sealed class RetroArchEngine(AppsPaths apps, ControllerMapStore? padMaps = null, Func<GameEntry, N64Plan?>? n64 = null) : IGameEngine
{
    public const string EngineId = "retroarch";

    public string Id => EngineId;

    public bool SupportsLoadingCard => true;

    public bool Handles(GameEntry game) => IsRetroArch(game.Engine);

    public static bool IsRetroArch(string? engine) => engine is null || engine == EngineId;

    public bool IsInstalled(GameSystem system) => IsRetroArch(system.Engine) && CoreThere(apps, system);

    /// <summary>The core is there (the system's own, or its fallback).</summary>
    public static bool CoreThere(AppsPaths apps, GameSystem system) =>
        File.Exists(Path.Combine(apps.CoresDir, system.Core)) || (system.FallbackCore is { } fallback && File.Exists(Path.Combine(apps.CoresDir, fallback)));

    public GameCommand? Prepare(GameLaunchRequest request)
    {
        var game = request.Game;
        // Nintendo 64 (0.6.46): the core is chosen per game (ParaLLEl, or Mupen64Plus-Next as the fallback); every other system has its one core.
        N64Plan? plan = null;
        try
        {
            plan = n64?.Invoke(game);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            plan = null;
        }

        if (!File.Exists(Path.Combine(request.Apps.CoresDir, plan?.CoreFile ?? game.Core)))
        {
            return null;
        }

        if (plan is not null)
        {
            request.Log($"couchbox-games: Nintendo 64 game, core {(plan.Core == N64Core.ParaLLEl ? "ParaLLEl" : "Mupen64Plus-Next")} ({plan.Why}), picture {plan.Resolution}x");
        }

        RetroArchConfig.Write(request.Games, request.Apps, request.AudioDevice, game, padMaps, request.Verbose, request.LoadingCard, request.PlayerOne, plan);
        var args = RetroArchLaunch.FlatpakArgs(request.Games, request.Apps, game, request.SoftwareGraphics, verbose: request.Verbose, coreFile: plan?.CoreFile);
        var (file, startArgs) = GameLaunch.Command(GamePlayer.FlatpakBinary, args, request.SetprivPresent);
        return new GameCommand(file, startArgs, request.Environment, GameApps.RetroArch);
    }
}
