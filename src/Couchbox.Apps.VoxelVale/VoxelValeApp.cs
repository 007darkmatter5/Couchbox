using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.VoxelVale;

/// <summary>
/// VoxelVale, a beta-only Store app piece (0.6.66 and later, PCs only). The piece carries one self-contained Godot 4.8 program, VoxelVale.x86_64,
/// next to its screen. Opening the Home tile starts that program full screen through the shared game session (the same one Retro Games and
/// Recomps use), so Couchbox hides, then shows again when the game ends. It has no settings in Couchbox.
/// </summary>
public sealed class VoxelValeApp : ICouchboxApp
{
    /// <summary>The app's id, the same as in app.src.json.</summary>
    public const string AppId = "voxelvale";

    public string Id => AppId;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IGameEngine>(sp => new VoxelValeEngine(sp.GetRequiredService<AppsPaths>(), VoxelValeEngine.PieceFolder()));
    }
}
