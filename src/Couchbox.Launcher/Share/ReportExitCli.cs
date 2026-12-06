using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Share;

/// <summary>
/// <c>Couchbox.Launcher --report-exit launcher|updater</c>, run by systemd (as root) from ExecStopPost.
/// Records a crash item when the service ended badly and sharing is on. Always returns 0.
/// </summary>
public static class ReportExitCli
{
    public const string UpdaterProcess = "couchbox-updater";
    public const string LauncherProcess = "couchbox-launcher";
    private const int JournalLines = 60;

    public static async Task<int> RunAsync(
        string[] args,
        ShareContext? ctx = null,
        Func<string, string?>? env = null,
        Func<string, Task<string>>? journal = null)
    {
        try
        {
            ctx ??= ShareContext.Default;
            env ??= Environment.GetEnvironmentVariable;
            journal ??= ReadJournalAsync;
            var who = args.Length > 0 ? args[0] : string.Empty;
            if (who is not ("launcher" or "updater") || !CrashRecorder.IsOn(ctx))
            {
                return 0;
            }

            var result = env("SERVICE_RESULT") ?? string.Empty;
            var abnormal = who == "launcher"
                ? result is not ("success" or "")
                : result is "signal" or "core-dump" or "watchdog" or "timeout"
                    || (result == "exit-code" && env("EXIT_STATUS") == UnhandledExitText);
            if (!abnormal)
            {
                return 0;
            }

            int? exitCode = null;
            string? signal = null;
            var status = env("EXIT_STATUS") ?? string.Empty;
            switch (env("EXIT_CODE"))
            {
                case "exited" when int.TryParse(status, out var n):
                    exitCode = n;
                    break;
                case "killed" or "dumped":
                    signal = status.StartsWith("SIG", StringComparison.Ordinal) ? status[3..] : status;
                    break;
            }

            var excerpt = string.Empty;
            var invocation = env("INVOCATION_ID") ?? string.Empty;
            if (Regex.IsMatch(invocation, "^[0-9a-fA-F]{32}$"))
            {
                try
                {
                    excerpt = await journal(invocation);
                }
                catch (Exception)
                {
                }
            }

            CrashRecorder.Record(
                ctx,
                who == "launcher" ? "launcher_crash" : "updater_crash",
                who == "launcher" ? LauncherProcess : UpdaterProcess,
                excerpt,
                exitCode,
                signal);
        }
        catch (Exception)
        {
        }

        return 0;
    }

    /// <summary>The exit status UpdaterCli uses only for an unhandled exception.</summary>
    public const string UnhandledExitText = "70";

    private static async Task<string> ReadJournalAsync(string invocationId)
    {
        var psi = new ProcessStartInfo("journalctl")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("_SYSTEMD_INVOCATION_ID=" + invocationId);
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("cat");
        psi.ArgumentList.Add("--no-pager");
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add(JournalLines.ToString());
        using var process = Process.Start(psi);
        if (process is null)
        {
            return string.Empty;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var text = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? await text : string.Empty;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill();
            }
            catch (Exception)
            {
            }

            return string.Empty;
        }
    }
}
