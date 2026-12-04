using System.Diagnostics;

namespace Couchbox.Launcher.Network;

public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Runs a program with an argument list. No shell, so nothing the person typed is ever parsed as a command.</summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellation = default);
}

public sealed class ProcessRunner : ICommandRunner
{
    private readonly IReadOnlyDictionary<string, string>? _environment;

    public ProcessRunner(IReadOnlyDictionary<string, string>? environment = null) => _environment = environment;

    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellation = default)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var pair in _environment ?? new Dictionary<string, string>())
        {
            info.Environment[pair.Key] = pair.Value;
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return new CommandResult(127, string.Empty, "could not start");
            }

            process.StandardInput.Close();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            cts.CancelAfter(timeout);
            var output = process.StandardOutput.ReadToEndAsync(cts.Token);
            var error = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token);
                return new CommandResult(process.ExitCode, await output, await error);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return new CommandResult(124, string.Empty, "timed out");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new CommandResult(127, string.Empty, "not installed");
        }
    }
}
