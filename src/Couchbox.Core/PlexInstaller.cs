using System.Diagnostics;

namespace Couchbox.Core;

public sealed class PlexInstaller
{
    private readonly object _gate = new();
    private string _state = "idle";
    private int _code;
    private string _tail = "";

    public object Snapshot()
    {
        lock (_gate)
        {
            return new { state = _state, code = _code, tail = _tail };
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_state == "running")
            {
                return;
            }

            _state = "running";
            _code = 0;
            _tail = "Starting the Plex HTPC download.";
        }

        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        var psi = new ProcessStartInfo("sudo", "-n")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/usr/lib/couchbox/couchbox-plex-install");
        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                Finish(1, "The installer did not start.");
                return;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdoutTask, stderrTask);
            await process.WaitForExitAsync();
            var text = (stdoutTask.Result + "\n" + stderrTask.Result).Trim();
            var lines = text.Split('\n');
            var tail = string.Join('\n', lines.TakeLast(12));
            Finish(process.ExitCode, tail.Length == 0 ? "The installer finished without output." : tail);
        }
        catch (Exception ex)
        {
            Finish(1, ex.Message);
        }
    }

    private void Finish(int code, string tail)
    {
        lock (_gate)
        {
            _code = code;
            _tail = tail;
            _state = code == 0 ? "done" : "error";
        }

        Console.WriteLine($"couchbox-core: plex install state={_state} code={code}");
    }
}
