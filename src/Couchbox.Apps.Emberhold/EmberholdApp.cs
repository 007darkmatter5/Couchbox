using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.Emberhold;

/// <summary>
/// Emberhold, a beta-only Store app piece (0.6.66 and later, PCs only). The piece carries one self-contained Godot 4 program, emberhold.x86_64, and its
/// libsigterm GDExtension (so Home's TERM makes the game save and quit by itself), next to its screen. Opening the Home tile starts that program full screen through the shared game session (the same one Retro Games and
/// Recomps use), so Couchbox hides, then shows again when the game ends. It has no settings in Couchbox.
/// </summary>
public sealed class EmberholdApp : ICouchboxApp
{
    /// <summary>The app's id, the same as in app.src.json.</summary>
    public const string AppId = "emberhold";

    public string Id => AppId;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IGameEngine>(sp => new EmberholdEngine(sp.GetRequiredService<AppsPaths>(), EmberholdEngine.PieceFolder()));
    }
}
