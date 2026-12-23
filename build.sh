#!/usr/bin/env bash
# Build one or all Couchbox images.
#   ./build.sh        # PC, Pi 4 and Pi 5
#   ./build.sh pc
#   ./build.sh pi     # Pi 4 and Pi 5 from one arm64 rootfs
#   ./build.sh pi4
#   ./build.sh pi5
#   ./build.sh apps   # only the app pieces (Retro Games, Plex Player), as .tar.gz files for the Store (the image carries none)
#
# The version comes from ImageVersion in image/mkosi.conf. For each target
# this writes, in out/:
#   couchbox-<ver>-<target>.img.xz              the disk image to flash
#   couchbox-<ver>-<target>-update.ext4.xz      the root filesystem the updater installs
#   SHA256SUMS                                  both, for every target built
# The two Pi targets share one root, so their update payloads are identical files.
set -euo pipefail
cd "$(dirname "$0")"
target=${1:-all}

export PATH="${HOME}/.dotnet:${PATH}"
export DOTNET_ROOT="${DOTNET_ROOT:-${HOME}/.dotnet}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

log() { printf '== %s\n' "$*"; }

version=$(sed -n 's/^ImageVersion=//p' image/mkosi.conf | head -n1 | tr -d '[:space:]')
if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "ImageVersion in image/mkosi.conf must be MAJOR.MINOR.PATCH, got '${version}'" >&2
  exit 1
fi

if ! command -v dotnet >/dev/null; then
  echo "dotnet SDK 10 is required (see scripts/ci-host-setup.sh)" >&2
  exit 1
fi
if [[ $target != apps ]] && ! command -v mkosi >/dev/null; then
  echo "mkosi is required (see scripts/ci-host-setup.sh)" >&2
  exit 1
fi

publish() {
  local rid=$1
  if [[ -x out/publish/${rid}/Couchbox.Launcher && ${REBUILD:-} != 1 ]]; then
    log "reusing out/publish/${rid}"
    drop_app_copies "$rid"
    return
  fi
  dotnet publish src/Couchbox.Launcher/Couchbox.Launcher.csproj \
    -c Release -r "$rid" --self-contained true \
    -p:DebugType=none -p:DebugSymbols=false \
    -o "out/publish/${rid}"
  drop_app_copies "$rid"
}

# The image carries no copy of the app pieces (Retro Games, Plex Player): a box gets them from the Store when the app is installed.
# They are still built, as downloadable files, by "./build.sh apps". A leftover apps/ folder from an older publish is removed so none slips in.
drop_app_copies() {
  local rid=$1
  rm -rf "out/publish/${rid}/apps"
}

rootfs_ready() {
  local dest=$1
  sudo find "$dest" -maxdepth 3 -path '*/etc/os-release' -print -quit | grep -q .
}

# The Intel VA-API driver for Plex (PC images only, see image/vaapi/). Built inside the Plex runtime's own SDK with pinned
# sources; rebuilt only when its inputs change (or REBUILD=1). The Pi images never get it.
vaapi_tree=out/vaapi-tree
vaapi() {
  local stamp
  stamp=$(cat image/vaapi/pins.env image/vaapi/build.sh image/vaapi/vaprobe.c | sha256sum | cut -d' ' -f1)
  if [[ ${REBUILD:-} != 1 && -f $vaapi_tree/usr/lib/couchbox/vaapi/MANIFEST && -f out/vaapi-tree.stamp && $(<out/vaapi-tree.stamp) == "$stamp" ]]; then
    log "reusing ${vaapi_tree}"
    return
  fi
  mkdir -p out
  image/vaapi/build.sh "$vaapi_tree"
  echo "$stamp" > out/vaapi-tree.stamp
}

# rootfs <mkosi arch> <dir> [extra mkosi args]
rootfs() {
  local arch=$1 dest=$2
  shift 2
  mkdir -p "$dest"
  if [[ ${REBUILD:-} != 1 ]] && rootfs_ready "$dest"; then
    log "reusing ${dest}"
    return
  fi
  sudo mkosi -C image --architecture "$arch" \
    --output-directory "$(pwd)/${dest}" "$@" --force build
}

img() { echo "out/couchbox-${version}-$1.img"; }

# assemble <kind> <rid> <rootfs dir> [extra assemble.py args]
assemble() {
  local kind=$1 rid=$2 root=$3
  shift 3
  sudo python3 scripts/assemble.py "$kind" \
    --rootfs "$root" \
    --publish "out/publish/${rid}" \
    --output "$(img "$kind")" \
    --version "$version" \
    "$@"
  sudo chown "$(id -u):$(id -g)" "$(img "$kind")"
}

compress() {
  xz -T0 -6 -f -k "$1"
}

# The updater's payload: the root filesystem image, xz-compressed.
payload() {
  local kind=$1 raw=$2
  xz -T0 -6 -f -k -c "$raw" > "out/couchbox-${version}-${kind}-update.ext4.xz"
}

# The arm64 root is built once, by the Pi 4 assemble, and reused by Pi 5.
# A leftover from another version must never be reused.
arm_root=out/root-arm64.img
arm_root_version=out/root-arm64.version
assemble_pi4() {
  assemble pi4 linux-arm64 out/mkosi-arm64 --save-ext4 "$arm_root"
  sudo chown "$(id -u):$(id -g)" "$arm_root"
  echo "$version" > "$arm_root_version"
}
arm_root_current() {
  [[ ${REBUILD:-} != 1 && -f $arm_root && -f $arm_root_version && $(<"$arm_root_version") == "$version" ]]
}

pi_payloads() {
  payload pi4 "$arm_root"
  cp -f "out/couchbox-${version}-pi4-update.ext4.xz" "out/couchbox-${version}-pi5-update.ext4.xz"
}

sums() {
  local files=() name kind
  for kind in pc pi4 pi5; do
    for name in "couchbox-${version}-${kind}.img.xz" "couchbox-${version}-${kind}-update.ext4.xz"; do
      [[ -f out/${name} ]] && files+=("$name")
    done
  done
  if [[ ${#files[@]} -gt 0 ]]; then
    (cd out && sha256sum "${files[@]}" > SHA256SUMS)
  fi
}

case "$target" in
  apps)
    # The app pieces on their own (no image): out/apps/couchbox-app-ID-VERSION.tar.gz for each app, and out/apps/apps.json with their
    # sizes and sha256, which `scripts/store-feed.py attach` puts into the Store list. Same bytes every time for the same sources.
    rm -rf out/apps
    python3 scripts/build-apps.py package --out out/apps
    (cd out/apps && sha256sum couchbox-app-*.tar.gz > SHA256SUMS-apps)
    log "app pieces in out/apps"
    exit 0
    ;;
  pc)
    publish linux-x64
    vaapi
    rootfs x86-64 out/mkosi-x86-64 --extra-tree="$(pwd)/${vaapi_tree}" --extra-tree="$(pwd)/image/pc-extra"
    assemble pc linux-x64 out/mkosi-x86-64 --save-ext4 out/root-x86-64.img
    sudo chown "$(id -u):$(id -g)" out/root-x86-64.img
    compress "$(img pc)"
    payload pc out/root-x86-64.img
    ;;
  pi4)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    assemble_pi4
    compress "$(img pi4)"
    pi_payloads
    ;;
  pi5)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    if ! arm_root_current; then
      assemble_pi4
      compress "$(img pi4)"
    fi
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 "$arm_root"
    compress "$(img pi5)"
    pi_payloads
    ;;
  pi)
    publish linux-arm64
    rootfs arm64 out/mkosi-arm64
    assemble_pi4
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 "$arm_root"
    compress "$(img pi4)"
    compress "$(img pi5)"
    pi_payloads
    ;;
  all)
    publish linux-x64
    publish linux-arm64
    vaapi
    rootfs x86-64 out/mkosi-x86-64 --extra-tree="$(pwd)/${vaapi_tree}" --extra-tree="$(pwd)/image/pc-extra"
    rootfs arm64 out/mkosi-arm64
    assemble pc linux-x64 out/mkosi-x86-64 --save-ext4 out/root-x86-64.img
    sudo chown "$(id -u):$(id -g)" out/root-x86-64.img
    assemble_pi4
    assemble pi5 linux-arm64 out/mkosi-arm64 --ext4 "$arm_root"
    compress "$(img pc)"
    compress "$(img pi4)"
    compress "$(img pi5)"
    payload pc out/root-x86-64.img
    pi_payloads
    ;;
  *)
    echo "usage: ./build.sh [all|pc|pi|pi4|pi5|apps]" >&2
    exit 2
    ;;
esac

sums
log "done"
ls -lh "out/couchbox-${version}"-* out/SHA256SUMS 2>/dev/null || true
