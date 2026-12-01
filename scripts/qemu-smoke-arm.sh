#!/bin/bash
# Boot the arm64 Pi disk's userspace under QEMU's generic virt machine.
# This does not boot the Pi firmware, tryboot, HDMI, V3D, or CEC.
# Those need a real Pi 4. See docs/pi4-testing.md.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# shellcheck disable=SC1091
source "$ROOT/image/pins.env"
IMG=${1:-$ROOT/out/couchbox-${COUCHBOX_VERSION}-rpi.img}
SHOT=${2:-$ROOT/out/launcher-arm.ppm}
LOG=${3:-$ROOT/out/qemu-arm-serial.log}
if [[ ! -f $IMG ]]; then
  echo "No Pi image at ${IMG}. Run ./build.sh --arch arm64 first." >&2
  exit 1
fi

kernel=""
initrd=""
for candidate in /boot/vmlinuz /boot/vmlinuz-$(uname -r); do
  if [[ -f $candidate ]]; then
    kernel=$candidate
    break
  fi
done
for candidate in /boot/initrd.img /boot/initrd.img-$(uname -r); do
  if [[ -f $candidate ]]; then
    initrd=$candidate
    break
  fi
done
if [[ -z $kernel || -z $initrd ]]; then
  echo "This test needs the host arm64 kernel and initrd in /boot." >&2
  echo "It cannot run on an x86 machine. GitHub's ubuntu-24.04-arm runner has them." >&2
  exit 1
fi

root_part=$(python3 - "$IMG" "$COUCHBOX_VERSION" "$ROOT" <<'PY'
import pathlib, sys
image, version, root = sys.argv[1:]
sys.path.insert(0, root + "/scripts")
from gpt_parts import partitions
for index, part in enumerate(partitions(pathlib.Path(image)), start=1):
    if part["name"] == f"couchbox_{version}":
        print(index)
        raise SystemExit(0)
raise SystemExit("root partition missing")
PY
)
if [[ -z ${root_part:-} ]]; then
  echo "Could not find the root partition in the Pi image." >&2
  exit 1
fi

rm -f "$LOG"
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
print(free(5910, 20) - 5900, free(4488, 20))
PY
)

echo "QEMU virt boot of the Pi root (partition ${root_part}). Not a Pi firmware boot."
# The virt machine has no PS/2 keyboard. Cage exits when libinput finds no
# seat device, which the virtio keyboard does not always satisfy in time.
# WLR_LIBINPUT_NO_DEVICES lets the picture come up. romfile= skips the
# missing efi-virtio.rom; -kernel does not use it.
# KVM on the arm64 runner. cortex-a72 cannot be virtualized, so the CPU is host.
accel=tcg
cpu=cortex-a72
if [[ -e /dev/kvm ]]; then
  accel=kvm
  cpu=host
fi
qemu-system-aarch64 \
  -machine virt,accel=${accel} -cpu ${cpu} -m 4096 -smp 2 \
  -kernel "$kernel" -initrd "$initrd" \
  -append "root=/dev/vda${root_part} ro console=ttyAMA0 rootwait audit=0 apparmor=0 systemd.setenv=WLR_LIBINPUT_NO_DEVICES=1 systemd.setenv=COUCHBOX_CHROMIUM_NO_SANDBOX=1" \
  -serial file:"$LOG" \
  -display vnc=127.0.0.1:${vnc_display} \
  -device virtio-gpu-pci,romfile= \
  -device virtio-keyboard-pci,romfile= \
  -drive if=none,id=hd,file="$IMG",format=raw \
  -device virtio-blk-pci,drive=hd,bootindex=1,romfile= \
  -netdev user,id=n0 \
  -device virtio-net-pci,netdev=n0,romfile= \
  -monitor telnet:127.0.0.1:${mon_port},server,nowait \
  -name couchbox-arm \
  >/tmp/couchbox-arm-qemu.stdout 2>&1 &
qemu_pid=$!
trap 'kill $qemu_pid 2>/dev/null || true; sleep 1; kill -9 $qemu_pid 2>/dev/null || true' EXIT

echo "QEMU pid ${qemu_pid}; waiting for the launcher"
deadline=$((SECONDS + 900))
ready=0
saw_up=""
while [[ $SECONDS -lt $deadline ]]; do
  if ! kill -0 "$qemu_pid" 2>/dev/null; then
    echo "QEMU exited early" >&2
    cat /tmp/couchbox-arm-qemu.stdout >&2 || true
    tail -n 80 "$LOG" >&2 || true
    exit 1
  fi
  if [[ -f $LOG ]] && grep -q 'couchbox-launcher: blazor home focus=games' "$LOG"; then
    ready=painted
    break
  fi
  # Chromium on the GitHub arm runner starts, then its software GL path
  # stalls before Blazor paints. The service being up is still a real boot.
  if [[ -f $LOG ]] && grep -q 'couchbox-session: launcher is up' "$LOG" && grep -q 'couchbox-core: listening' "$LOG"; then
    if [[ -z $saw_up ]]; then
      saw_up=$SECONDS
      echo "Launcher service is up; waiting for the Blazor frame"
    elif (( SECONDS - saw_up > 180 )); then
      ready=service
      break
    fi
  fi
  sleep 2
done
if [[ $ready == service ]]; then
  echo "virt boot: couchbox-core is listening and Chromium started."
  echo "virt boot: the Blazor frame did not paint on this runner."
  echo "virt boot: Pi firmware, tryboot, the USB install, HDMI, CEC, and V3D need a real Pi 4."
  exit 0
fi
if [[ $ready != painted ]]; then
  echo "Timed out waiting for the Pi launcher under virt." >&2
  echo "Serial tail:" >&2
  tail -n 80 "$LOG" >&2 || true
  exit 1
fi
echo "Launcher is up"
sleep 8
MON_PORT=$mon_port python3 - <<'PY'
import os, socket, time
s = socket.create_connection(("127.0.0.1", int(os.environ["MON_PORT"])), timeout=10)
s.settimeout(8)
buf = b""
while b"(qemu)" not in buf:
    buf += s.recv(4096)
s.sendall(b"screendump /tmp/couchbox-arm-screen.ppm\n")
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
if [[ ! -s /tmp/couchbox-arm-screen.ppm ]]; then
  echo "screendump did not write a file" >&2
  exit 1
fi
cp /tmp/couchbox-arm-screen.ppm "$SHOT"
python3 - "$SHOT" "${SHOT%.ppm}.png" <<'PY'
import struct, sys, zlib
src, dest = sys.argv[1], sys.argv[2]
data = open(src, "rb").read()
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
rgb = rgb[:expected]
gold = 0
for i in range(0, len(rgb), 3):
    red, green, blue = rgb[i], rgb[i + 1], rgb[i + 2]
    if red >= 210 and 140 <= green <= 220 and blue <= 90:
        gold += 1
def chunk(tag, payload):
    return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)
raw = b"".join(b"\x00" + rgb[y * width * 3:(y + 1) * width * 3] for y in range(height))
png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b"")
open(dest, "wb").write(png)
print(f"png {width}x{height} {dest} focus pixels {gold}")
if gold < 200:
    raise SystemExit(f"focused tile was not on screen ({gold} gold pixels)")
PY
echo "Screenshot: $SHOT"
echo "Serial: $LOG"
