using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.TestApp;

/// <summary>
/// Test App, a tiny beta-only Store app piece (0.6.66) for trying install, open and remove. Its one screen says "Test App" and its version.
/// It has no settings, no services and no files of its own.
/// </summary>
public sealed class TestApp : ICouchboxApp
{
    /// <summary>The app's id, the same as in app.src.json.</summary>
    public const string AppId = "test-app";

    /// <summary>The version this screen shows. It is the version in app.src.json (a test keeps the two the same).</summary>
    public const string Version = "1.0";

    public string Id => AppId;

    public void ConfigureServices(IServiceCollection services)
    {
    }
}
