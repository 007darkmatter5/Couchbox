#!/bin/bash
# Boot the image in QEMU and save a screenshot once the launcher service is up.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# shellcheck disable=SC1091
source "$ROOT/image/pins.env"
IMG=${1:-$ROOT/out/couchbox-${COUCHBOX_VERSION}.img}
SHOT=${2:-$ROOT/out/launcher.ppm}
LOG=${3:-$ROOT/out/qemu-serial.log}
if [[ ! -f $IMG ]]; then
  echo "No image at ${IMG}. Run ./build.sh first." >&2
  exit 1
fi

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
print(free(5909, 20) - 5900, free(4477, 20))
PY
)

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
  -name couchbox \
  >/tmp/couchbox-qemu.stdout 2>&1 &
qemu_pid=$!
trap 'kill $qemu_pid 2>/dev/null || true; sleep 1; kill -9 $qemu_pid 2>/dev/null || true; rm -f "$vars"' EXIT

echo "QEMU pid ${qemu_pid}; waiting for couchbox-core"
deadline=$((SECONDS + 360))
ready=0
while [[ $SECONDS -lt $deadline ]]; do
  if ! kill -0 "$qemu_pid" 2>/dev/null; then
    echo "QEMU exited early" >&2
    cat /tmp/couchbox-qemu.stdout >&2 || true
    exit 1
  fi
  if [[ -f $LOG ]] && grep -q 'couchbox-net-check: dns-failed\|couchbox-net-check: resolved=inactive\|couchbox-status: failed' "$LOG"; then
    echo "Boot check failed. Serial log:" >&2
    tail -n 80 "$LOG" >&2 || true
    exit 1
  fi
  # systemd records a successful oneshot even when its stdout line misses the
  # serial console. The failure lines above still fail the boot.
  net_ok=0
  if [[ -f $LOG ]] && { grep -q 'couchbox-net-check: ok' "$LOG" || grep -q 'Finished .*couchbox-net-check\.service' "$LOG"; }; then
    net_ok=1
  fi
  if [[ $net_ok -eq 1 && -f $LOG ]] && grep -q 'couchbox-core: listening\|Now listening on: http://127.0.0.1:8080' "$LOG" && grep -q 'couchbox-status: ok' "$LOG" && grep -q 'couchbox-launcher: blazor home focus=plex' "$LOG"; then
    ready=1
    break
  fi
  sleep 2
done
if [[ $ready -ne 1 ]]; then
  echo "Timed out waiting for the Blazor launcher and DNS." >&2
  if [[ -f $LOG ]]; then
    echo "net-check lines:" >&2
    grep 'couchbox-net-check:' "$LOG" >&2 || echo "(none yet)" >&2
    echo "Serial log:" >&2
    tail -n 80 "$LOG" >&2 || true
  fi
  exit 1
fi
echo "Blazor launcher is up; waiting for Chromium to draw the focused tile"
sleep 8
MON_PORT=$mon_port python3 - <<'PY'
import os, socket, time
s = socket.create_connection(("127.0.0.1", int(os.environ["MON_PORT"])), timeout=10)
s.settimeout(8)
buf = b""
while b"(qemu)" not in buf:
    buf += s.recv(4096)
s.sendall(b"screendump /tmp/couchbox-screen.ppm\n")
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
s.close()
PY
if [[ ! -s /tmp/couchbox-screen.ppm ]]; then
  echo "screendump did not write a file" >&2
  exit 1
fi
cp /tmp/couchbox-screen.ppm "$SHOT"
python3 - "$SHOT" "${SHOT%.ppm}.png" <<'PY'
import struct, sys, zlib
src, dest = sys.argv[1], sys.argv[2]
data = open(src, "rb").read()
if not data.startswith(b"P6"):
    raise SystemExit("screendump was not a P6 ppm")
header, _, rgb = data.partition(b"\n")
tokens = []
rest = data[len(header) + 1:]
while len(tokens) < 3:
    line, sep, rest = rest.partition(b"\n")
    if line.startswith(b"#"):
        continue
    tokens.extend(line.split())
width, height, _maxv = (int(token) for token in tokens[:3])
# partition() left the pixel bytes in rest only when the last header line
# was consumed. Re-read with a small parser instead.
def pixels(blob):
    pos = 0
    values = []
    while len(values) < 3:
        nl = blob.find(b"\n", pos)
        line = blob[pos:nl]
        pos = nl + 1
        if line.startswith(b"#") or line == b"P6":
            continue
        values.extend(line.split())
    return blob[pos:], int(values[0]), int(values[1])
rgb, width, height = pixels(data)
expected = width * height * 3
if len(rgb) < expected:
    raise SystemExit(f"ppm is short: {len(rgb)} < {expected}")
rgb = rgb[:expected]
gold = 0
for i in range(0, len(rgb), 3):
    red, green, blue = rgb[i], rgb[i + 1], rgb[i + 2]
    # TV theme focus gold, #f0b429, plus the home button painted from it.
    if red >= 210 and 140 <= green <= 220 and blue <= 90:
        gold += 1
if gold < 400:
    raise SystemExit(f"focused tile was not on screen ({gold} gold pixels)")
print(f"focus pixels {gold}")
def chunk(tag, payload):
    return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)
raw = b"".join(b"\x00" + rgb[y * width * 3:(y + 1) * width * 3] for y in range(height))
png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b"")
open(dest, "wb").write(png)
print(f"png {width}x{height} {dest}")
PY
echo "Screenshot: $SHOT"
echo "Serial: $LOG"
