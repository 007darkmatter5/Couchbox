#!/bin/bash
# Boot the M1 image in QEMU and save a screenshot once the launcher service is up.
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
  -name couchbox-m1 \
  >/tmp/couchbox-qemu.stdout 2>&1 &
qemu_pid=$!
trap 'kill $qemu_pid 2>/dev/null || true; rm -f "$vars"' EXIT

echo "QEMU pid ${qemu_pid}; waiting for couchbox-core"
deadline=$((SECONDS + 240))
ready=0
while [[ $SECONDS -lt $deadline ]]; do
  if ! kill -0 "$qemu_pid" 2>/dev/null; then
    echo "QEMU exited early" >&2
    cat /tmp/couchbox-qemu.stdout >&2 || true
    exit 1
  fi
  if [[ -f $LOG ]] && grep -q 'couchbox-core: listening' "$LOG"; then
    ready=1
    break
  fi
  sleep 2
done
if [[ $ready -ne 1 ]]; then
  echo "Timed out waiting for the launcher service. Serial log:" >&2
  tail -n 80 "$LOG" >&2 || true
  exit 1
fi
echo "Service is up; waiting for Chromium to draw"
sleep 25
MON_PORT=$mon_port python3 - <<'PY'
import os, socket, time
s = socket.create_connection(("127.0.0.1", int(os.environ["MON_PORT"])), timeout=10)
s.sendall(b"screendump /tmp/couchbox-screen.ppm\n")
time.sleep(2)
s.close()
PY
if [[ ! -s /tmp/couchbox-screen.ppm ]]; then
  echo "screendump did not write a file" >&2
  exit 1
fi
cp /tmp/couchbox-screen.ppm "$SHOT"
if command -v convert >/dev/null 2>&1; then
  convert "$SHOT" "${SHOT%.ppm}.png"
elif python3 -c 'import PIL' >/dev/null 2>&1; then
  python3 - <<PY
from PIL import Image
Image.open("$SHOT").save("${SHOT%.ppm}.png")
PY
fi
echo "Screenshot: $SHOT"
echo "Serial: $LOG"
