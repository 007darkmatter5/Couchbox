#!/bin/bash
# Build version N and a deliberately unhealthy N+1, boot N, and watch it
# install N+1 and then roll back. Run from a checkout with KVM or TCG,
# OVMF, and enough disk for two sparse images (about 17 GiB each).
#
#   sudo ./scripts/update-e2e.sh
#
# The guest reaches the update files on the host through QEMU user-net.
# The URL is a hostname, updates.couchbox.test, so the test fails if DNS is dead.
# Nothing is published to GitHub.
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT"
if [[ ${EUID} -ne 0 ]]; then
  exec sudo -E "$ROOT/scripts/update-e2e.sh" "$@"
fi

# shellcheck disable=SC1091
source "$ROOT/image/pins.env"
base_version=$COUCHBOX_VERSION
next_version=$(python3 - "$base_version" <<'PY'
import sys
parts = sys.argv[1].split(".")
parts[-1] = str(int(parts[-1]) + 1)
print(".".join(parts))
PY
)

restore_tree() {
  if [[ -f $ROOT/image/mkosi.repart/10-root-a.conf ]]; then
    sed -i -E "s/^Label=.*/Label=couchbox_${base_version}/" "$ROOT/image/mkosi.repart/10-root-a.conf" || true
  fi
  rm -f "$ROOT/image/mkosi.conf.d/50-version.conf" \
    "$ROOT/image/mkosi.extra/usr/lib/couchbox/fail-health"
}
trap restore_tree EXIT

echo "==> Building ${base_version}"
COUCHBOX_FAIL_HEALTH=0 "$ROOT/build.sh" --skip-tests --no-compress
echo "==> Building ${next_version} (health check will fail)"
COUCHBOX_VERSION_OVERRIDE=$next_version COUCHBOX_FAIL_HEALTH=1 \
  "$ROOT/build.sh" --skip-tests --no-compress

base_img=$ROOT/out/couchbox-${base_version}.img
next_dir=$ROOT/out/couchbox-${next_version}.update
if [[ ! -f $base_img || ! -f $next_dir/SHA256SUMS ]]; then
  echo "Build did not produce the update artifacts." >&2
  exit 1
fi

port=$(python3 - <<'PY'
import socket
sock = socket.socket()
sock.bind(("0.0.0.0", 0))
print(sock.getsockname()[1])
sock.close()
PY
)
server_pid=""
dns_pid=""
qemu_pid=""
mnt=""
cleanup_runtime() {
  if [[ -n $qemu_pid ]]; then
    kill "$qemu_pid" 2>/dev/null || true
    wait "$qemu_pid" 2>/dev/null || true
  fi
  if [[ -n $server_pid ]]; then
    kill "$server_pid" 2>/dev/null || true
    wait "$server_pid" 2>/dev/null || true
  fi
  if [[ -n $dns_pid ]]; then
    kill "$dns_pid" 2>/dev/null || true
    wait "$dns_pid" 2>/dev/null || true
  fi
  if [[ -n $mnt && -d $mnt ]]; then
    umount "$mnt" 2>/dev/null || true
    rmdir "$mnt" 2>/dev/null || true
  fi
  restore_tree
}
trap cleanup_runtime EXIT

dns_port=$(python3 - <<'PY'
import socket
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.bind(("0.0.0.0", 0))
print(sock.getsockname()[1])
sock.close()
PY
)
echo "==> Serving ${next_dir} on port ${port}; DNS for updates.couchbox.test on ${dns_port}"
python3 -m http.server --bind 0.0.0.0 "$port" --directory "$next_dir" >/tmp/couchbox-update-http.log 2>&1 &
server_pid=$!
python3 "$ROOT/scripts/e2e-dns.py" "$dns_port" >/tmp/couchbox-update-dns.log 2>&1 &
dns_pid=$!

offset=$(python3 "$ROOT/scripts/gpt_parts.py" "$base_img" --name var --field start)
mnt=$(mktemp -d)
mount -o loop,offset="$offset" "$base_img" "$mnt"
mkdir -p "$mnt/lib/couchbox"
printf 'http://updates.couchbox.test:%s\n' "$port" >"$mnt/lib/couchbox/update-base-url"
: >"$mnt/lib/couchbox/e2e-apply-update"
: >"$mnt/lib/couchbox/e2e-reboot-loop"
sync
umount "$mnt"
rmdir "$mnt"
mnt=""

root_off=$(python3 "$ROOT/scripts/gpt_parts.py" "$base_img" --name "couchbox_${base_version}" --field start)
mnt=$(mktemp -d)
mount -o loop,offset="$root_off" "$base_img" "$mnt"
mkdir -p "$mnt/etc/systemd/resolved.conf.d"
cat >"$mnt/etc/systemd/resolved.conf.d/e2e.conf" <<EOF
[Resolve]
DNS=10.0.2.2:${dns_port}
Domains=~couchbox.test
EOF
sync
umount "$mnt"
rmdir "$mnt"
mnt=""

log=$ROOT/out/update-e2e-serial.log
rm -f "$log"
code=""
for candidate in /usr/share/OVMF/OVMF_CODE_4M.fd /usr/share/OVMF/OVMF_CODE.fd /usr/share/ovmf/OVMF_CODE_4M.fd; do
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
accel=tcg
if [[ -e /dev/kvm ]]; then
  accel=kvm
fi

qemu-system-x86_64 \
  -machine q35,accel=${accel} \
  -cpu max \
  -m 4096 -smp 2 \
  -serial file:"$log" \
  -display none \
  -drive if=pflash,format=raw,readonly=on,file="$code" \
  -drive if=pflash,format=raw,file="$vars" \
  -drive if=none,id=hd,file="$base_img",format=raw \
  -device virtio-blk-pci,drive=hd,bootindex=1 \
  -netdev user,id=n0 \
  -device virtio-net-pci,netdev=n0 \
  -name couchbox-update-e2e \
  >/tmp/couchbox-update-qemu.log 2>&1 &
qemu_pid=$!

echo "==> Waiting for ${base_version} -> ${next_version} -> ${base_version}"
python3 - "$log" "$base_version" "$next_version" "$qemu_pid" <<'PY'
import sys, time, os
path, old, new, qemu = sys.argv[1:]
deadline = time.time() + 1500
old_line = f"couchbox-core: version {old}"
new_line = f"couchbox-core: version {new}"
while time.time() < deadline:
    if not os.path.exists(f"/proc/{qemu}"):
        sys.exit("QEMU exited before the version sequence finished")
    text = open(path, errors="replace").read() if os.path.exists(path) else ""
    first = text.find(old_line)
    upgraded = text.find(new_line, first + 1) if first >= 0 else -1
    rolled = text.find(old_line, upgraded + 1) if upgraded >= 0 else -1
    named = "couchbox-net-check: ok" in text[:upgraded] if upgraded >= 0 else False
    status = "couchbox-status: ok" in text[:upgraded] if upgraded >= 0 else False
    ui_done = "couchbox-update-ui: done" in text[:upgraded] if upgraded >= 0 else False
    if first >= 0 and upgraded >= 0 and rolled >= 0 and named and status and ui_done:
        print(f"update e2e: booted {old}, resolved a name, installed {new}, rolled back to {old}")
        sys.exit(0)
    time.sleep(5)
sys.exit("timed out waiting for update and rollback\n" + text[-4000:])
PY

echo "Update e2e passed. Serial log: $log"
