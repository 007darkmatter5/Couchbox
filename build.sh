#!/usr/bin/env bash
# Build one or all Couchbox images.
#   ./build.sh        # PC, Pi 4 and Pi 5
#   ./build.sh pc
#   ./build.sh pi     # Pi 4 and Pi 5 from one arm64 rootfs
#   ./build.sh pi4
#   ./build.sh pi5
set -euo pipefail
cd "$(dirname "$0")"
target=${1:-all}

export PATH="${HOME}/.dotnet:${PATH}"
export DOTNET_ROOT="${DOTNET_ROOT:-${HOME}/.dotnet}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

log() { printf '== %s\n' "$*"; }

if ! command -v dotnet >/dev/null; then
  echo "dotnet SDK 10 is required (see scripts/ci-host-setup.sh)" >&2
  exit 1
fi
if ! command -v mkosi >/dev/null; then
  echo "mkosi is required (see scripts/ci-host-setup.sh)" >&2
  exit 1
fi

publish() {
  local rid=$1
  if [[ -x out/publish/${rid}/Couchbox.Launcher && ${REBUILD:-} != 1 ]]; then
    log "reusing out/publish/${rid}"
    return
  fi
  dotnet publish src/Couchbox.Launcher/Couchbox.Launcher.csproj \
    -c Release -r "$rid" --self-contained true \
    -p:DebugType=none -p:DebugSymbols=false \
    -o "out/publish/${rid}"
}

rootfs_ready() {
  local dest=$1
  sudo find "$dest" -maxdepth 3 -path '*/etc/os-release' -print -quit | grep -q .
}

rootfs() {
  local arch=$1 dest=$2
  mkdir -p "$dest"
  if [[ ${REBUILD:-} != 1 ]] && rootfs_ready "$dest"; then
    log "reusing ${dest}"
    return
  fi
  sudo mkosi -C image --architecture "$arch" \
    --output-directory "$(pwd)/${dest}" --force build
}

assemble() {
  local kind=$1 rid=$2 root=$3
  shift 3
  sudo python3 scripts/assemble.py "$kind" \
    --rootfs "$root" \
    --publish "out/publish/${rid}" \
    --output "out/couchbox-${kind}.img" \
    "$@"
  sudo chown "$(id -u):$(id -g)" "out/couchbox-${kind}.img"
}

compress() {
  xz -T0 -6 -f -k "$1"
}

sums() {
  local files=() name
  for name in couchbox-pc.img.xz couchbox-pi4.img.xz couchbox-pi5.img.xz; do
    [[ -f out/${name} ]] && files+=("$name")
  done
  if [[ ${#files[@]} -gt 0 ]]; then
    (cd out && sha256sum "${files[@]}" > SHA256SUMS)
  fi
}

case "$target" in
  pc)
    publish linux-x64
    rootfs x86-64 out/mkosi-x86-64
    assemble pc linux-x64 out/mkosi-x86-64
    compress out/couchbox-pc.img
    ;;
  pi4)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    assemble pi4 linux-arm64 out/mkosi-arm64 --save-ext4 out/root-arm64.img
    sudo chown "$(id -u):$(id -g)" out/root-arm64.img
    compress out/couchbox-pi4.img
    ;;
  pi5)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    if [[ ! -f out/root-arm64.img ]]; then
      assemble pi4 linux-arm64 out/mkosi-arm64 --save-ext4 out/root-arm64.img
      sudo chown "$(id -u):$(id -g)" out/root-arm64.img
      compress out/couchbox-pi4.img
    fi
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 out/root-arm64.img
    compress out/couchbox-pi5.img
    ;;
  pi)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    assemble pi4 linux-arm64 out/mkosi-arm64 --save-ext4 out/root-arm64.img
    sudo chown "$(id -u):$(id -g)" out/root-arm64.img
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 out/root-arm64.img
    compress out/couchbox-pi4.img
    compress out/couchbox-pi5.img
    ;;
  all)
    publish linux-x64
    publish linux-arm64
    rootfs x86-64 out/mkosi-x86-64
    rootfs arm64 out/mkosi-arm64
    assemble pc linux-x64 out/mkosi-x86-64
    assemble pi4 linux-arm64 out/mkosi-arm64 --save-ext4 out/root-arm64.img
    sudo chown "$(id -u):$(id -g)" out/root-arm64.img
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 out/root-arm64.img
    compress out/couchbox-pc.img
    compress out/couchbox-pi4.img
    compress out/couchbox-pi5.img
    ;;
  *)
    echo "usage: ./build.sh [all|pc|pi|pi4|pi5]" >&2
    exit 2
    ;;
esac

sums
log "done"
ls -lh out/*.img out/*.img.xz out/SHA256SUMS 2>/dev/null || true
