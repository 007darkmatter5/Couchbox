namespace Couchbox.Apps.Emberhold;

/// <summary>
/// Leaving Emberhold with Home (or the Power menu, or the leave-game pad combination) must not lose progress. The shared game session ends
/// a game by sending TERM to the whole process tree, then KILL a few seconds later; Godot does not save on TERM (it saves at dawn and when
/// the game is quit from its own menu or the window is closed). cage has no way to ask a window to close, so this app does what a person
/// would: its start script makes the game ignore TERM, and when TERM arrives it presses the game's own keys on a virtual keyboard
/// (Esc for the pause menu, Up to wrap to its last item, Enter) which is "Save &amp; Quit to Desktop" in the pause menu and "Quit" on the
/// title screen, up to three times because Esc also closes a pause menu that was already open. If anything about that is not possible (no python3, no /dev/uinput, the menu did not
/// react) the game is stopped the old way a moment later, and the Store note still tells players to quit from the pause menu.
/// Both files are written into the app's own run/ folder at every start (they are tiny), so they go with the app on Remove.
/// </summary>
public static class EmberholdQuit
{
    public const string ScriptName = "emberhold-start.sh";
    public const string HelperName = "emberhold-quit.py";
    public const string Shell = "/bin/bash";

    /// <summary>Starts the game ($1, then its arguments) with TERM ignored; on TERM asks the game to save and quit, then makes sure.</summary>
    public const string StartScript = """
#!/bin/bash
# Couchbox: starts Emberhold so that leaving with Home saves the game. See Couchbox.Apps.Emberhold/Engine/EmberholdQuit.cs.
game=$1
shift
here=$(dirname "$0")
helper="$here/emberhold-quit.py"
log="$(dirname "${HOME:-/tmp/x}")/quit.log"
: > "$log" 2>/dev/null || log=/dev/null

# TERM stays ignored in the game (an ignored signal survives exec), so the session's first stop signal reaches this script only.
( trap '' TERM; exec "$game" "$@" ) &
pid=$!

on_term() {
  echo "$(date +%T) TERM: asking the game to save and quit" >> "$log"
  if [ -f "$helper" ] && command -v python3 >/dev/null 2>&1; then
    python3 "$helper" "$pid" >> "$log" 2>&1 &
    hp=$!
    # The session kills everything 4 s after TERM; give the game up to about 3.5 s to save and leave on its own.
    hdone=
    for _ in $(seq 1 35); do
      kill -0 "$pid" 2>/dev/null || break
      if [ -z "$hdone" ] && ! kill -0 "$hp" 2>/dev/null; then
        hdone=1
        # The helper could not even start (no /dev/uinput, ...): stop the game now, as the session would have.
        wait "$hp" || break
      fi
      sleep 0.1
    done
    kill "$hp" 2>/dev/null
  fi
  if kill -0 "$pid" 2>/dev/null; then
    echo "$(date +%T) the game is still running: stopping it" >> "$log"
    kill -KILL "$pid" 2>/dev/null
  else
    echo "$(date +%T) the game has ended" >> "$log"
  fi
}
trap on_term TERM

wait "$pid"
rc=$?
# A trapped signal ends "wait" early: wait again until the game is really over.
while kill -0 "$pid" 2>/dev/null; do
  wait "$pid"
  rc=$?
done
# The game is over now: its own exit status (0 for a normal quit) is what the session should see, not the 143 of the interrupted wait.
wait "$pid" 2>/dev/null && rc=0 || { s=$?; [ "$s" -ne 127 ] && rc=$s; }
exit "$rc"
""";

    /// <summary>The helper: a virtual keyboard that presses Esc, Up, Enter (up to three times) until the game saved or ended.</summary>
    public const string QuitHelper = """
#!/usr/bin/env python3
# Couchbox: presses Emberhold's own "Save & Quit" keys on a virtual keyboard. usage: emberhold-quit.py GAME_PID
# Esc opens the pause menu (or closes it / build mode / a craft menu / the new-game question), Up wraps to its last item
# (Save & Quit to Desktop, or Quit on the title screen) and Enter picks it. Esc toggles, so a second round covers a pause menu that was already open.
# A keyboard, not a pad: a second pad appearing and vanishing confuses Chromium's gamepad list (the player's own pad stops working at Home).
import fcntl, os, struct, sys, time

UI_SET_EVBIT, UI_SET_KEYBIT = 0x40045564, 0x40045565
UI_DEV_CREATE, UI_DEV_DESTROY = 0x5501, 0x5502
EV_SYN, EV_KEY = 0, 1
KEY_ESC, KEY_ENTER, KEY_UP, KEY_DOWN = 1, 28, 103, 108
SETTLE = 0.5

def make_keyboard():
    fd = os.open("/dev/uinput", os.O_WRONLY | os.O_NONBLOCK)
    for kind, arg in [(UI_SET_EVBIT, EV_KEY), (UI_SET_EVBIT, EV_SYN)] + [(UI_SET_KEYBIT, k) for k in (KEY_ESC, KEY_ENTER, KEY_UP, KEY_DOWN)]:
        fcntl.ioctl(fd, kind, arg)
    zeros = struct.pack("<64i", *([0] * 64))
    dev = b"Couchbox Emberhold quit keyboard".ljust(80, b"\0") + struct.pack("<HHHHI", 3, 0x1209, 0x0001, 0x0100, 0) + zeros * 4
    os.write(fd, dev)
    fcntl.ioctl(fd, UI_DEV_CREATE)
    return fd

def send(fd, code, value):
    os.write(fd, struct.pack("llHHi", 0, 0, EV_KEY, code, value))
    os.write(fd, struct.pack("llHHi", 0, 0, EV_SYN, 0, 0))

def tap(fd, key, gap):
    send(fd, key, 1); time.sleep(0.07); send(fd, key, 0); time.sleep(gap)

def one_round(fd):
    tap(fd, KEY_ESC, 0.25)
    tap(fd, KEY_UP, 0.15)
    tap(fd, KEY_ENTER, 0.1)

def alive(pid):
    return os.path.exists("/proc/%d" % pid)

def saved_since(started):
    base = os.environ.get("XDG_DATA_HOME", "")
    path = os.path.join(base, "godot", "app_userdata", "Emberhold", "emberhold_save.json")
    try:
        return os.stat(path).st_mtime >= started
    except OSError:
        return False

def main():
    pid = int(sys.argv[1])
    t0 = time.time()
    started = t0 - 1
    fd = make_keyboard()
    try:
        time.sleep(SETTLE)
        for n in (1, 2, 3):
            if not alive(pid):
                break
            one_round(fd)
            print("round %d done after %.1f s" % (n, time.time() - t0), flush=True)
            time.sleep(0.3)
            if not alive(pid) or saved_since(started):
                break
    finally:
        try:
            fcntl.ioctl(fd, UI_DEV_DESTROY)
        except OSError:
            pass
    print(("saved" if saved_since(started) else "no new save seen") + " after %.1f s" % (time.time() - t0), flush=True)

main()
""";

    /// <summary>Writes the start script and the helper into the run folder (atomically, so a power cut leaves nothing half done).</summary>
    public static string Write(string runDir)
    {
        Directory.CreateDirectory(runDir);
        Put(Path.Combine(runDir, HelperName), QuitHelper);
        var script = Path.Combine(runDir, ScriptName);
        Put(script, StartScript);
        return script;
    }

    private static void Put(string path, string text)
    {
        var temp = path + ".part";
        File.WriteAllText(temp, text.Replace("\r\n", "\n"));
        File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        File.Move(temp, path, overwrite: true);
    }
}
