using Couchbox.Launcher.Diagnostics;

namespace Couchbox.Launcher.Apps;

/// <summary>What Retro Games > Settings > Test game sound says. Heard is true only when the chime played without an error.</summary>
public sealed record GameSoundResult(bool Played, string Message);

/// <summary>
/// Plays the Couchbox chime the way a game plays sound: the same setpriv + flatpak run command (same sandbox, same
/// environment), the same ALSA device from <see cref="GameAudio"/>, with python3 from the emulator's runtime instead of
/// RetroArch. If this is heard, games are heard. The page never plays anything by itself and never elevates.
/// </summary>
public sealed class GameSoundTest
{
    public const string ScriptName = "sound-test.py";
    public const string ChimeName = "chime.wav";
    public const string DefaultChime = "/usr/share/couchbox/chime.wav";

    public const string NoOutputText = "No sound output was found on this box.";
    public const string NotInstalledText = "Install Retro Games from the Store first.";
    public const string BusyDeviceText = "Another program is using the sound right now. Try again in a moment.";
    public const string FailedText = "Couldn't play the test sound.";
    public const string PlayingText = "Playing…";
    public const string GameRunningText = "A game is running right now. Try again when it is over.";

    /// <summary>Exit codes of the script: 0 played, 2 could not open the device, 3 the sound or its settings were not usable.</summary>
    public const int ExitOpenFailed = 2;

    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(15);

    /// <summary>
    /// ALSA through ctypes: python3 and libasound are in the flatpak runtime, aplay is not. Plays the WAV on the named
    /// device and exits 0 (played), 2 (could not open: the reason is on stderr) or 3 (unusable sound or settings).
    /// </summary>
    public const string Script = """
        import ctypes, sys, wave

        # SND_PCM_FORMAT_U8 = 1, S16_LE = 2 (by sample width); SND_PCM_ACCESS_RW_INTERLEAVED = 3
        FORMATS = {1: 1, 2: 2}


        def main():
            device, path = sys.argv[1].encode(), sys.argv[2]
            try:
                with wave.open(path, "rb") as w:
                    channels, width, rate, frames = w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getnframes()
                    data = w.readframes(frames)
            except Exception as e:
                print("cannot read the sound:", e, file=sys.stderr)
                return 3
            if width not in FORMATS or frames == 0:
                print("unsupported sound", file=sys.stderr)
                return 3
            alsa = ctypes.CDLL("libasound.so.2")
            alsa.snd_strerror.restype = ctypes.c_char_p
            alsa.snd_pcm_writei.restype = ctypes.c_long
            alsa.snd_pcm_writei.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_ulong]
            pcm = ctypes.c_void_p()
            err = alsa.snd_pcm_open(ctypes.byref(pcm), device, 0, 0)  # SND_PCM_STREAM_PLAYBACK
            if err < 0:
                print(alsa.snd_strerror(err).decode(), file=sys.stderr)
                return 2
            # soft_resample on, 0.5 s of latency
            err = alsa.snd_pcm_set_params(pcm, FORMATS[width], 3, channels, rate, 1, 500000)
            if err < 0:
                print(alsa.snd_strerror(err).decode(), file=sys.stderr)
                alsa.snd_pcm_close(pcm)
                return 3
            written = alsa.snd_pcm_writei(pcm, data, frames)
            if written < 0:
                alsa.snd_pcm_recover(pcm, int(written), 1)
            alsa.snd_pcm_drain(pcm)
            alsa.snd_pcm_close(pcm)
            return 0 if written > 0 else 4


        sys.exit(main())
        """;

    private readonly IGameRunner _runner;
    private readonly GamesPaths _games;
    private readonly AppsPaths _apps;
    private readonly SoundPaths _sound;
    private readonly Func<bool> _gameRunning;
    private readonly Func<string, bool> _fileExists;
    private readonly string _chime;
    private readonly TimeSpan _limit;
    private readonly Action<string> _log;
    private int _running;

    public GameSoundTest(
        IGameRunner runner,
        GamesPaths games,
        AppsPaths apps,
        Func<bool> gameRunning,
        SoundPaths? sound = null,
        Func<string, bool>? fileExists = null,
        string chimePath = DefaultChime,
        TimeSpan? limit = null,
        Action<string>? log = null)
    {
        _runner = runner;
        _games = games;
        _apps = apps;
        _gameRunning = gameRunning;
        _sound = sound ?? SoundPaths.Default;
        _fileExists = fileExists ?? File.Exists;
        _chime = chimePath;
        _limit = limit ?? TimeLimit;
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    /// <summary>True while a test is playing (only one at a time).</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    public async Task<GameSoundResult> RunAsync(CancellationToken ct = default)
    {
        if (_gameRunning())
        {
            return new GameSoundResult(false, GameRunningText);
        }

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return new GameSoundResult(false, PlayingText);
        }

        try
        {
            var output = AppSound.Output(AppsCore.GamesId, _sound);
            if (output is null)
            {
                return new GameSoundResult(false, NoOutputText);
            }

            if (!InstalledStore.IsInstalled(_apps, AppsCore.GamesId) || !_fileExists(GamePlayer.FlatpakBinary))
            {
                return new GameSoundResult(false, NotInstalledText);
            }

            if (!Prepare())
            {
                return new GameSoundResult(false, FailedText);
            }

            var args = RetroArchLaunch.SoundTestArgs(_games, output.Device);
            var (file, startArgs) = GameLaunch.Command(GamePlayer.FlatpakBinary, args, _fileExists(GameLaunch.SetprivBinary));
            var process = _runner.Start(file, startArgs, GameEnvironment.For(GameEnvironment.RuntimeDir(_games)));
            if (process is null)
            {
                _log("couchbox-games: sound test could not start");
                return new GameSoundResult(false, NotInstalledText);
            }

            var done = await Task.WhenAny(process.Exited, Task.Delay(_limit, ct));
            if (done != process.Exited)
            {
                await process.TerminateAsync();
                _log("couchbox-games: sound test timed out");
                return new GameSoundResult(false, FailedText);
            }

            var code = await process.Exited;

            // stderr arrives a moment after the exit.
            await Task.Delay(100, CancellationToken.None);
            _log($"couchbox-games: sound test exit={code}");
            return Map(code, process.ErrorText, output.Label);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-games: sound test failed: {e.GetType().Name}");
            return new GameSoundResult(false, FailedText);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>The plain sentence for one finished test.</summary>
    public static GameSoundResult Map(int exitCode, string stderr, string label)
    {
        if (exitCode == 0)
        {
            var where = label.Length > 0 ? label : "the chosen output";
            return new GameSoundResult(true, $"Played the test sound on {where}. If you heard it, games have sound too.");
        }

        if (stderr.Contains("not installed", StringComparison.OrdinalIgnoreCase) || stderr.Contains("No such ref", StringComparison.OrdinalIgnoreCase))
        {
            return new GameSoundResult(false, NotInstalledText);
        }

        if (exitCode == ExitOpenFailed && stderr.Contains("busy", StringComparison.OrdinalIgnoreCase))
        {
            return new GameSoundResult(false, BusyDeviceText);
        }

        return new GameSoundResult(false, FailedText);
    }

    // Fresh script and chime in the run folder (RAM, the launcher user's), each written aside and renamed into place.
    private bool Prepare()
    {
        try
        {
            if (!_fileExists(_chime))
            {
                return false;
            }

            Directory.CreateDirectory(_games.RunDir);
            var script = Path.Combine(_games.RunDir, ScriptName);
            File.WriteAllText(script + ".tmp", Script);
            File.Move(script + ".tmp", script, overwrite: true);
            var chime = Path.Combine(_games.RunDir, ChimeName);
            File.Copy(_chime, chime + ".tmp", overwrite: true);
            File.Move(chime + ".tmp", chime, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
