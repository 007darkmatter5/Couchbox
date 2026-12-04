#!/usr/bin/env bash
# Boot the PC image under QEMU until the launcher listens, then take a screenshot.
# This does not prove the Pi images. Those are checked by scripts/check_boot.py.
set -euo pipefail
cd "$(dirname "$0")/.."
# CI passes the path. Without one, use the newest versioned PC image.
img=${1:-}
if [[ -z $img ]]; then
  img=$(ls -t out/couchbox-*-pc.img 2>/dev/null | head -n1 || true)
fi
if [[ -z $img || ! -f $img ]]; then
  echo "no PC image given and none found in out/ (expected out/couchbox-<version>-pc.img)" >&2
  exit 1
fi
mkdir -p out
serial=$(pwd)/out/qemu-serial.log
shot=$(pwd)/out/qemu-launcher.ppm
png=$(pwd)/out/qemu-launcher.png
rm -f "$serial" "$shot" "$png"
: >"$serial"

code=/usr/share/OVMF/OVMF_CODE_4M.fd
vars_src=/usr/share/OVMF/OVMF_VARS_4M.fd
if [[ ! -f $code ]]; then
  echo "OVMF firmware not found at ${code}" >&2
  exit 1
fi
vars=$(mktemp)
cp "$vars_src" "$vars"
mon=$(mktemp -u /tmp/couchbox-qemu.XXXXXX)
pidfile=$(mktemp)

qemu-system-x86_64 \
  -machine q35,accel=kvm:tcg \
  -cpu max \
  -m 3072 \
  -smp 2 \
  -no-reboot \
  -drive if=pflash,format=raw,readonly=on,file="$code" \
  -drive if=pflash,format=raw,file="$vars" \
  -drive file="$img",format=raw,if=virtio \
  -netdev user,id=net0 \
  -device virtio-net-pci,netdev=net0 \
  -device virtio-vga,xres=1280,yres=720 \
  -display vnc=127.0.0.1:2 \
  -serial file:"$serial" \
  -monitor unix:"$mon",server,nowait \
  -daemonize \
  -pidfile "$pidfile"

cleanup() {
  if [[ -f $pidfile ]]; then
    kill "$(cat "$pidfile")" 2>/dev/null || true
    wait "$(cat "$pidfile")" 2>/dev/null || true
  fi
  rm -f "$vars" "$pidfile"
}
trap cleanup EXIT

echo "waiting for couchbox-launcher"
ready=0
for _ in $(seq 1 180); do
  if grep -q "couchbox-launcher: listening" "$serial"; then
    ready=1
    break
  fi
  sleep 2
done
if [[ $ready != 1 ]]; then
  echo "the launcher did not listen on serial" >&2
  tail -n 100 "$serial" >&2 || true
  exit 1
fi

# The health check is what lets an update be kept. It must pass on a good image.
echo "waiting for couchbox-health"
healthy=0
for _ in $(seq 1 60); do
  if grep -q "couchbox-health: healthy" "$serial"; then
    healthy=1
    break
  fi
  sleep 2
done
if [[ $healthy != 1 ]]; then
  echo "couchbox-health never reported healthy" >&2
  tail -n 100 "$serial" >&2 || true
  exit 1
fi

echo "waiting for chromium before the screenshot"
for _ in $(seq 1 60); do
  if grep -q "couchbox-session: starting chromium" "$serial"; then
    sleep 35
    break
  fi
  sleep 2
done

python3 - "$mon" "$shot" <<'PY'
import socket
import sys
import time

mon, shot = sys.argv[1], sys.argv[2]
sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
sock.settimeout(8)
sock.connect(mon)
try:
    sock.recv(4096)
except TimeoutError:
    pass
sock.sendall(f"screendump {shot}\n".encode())
time.sleep(2)
try:
    print(sock.recv(4096).decode(errors="replace"))
except TimeoutError:
    pass
sock.close()
PY

if [[ -f $shot ]]; then
  python3 - "$shot" "$png" <<'PY'
import struct
import sys
import zlib
from pathlib import Path

src, dest = sys.argv[1:]
data = Path(src).read_bytes()
if not data.startswith(b"P6"):
    raise SystemExit(f"{src} is not a P6 pixmap")
header, _, rest = data.partition(b"\n")
# Skip comments.
while rest.startswith(b"#"):
    _, _, rest = rest.partition(b"\n")
dims, _, pixels = rest.partition(b"\n")
width, height = (int(part) for part in dims.split())
_, _, pixels = pixels.partition(b"\n")
expected = width * height * 3
pixels = pixels[:expected]
if len(pixels) < expected:
    raise SystemExit(f"short pixmap: {len(pixels)} < {expected}")

def chunk(tag, payload):
    body = tag + payload
    return struct.pack(">I", len(payload)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

raw = b"".join(b"\x00" + pixels[y * width * 3:(y + 1) * width * 3] for y in range(height))
png = b"\x89PNG\r\n\x1a\n"
png += chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
png += chunk(b"IDAT", zlib.compress(raw, 9))
png += chunk(b"IEND", b"")
Path(dest).write_bytes(png)
print(f"wrote {dest}")
PY
else
  echo "screenshot was not written; the launcher did start" >&2
fi

echo "qemu smoke ok"
tail -n 30 "$serial"
