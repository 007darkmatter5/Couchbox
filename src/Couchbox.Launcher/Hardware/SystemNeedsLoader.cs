using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Hardware;

/// <summary>Reads the Systems data: the image's file (graphics rules, shared reasons) with the per-system rows the apps bring merged in. Read fresh each time; the files are tiny.</summary>
public sealed class SystemNeedsLoader(HardwarePaths paths, IEnumerable<ISystemNeedsSource> sources)
{
    public SystemNeeds? Load() => SystemNeeds.Load(paths.NeedsFile, sources.Select(s => s.NeedsJson));
}
