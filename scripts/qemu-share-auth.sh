#!/bin/bash
# Boot the image and mount a share that refuses Guest.
# The household path is typed with the keyboard: //10.0.2.2/roms, then a
# username and a password that contains ! and $. Anonymous listing must fail
# before the guest is started. Success is the launcher log line, which is
# printed only after CIFS is mounted and the shelf scan finishes.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# shellcheck disable=SC1091
source "$ROOT/image/pins.env"
IMG=${1:-$ROOT/out/couchbox-${COUCHBOX_VERSION}.img}
LOG=${2:-$ROOT/out/qemu-share-auth.log}
SHOT=${3:-$ROOT/out/share-auth.ppm}
if [[ ! -f $IMG ]]; then
  echo "No image at ${IMG}. Run ./build.sh first." >&2
  exit 1
fi

export DEBIAN_FRONTEND=noninteractive
if ! command -v smbd >/dev/null 2>&1 || ! command -v smbclient >/dev/null 2>&1; then
  apt-get update -qq
  apt-get install -y samba smbclient
fi

SHARE=/tmp/couchbox-roms
rm -rf "$SHARE"
mkdir -p "$SHARE/nes"
printf 'couchbox\n' > "$SHARE/nes/spin.nes"
if ! id cbuser >/dev/null 2>&1; then
  useradd -M -s /usr/sbin/nologin cbuser
fi
chown -R cbuser:cbuser "$SHARE"
chmod 755 "$SHARE" "$SHARE/nes"
chmod 644 "$SHARE/nes/spin.nes"
printf '%s\n%s\n' 'a!$' 'a!$' | smbpasswd -a -s cbuser

cat > /etc/samba/smb.conf <<'EOF'
[global]
   workgroup = HOUSE
   server role = standalone server
   map to guest = never
   restrict anonymous = 2
   usershare allow guests = no
   server min protocol = SMB2
   log file = /var/log/samba/log.%m
   max log size = 1000

[roms]
   path = /tmp/couchbox-roms
   read only = yes
   guest ok = no
   valid users = cbuser
   browseable = yes
EOF
systemctl restart smbd
sleep 1

auth=$(mktemp)
printf 'username = cbuser\npassword = a!$\n' > "$auth"
chmod 600 "$auth"
if ! smbclient -A "$auth" -g -L //127.0.0.1 | grep -q 'Disk|roms|'; then
  echo "Authenticated listing did not show the roms share." >&2
  smbclient -A "$auth" -g -L //127.0.0.1 >&2 || true
  rm -f "$auth"
  exit 1
fi
if smbclient -N -g -L //127.0.0.1 2>&1 | grep -q 'Disk|roms|'; then
  echo "Anonymous listing was allowed. The test share must require a password." >&2
  rm -f "$auth"
  exit 1
fi
rm -f "$auth"
echo "Samba requires cbuser. Guest cannot list roms."

code=""
for candidate in \
  /usr/share/OVMF/OVMF_CODE_4M.fd \
  /usr/share/OVMF/OVMF_CODE.fd \
  /usr/share/ovmf/OVMF_CODE_4M.fd; do
  if [[ -f $candidate ]]; then
    code=$candidate
    break
  fi
done
if [[ -z $code ]]; then
  echo "OVMF firmware not found." >&2
  exit 1
fi
vars=$(mktemp)
cp "${code/CODE/VARS}" "$vars" 2>/dev/null || cp "${code%/*}/OVMF_VARS_4M.fd" "$vars"
rm -f "$LOG"
accel=tcg
if [[ -e /dev/kvm ]]; then
  accel=kvm
fi

read -r vnc_display mon_port < <(python3 - <<'PY'
import socket
def free(start, count):
    for port in range(start, start + count):
        sock = socket.socket()
        try:
            sock.bind(("127.0.0.1", port))
        except OSError:
            continue
        else:
            return port
        finally:
            sock.close()
    raise SystemExit("no free port")
print(free(5920, 20) - 5900, free(4490, 20))
PY
)

# The smoke boot has to be gone. Two guests on a small runner stall the second one.
if pgrep -x qemu-system-x86_64 >/dev/null 2>&1; then
  echo "Stopping the previous QEMU before this boot"
  pkill -x qemu-system-x86_64 || true
  sleep 2
  pkill -9 -x qemu-system-x86_64 || true
fi

echo "QEMU accel=${accel}"
qemu-system-x86_64 \
  -machine q35,accel=${accel} \
  -cpu max \
  -m 4096 -smp 2 \
  -serial file:"$LOG" \
  -display vnc=127.0.0.1:${vnc_display} \
  -vga none \
  -device virtio-vga \
  -drive if=pflash,format=raw,readonly=on,file="$code" \
  -drive if=pflash,format=raw,file="$vars" \
  -drive if=none,id=hd,file="$IMG",format=raw \
  -device virtio-blk-pci,drive=hd,bootindex=1 \
  -netdev user,id=n0 \
  -device virtio-net-pci,netdev=n0 \
  -monitor telnet:127.0.0.1:${mon_port},server,nowait \
  -name couchbox-auth \
  >/tmp/couchbox-auth-qemu.stdout 2>&1 &
qemu_pid=$!
trap 'kill $qemu_pid 2>/dev/null || true; sleep 1; kill -9 $qemu_pid 2>/dev/null || true; rm -f "$vars"' EXIT

echo "QEMU pid ${qemu_pid}; waiting for the launcher"
deadline=$((SECONDS + 720))
next_note=30
ready=0
while [[ $SECONDS -lt $deadline ]]; do
  if ! kill -0 "$qemu_pid" 2>/dev/null; then
    echo "QEMU exited early" >&2
    cat /tmp/couchbox-auth-qemu.stdout >&2 || true
    exit 1
  fi
  if [[ -f $LOG ]] && grep -q 'couchbox-launcher: blazor home focus=plex' "$LOG"; then
    ready=1
    break
  fi
  if [[ $SECONDS -ge $next_note ]]; then
    echo "still waiting for the launcher (${SECONDS}s)"
    next_note=$((SECONDS + 30))
  fi
  sleep 2
done
if [[ $ready -ne 1 ]]; then
  echo "Timed out waiting for the launcher." >&2
  echo "QEMU stdout:" >&2
  cat /tmp/couchbox-auth-qemu.stdout >&2 || true
  echo "Serial tail:" >&2
  tail -n 40 "$LOG" >&2 || true
  exit 1
fi
sleep 6

# Open Games. Discovery can take a few seconds; the echo of Enter lands while
# the screen still says Searching, which has nothing to select.
MON_PORT=$mon_port python3 - <<'PY'
import os, socket, time
port = int(os.environ["MON_PORT"])
s = socket.create_connection(("127.0.0.1", port), timeout=10)
s.settimeout(8)
buf = b""
while b"(qemu)" not in buf:
    buf += s.recv(4096)

def send(command, pause):
    s.sendall((command + "\n").encode())
    got = b""
    end = time.time() + 8
    while time.time() < end and b"(qemu)" not in got:
        try:
            chunk = s.recv(8192)
        except socket.timeout:
            break
        if not chunk:
            break
        got += chunk
    time.sleep(pause)

send("sendkey right", 0.4)
send("sendkey ret", 0.4)
s.close()
PY

deadline=$((SECONDS + 90))
servers=""
while [[ $SECONDS -lt $deadline ]]; do
  if [[ -f $LOG ]]; then
    servers=$(grep -o 'couchbox-launcher: setup servers [0-9]*' "$LOG" | tail -n 1 || true)
    if [[ -n $servers ]]; then
      break
    fi
  fi
  sleep 1
done
if [[ -z $servers ]]; then
  echo "Games setup never listed servers." >&2
  tail -n 80 "$LOG" >&2 || true
  exit 1
fi
count=${servers##* }
echo "Setup is up. Servers found: ${count}"
sleep 1

# From the first row, Down once per server, once for Refresh, then the path.
downs=$((count + 1))
MON_PORT=$mon_port DOWNS=$downs python3 - <<'PY'
import os, socket, time
port = int(os.environ["MON_PORT"])
downs = int(os.environ["DOWNS"])
s = socket.create_connection(("127.0.0.1", port), timeout=10)
s.settimeout(8)
buf = b""
while b"(qemu)" not in buf:
    buf += s.recv(4096)

def send(command, pause):
    s.sendall((command + "\n").encode())
    got = b""
    end = time.time() + 8
    while time.time() < end and b"(qemu)" not in got:
        try:
            chunk = s.recv(8192)
        except socket.timeout:
            break
        if not chunk:
            break
        got += chunk
    time.sleep(pause)

for _ in range(downs):
    send("sendkey down", 0.35)
# //10.0.2.2/roms
for key in ["slash", "slash", "1", "0", "dot", "0", "dot", "2", "dot", "2", "slash", "r", "o", "m", "s"]:
    send("sendkey " + key, 0.18)
send("sendkey ret", 0.6)
for key in ["c", "b", "u", "s", "e", "r"]:
    send("sendkey " + key, 0.18)
send("sendkey ret", 0.6)
# Password a!$ . shift-1 is ! and shift-4 is $ on the US layout the image uses.
for key in ["a", "shift-1", "shift-4"]:
    send("sendkey " + key, 0.25)
send("sendkey ret", 0.5)
send("sendkey ret", 0.4)
s.close()
PY

deadline=$((SECONDS + 60))
ok=0
while [[ $SECONDS -lt $deadline ]]; do
  if [[ -f $LOG ]] && grep -q 'couchbox-launcher: share login failed' "$LOG"; then
    echo "The share rejected the typed account." >&2
    tail -n 40 "$LOG" >&2 || true
    exit 1
  fi
  if [[ -f $LOG ]] && grep -q 'couchbox-launcher: share login ok' "$LOG"; then
    ok=1
    break
  fi
  sleep 1
done
if [[ $ok -ne 1 ]]; then
  echo "Timed out waiting for the authenticated mount." >&2
  tail -n 80 "$LOG" >&2 || true
  exit 1
fi

sleep 2
MON_PORT=$mon_port SHOT=$SHOT python3 - <<'PY'
import os, socket, time
s = socket.create_connection(("127.0.0.1", int(os.environ["MON_PORT"])), timeout=10)
s.settimeout(8)
buf = b""
while b"(qemu)" not in buf:
    buf += s.recv(4096)
shot = os.environ["SHOT"]
s.sendall(("screendump " + shot + "\n").encode())
end = time.time() + 8
got = b""
while time.time() < end and b"(qemu)" not in got:
    try:
        chunk = s.recv(8192)
    except socket.timeout:
        break
    if not chunk:
        break
    got += chunk
s.close()
PY
if [[ ! -s $SHOT ]]; then
  echo "screendump did not write a file" >&2
  exit 1
fi
echo "Authenticated share mounted. Serial: $LOG"
