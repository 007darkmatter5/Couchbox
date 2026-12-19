using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A program on a network folder (no execute bit), a game that never starts, and the leave keys: the fixes after the first VM test.</summary>
public class RecompsRunCopyTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-runcopy-");

    private string Share(string folder = "Zelda", string program = "Zelda64Recompiled")
    {
        var dir = RecompsKit.Recomp(Path.Combine(_tmp.FullName, "share"), folder, program);
        File.WriteAllText(Path.Combine(dir, "assets.dat"), "data");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "more.txt"), "more");
        // As the CIFS mount shows them: no execute bit anywhere.
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            File.SetUnixFileMode(f, (UnixFileMode)0b110_110_100);
        }

        return dir;
    }

    [Fact]
    public void A_native_program_without_the_execute_bit_needs_a_copy_but_an_executable_one_or_a_script_does_not()
    {
        var dir = Share();
        var program = Path.Combine(dir, "Zelda64Recompiled");
        Assert.True(RecompsRunCopy.NeedsCopy(program));
        File.SetUnixFileMode(program, (UnixFileMode)0b111_101_101);
        Assert.False(RecompsRunCopy.NeedsCopy(program));
        var script = Path.Combine(dir, "run.sh");
        File.WriteAllText(script, "#!/bin/sh\n");
        File.SetUnixFileMode(script, (UnixFileMode)0b110_110_100);
        Assert.False(RecompsRunCopy.NeedsCopy(script));
        Assert.False(RecompsRunCopy.NeedsCopy(Path.Combine(dir, "missing")));
    }

    [Fact]
    public void The_copy_has_the_whole_folder_and_the_program_can_run()
    {
        var dir = Share();
        var copy = Path.Combine(_tmp.FullName, "run", "z");
        var program = RecompsRunCopy.Prepare(dir, Path.Combine(dir, "Zelda64Recompiled"), copy);

        Assert.Equal(Path.Combine(copy, "Zelda64Recompiled"), program);
        Assert.False(RecompsRunCopy.NeedsCopy(program));
        Assert.True(File.GetUnixFileMode(program).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal("data", File.ReadAllText(Path.Combine(copy, "assets.dat")));
        Assert.Equal("more", File.ReadAllText(Path.Combine(copy, "sub", "more.txt")));
        Assert.False(File.GetUnixFileMode(Path.Combine(copy, "assets.dat")).HasFlag(UnixFileMode.UserExecute));
        Assert.Empty(Directory.GetFiles(copy, "*.couchbox-tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_second_start_copies_only_what_changed_and_keeps_what_the_game_wrote_in_its_copy()
    {
        var dir = Share();
        var copy = Path.Combine(_tmp.FullName, "run", "z");
        var program = Path.Combine(dir, "Zelda64Recompiled");
        RecompsRunCopy.Prepare(dir, program, copy);

        // The game wrote its own save beside its files; an untouched share file must not bring the old one back.
        File.WriteAllText(Path.Combine(copy, "assets.dat"), "saved by the game");
        File.WriteAllText(Path.Combine(dir, "sub", "more.txt"), "changed on the share, longer");
        RecompsRunCopy.Prepare(dir, program, copy);

        Assert.Equal("saved by the game", File.ReadAllText(Path.Combine(copy, "assets.dat")));
        Assert.Equal("changed on the share, longer", File.ReadAllText(Path.Combine(copy, "sub", "more.txt")));
    }

    [Fact]
    public void A_full_disk_or_a_program_outside_its_folder_throws_so_the_game_does_not_start()
    {
        var dir = Share();
        var program = Path.Combine(dir, "Zelda64Recompiled");
        Assert.Throws<IOException>(() => RecompsRunCopy.Prepare(dir, program, Path.Combine(_tmp.FullName, "run", "z"), _ => 10));
        Assert.Throws<IOException>(() => RecompsRunCopy.Prepare(dir, Path.Combine(_tmp.FullName, "elsewhere"), Path.Combine(_tmp.FullName, "run", "y")));
    }

    public void Dispose() => _tmp.Delete(true);
}

public class RecompsElfCheckTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-elf-");

    /// <summary>A minimal 64-bit ELF: header, one program header, and (when given) a PT_INTERP naming a loader.</summary>
    private string Elf(string name, ushort machine = 62, byte cls = 2, string? interpreter = null)
    {
        var bytes = new byte[64 + 56 + 64];
        bytes[0] = 0x7F; bytes[1] = (byte)'E'; bytes[2] = (byte)'L'; bytes[3] = (byte)'F';
        bytes[4] = cls; bytes[5] = 1; bytes[6] = 1;
        BitConverter.GetBytes((ushort)2).CopyTo(bytes, 16);
        BitConverter.GetBytes(machine).CopyTo(bytes, 18);
        BitConverter.GetBytes(64L).CopyTo(bytes, 32);
        BitConverter.GetBytes((ushort)64).CopyTo(bytes, 52);
        BitConverter.GetBytes((ushort)56).CopyTo(bytes, 54);
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 56);
        var text = System.Text.Encoding.ASCII.GetBytes((interpreter ?? string.Empty) + "\0");
        BitConverter.GetBytes(interpreter is null ? 1u : 3u).CopyTo(bytes, 64); // PT_LOAD or PT_INTERP
        BitConverter.GetBytes(120L).CopyTo(bytes, 64 + 8);
        BitConverter.GetBytes((long)text.Length).CopyTo(bytes, 64 + 32);
        text.CopyTo(bytes, 120);
        var file = Path.Combine(_tmp.FullName, name);
        File.WriteAllBytes(file, bytes);
        return file;
    }

    [Fact]
    public void A_static_program_and_one_whose_loader_is_here_look_fine()
    {
        Assert.Null(RecompsRunCopy.Problem(Elf("static")));
        Assert.Null(RecompsRunCopy.Problem(Elf("dyn", interpreter: "/lib64/ld-linux-x86-64.so.2"), _ => true));
    }

    [Fact]
    public void A_program_for_another_machine_or_without_its_loader_is_refused_before_anything_starts()
    {
        Assert.Contains("64-bit", RecompsRunCopy.Problem(Elf("arm", machine: 183))!);
        Assert.Contains("64-bit", RecompsRunCopy.Problem(Elf("x86", cls: 1))!);
        Assert.Contains("loader", RecompsRunCopy.Problem(Elf("noloader", interpreter: "/nonexistent/ld.so"), _ => false)!);
    }

    [Fact]
    public void A_script_a_missing_file_and_garbage_after_the_magic_are_not_judged_here()
    {
        var script = Path.Combine(_tmp.FullName, "run.sh");
        File.WriteAllText(script, "#!/bin/sh\n" + new string('#', 100));
        Assert.Null(RecompsRunCopy.Problem(script));
        Assert.Null(RecompsRunCopy.Problem(Path.Combine(_tmp.FullName, "missing")));
        var junk = Path.Combine(_tmp.FullName, "junk");
        File.WriteAllBytes(junk, [0x7F, (byte)'E', (byte)'L', (byte)'F', .. Enumerable.Repeat((byte)0xff, 300)]);
        Assert.NotNull(RecompsRunCopy.Problem(junk));
    }

    public void Dispose() => _tmp.Delete(true);
}

public class RecompsStartTests : PlayerTestBase
{
    [Fact]
    public async Task A_program_that_cannot_run_on_this_box_never_starts_RecompLauncher()
    {
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
        var root = Path.Combine(Tmp.FullName, "share", "Recomps");
        var dir = RecompsKit.Recomp(root, "Broken", "Broken", [0x7F, (byte)'E', (byte)'L', (byte)'F', .. Enumerable.Repeat((byte)0xff, 300)]);
        var game = RecompsScanner.Scan(root).Single();
        using var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: () => [new RecompsEngine(Apps)]);
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(game.ToEntry()));
        Assert.Empty(Runner.Started);
        Assert.Contains(Log, l => l.Contains("cannot run on this box"));
    }

    private GamePlayer RecompsPlayer() => new(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
        leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
        engines: () => [new RecompsEngine(Apps)]);

    private void InstallProgram()
    {
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
    }

    private RecompGame ShareGame()
    {
        var root = Path.Combine(Tmp.FullName, "share", "Recomps");
        var dir = RecompsKit.Recomp(root, "Zelda64Recompiled", "Zelda64Recompiled");
        File.SetUnixFileMode(Path.Combine(dir, "Zelda64Recompiled"), (UnixFileMode)0b110_110_100);
        return RecompsScanner.Scan(root).Single();
    }

    [Fact]
    public async Task A_program_on_a_share_without_the_execute_bit_starts_from_a_copy_RecompLauncher_is_told_about()
    {
        InstallProgram();
        var game = ShareGame();
        Assert.Equal(LaunchOutcome.Started, await RecompsPlayer().LaunchAsync(game.ToEntry()));

        var library = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Apps.RecompsDataDir, "data", "com.recomplauncher.app", "library.json"))).RootElement;
        var entry = library.GetProperty("installed").GetProperty(game.Id);
        var folder = entry.GetProperty("path").GetString()!;
        Assert.StartsWith(Path.Combine(Apps.RecompsDataDir, "run"), folder);
        Assert.NotEqual(game.Folder, folder);
        Assert.Equal("Zelda64Recompiled", entry.GetProperty("exe").GetString());
        Assert.False(RecompsRunCopy.NeedsCopy(Path.Combine(folder, "Zelda64Recompiled")));
        Assert.Contains(Log, l => l.Contains("runs from a copy"));
    }

    [Fact]
    public async Task When_the_copy_cannot_be_made_nothing_starts_so_RecompLauncher_never_shows_its_own_screen()
    {
        InstallProgram();
        var game = ShareGame();
        // The run folder cannot be created: a file sits where it must go.
        Directory.CreateDirectory(Apps.RecompsDataDir);
        File.WriteAllText(Path.Combine(Apps.RecompsDataDir, "run"), "in the way");

        Assert.Equal(LaunchOutcome.Unavailable, await RecompsPlayer().LaunchAsync(game.ToEntry()));
        Assert.Empty(Runner.Started);
    }

    private sealed class Verdict(WatchResult result) : IGameWatchdog
    {
        public Task<WatchResult> RunAsync(IRunningGame process, CancellationToken ct) => Task.FromResult(result);
    }

    private sealed class FakeEngine(WatchResult result) : IGameEngine
    {
        public string Id => "fake";

        public bool SupportsLoadingCard => false;

        public bool Handles(GameEntry game) => true;

        public bool IsInstalled(GameSystem system) => true;

        public GameCommand? Prepare(GameLaunchRequest request) => new("/bin/true", [], request.Environment, Watchdog: new Verdict(result));
    }

    private GamePlayer WithWatchdog(WatchResult result) => new(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
        leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
        engines: () => [new FakeEngine(result)]);

    [Fact]
    public async Task A_watchdog_that_says_the_game_never_started_ends_the_program_and_the_page_says_it_did_not_start()
    {
        using var player = WithWatchdog(WatchResult.NeverStarted);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        await Until(() => Runner.Last!.Terminated);
        await Until(() => !player.IsPlaying);
        Assert.True(player.DidNotStart);
    }

    [Fact]
    public async Task A_watchdog_that_says_the_game_is_over_ends_the_program_quietly()
    {
        using var player = WithWatchdog(WatchResult.Over);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        await Until(() => Runner.Last!.Terminated);
        await Until(() => !player.IsPlaying);
        Assert.False(player.DidNotStart);
    }

    [Fact]
    public async Task A_fine_watchdog_leaves_the_game_alone()
    {
        using var player = WithWatchdog(WatchResult.Fine);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        await Task.Delay(100);
        Assert.False(Runner.Last!.Terminated);
        Assert.True(player.IsPlaying);
    }
}

public class RecompsWatchdogTests
{
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task No_marker_in_time_means_the_game_never_started()
    {
        var dog = new RecompsWatchdog("/nowhere/marker", TimeSpan.FromMilliseconds(60), Quick, _ => false);
        Assert.Equal(WatchResult.NeverStarted, await dog.RunAsync(new FakeGame(), CancellationToken.None));
    }

    [Fact]
    public async Task A_marker_that_appears_and_later_stays_gone_means_the_game_is_over()
    {
        var alive = true;
        var dog = new RecompsWatchdog("m", TimeSpan.FromSeconds(5), Quick, _ => alive);
        var run = dog.RunAsync(new FakeGame(), CancellationToken.None);
        await Task.Delay(50);
        Assert.False(run.IsCompleted);
        alive = false;
        Assert.Equal(WatchResult.Over, await run.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_program_that_ends_by_itself_is_fine_either_way()
    {
        var game = new FakeGame();
        var dog = new RecompsWatchdog("m", TimeSpan.FromSeconds(5), Quick, _ => false);
        var run = dog.RunAsync(game, CancellationToken.None);
        await game.TerminateAsync();
        Assert.Equal(WatchResult.Fine, await run.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_marker_folder_name_is_the_one_RecompLauncher_uses()
    {
        Assert.Equal("own-good-game", RecompsWatchdog.FolderName("own-good-game"));
        Assert.Equal("a-b-c", RecompsWatchdog.FolderName("a b/c"));
        Assert.Equal("game", RecompsWatchdog.FolderName("..."));
        Assert.Equal(Path.Combine("lib", "playing", "x"), RecompsWatchdog.MarkerFor("lib", "x"));
    }

    [Fact]
    public void A_marker_with_a_dead_process_id_is_not_alive_and_one_with_ours_is()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, Environment.ProcessId.ToString());
            Assert.True(RecompsWatchdog.MarkerAlive(file));
            File.WriteAllText(file, "4194999");
            Assert.False(RecompsWatchdog.MarkerAlive(file));
            Assert.False(RecompsWatchdog.MarkerAlive(file + ".missing"));
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>Controller B stays with the game, as in Retro Games: both run on the same shared session and the same leave keys.</summary>
public class GameLeaveKeysTests
{
    private static InputEvent Down(ushort code) => new(InputEvent.KeyType, code, InputEvent.Down);

    [Theory]
    [InlineData((ushort)0x130)] // BTN_SOUTH (A)
    [InlineData((ushort)0x131)] // BTN_EAST (B)
    [InlineData((ushort)0x133)] // BTN_NORTH
    [InlineData((ushort)0x134)] // BTN_WEST
    [InlineData((ushort)0x13b)] // Start alone
    public void Face_buttons_and_Start_alone_never_leave_a_game(ushort code) => Assert.False(Down(code).EndsGame);

    [Theory]
    [InlineData((ushort)0x13c)] // Guide
    [InlineData((ushort)172)] // Home page key
    [InlineData((ushort)88)] // F12
    public void Guide_Home_and_F12_leave(ushort code) => Assert.True(Down(code).EndsGame);

    [Theory]
    [InlineData((ushort)1)] // KEY_ESC
    [InlineData((ushort)158)] // KEY_BACK
    public void Esc_and_Back_never_leave_RecompLauncher_Retro_Games_or_Plex(ushort code)
    {
        Assert.False(Down(code).EndsGame);
        Assert.False(Down(code).Leaves(LeaveKeys.Game));
        Assert.False(Down(code).Leaves(LeaveKeys.Plex));
    }

    [Theory]
    [InlineData((ushort)0x13c)] // BTN_MODE (Guide)
    [InlineData((ushort)172)] // KEY_HOMEPAGE
    [InlineData((ushort)88)] // KEY_F12
    public void Home_Guide_and_F12_leave_every_full_screen_app(ushort code)
    {
        Assert.True(Down(code).Leaves(LeaveKeys.Game));
        Assert.True(Down(code).Leaves(LeaveKeys.Plex));
    }
}
