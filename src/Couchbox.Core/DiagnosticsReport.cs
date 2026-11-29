namespace Couchbox.Core;

internal static class DiagnosticsReport
{
    public const string Latest = "/var/lib/couchbox/diagnostics/latest.txt";

    public static async Task<string> ReadAsync(bool refresh)
    {
        if (refresh || !File.Exists(Latest))
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            await ProcessText.RunAsync("/usr/lib/couchbox/couchbox-diag", [], cancel.Token);
        }

        if (!File.Exists(Latest))
        {
            return "The hardware report has not been written yet.";
        }

        return await File.ReadAllTextAsync(Latest);
    }
}
