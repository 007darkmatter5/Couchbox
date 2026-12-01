#!/bin/bash
# Build the Couchbox disk image. Run from anywhere; the script finds the repo.
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
cd "$ROOT"
# shellcheck disable=SC1091
source "$ROOT/image/pins.env"
PINNED_VERSION=$COUCHBOX_VERSION
# The update test builds a second version without editing pins.env.
if [[ -n ${COUCHBOX_VERSION_OVERRIDE:-} ]]; then
  COUCHBOX_VERSION=$COUCHBOX_VERSION_OVERRIDE
fi

usage() {
  cat <<EOF
Usage: ./build.sh [image|qemu|test] [options]

  image    Build out/couchbox-${COUCHBOX_VERSION}.img (the default)
  qemu     Boot that image and write a launcher screenshot
  test     Run the unit tests only

Options for image:
  --arch ARCH            x86_64 (default) or arm64
  --board NAME           rpi4 when --arch arm64 (the default for that arch)
  --ssh-keys-url URL     Bake GitHub (or any) authorized_keys into the admin user
  --ssh-keys-file PATH   Bake a local authorized_keys file
  --profile NAME         Copy profiles/NAME into the image (optional; default is generic)
  --skip-tests           Do not run dotnet test first
  --no-compress          Do not write the .img.zst next to the image

The default image is one generic x86-64 UEFI disk for typical Intel and AMD mini PCs.
--arch arm64 builds the Pi 4 disk (USB SSD daily, SD card installer). It has no Plex tile.
Flash it with Raspberry Pi Imager or dd.
Plex HTPC is not inside either image.
EOF
}

command_name=image
skip_tests=0
compress=1
ssh_url=""
ssh_file=""
profile=""
arch=x86_64
board=""
original=("$@")
while [[ $# -gt 0 ]]; do
  case "$1" in
    image|qemu|test) command_name=$1; shift ;;
    --ssh-keys-url) ssh_url=${2:?}; shift 2 ;;
    --ssh-keys-file) ssh_file=${2:?}; shift 2 ;;
    --profile) profile=${2:?}; shift 2 ;;
    --arch) arch=${2:?}; shift 2 ;;
    --board) board=${2:?}; shift 2 ;;
    --skip-tests) skip_tests=1; shift ;;
    --no-compress) compress=0; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; usage >&2; exit 2 ;;
  esac
done

case "$arch" in
  x86_64) ;;
  arm64)
    if [[ -z $board ]]; then
      board=rpi4
    fi
    if [[ $board != rpi4 ]]; then
      echo "This milestone builds --board rpi4." >&2
      exit 2
    fi
    ;;
  *)
    echo "Unknown architecture: $arch" >&2
    exit 2
    ;;
esac

if [[ ${EUID} -ne 0 && $command_name != test ]]; then
  exec sudo -E -- "$ROOT/build.sh" "${original[@]}"
fi

log() { echo "==> $*"; }

need_cmd() {
  command -v "$1" >/dev/null 2>&1
}

ensure_host_deps() {
  local missing=()
  local pkg
  local pkgs=(debian-archive-keyring apt-utils dpkg-dev p7zip-full \
    ca-certificates curl gnupg zstd xz-utils unzip cpio dosfstools e2fsprogs mtools \
    squashfs-tools bubblewrap git python3 python3-venv python3-pip python3-pefile)
  if [[ $arch == arm64 ]]; then
    pkgs+=(qemu-system-arm qemu-efi-aarch64)
    if [[ $(uname -m) != aarch64 ]]; then
      pkgs+=(qemu-user-static)
    fi
  else
    pkgs+=(systemd-boot systemd-boot-efi systemd-ukify qemu-system-x86 ovmf)
  fi
  for pkg in "${pkgs[@]}"; do
    if ! dpkg -s "$pkg" >/dev/null 2>&1; then
      missing+=("$pkg")
    fi
  done
  # Ubuntu 24.04 ships this binary inside systemd. Newer runners split it out,
  # and mkosi cannot build the disk image without it.
  if ! command -v systemd-repart >/dev/null 2>&1; then
    missing+=(systemd-repart)
  fi
  if [[ ${#missing[@]} -gt 0 ]]; then
    log "Installing host packages: ${missing[*]}"
    apt-get update
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends "${missing[@]}"
  fi
  if ! command -v systemd-repart >/dev/null 2>&1; then
    echo "systemd-repart is not on PATH. mkosi needs it to build the disk image." >&2
    exit 1
  fi
  if [[ $arch == arm64 && $(uname -m) != aarch64 ]]; then
    if [[ ! -d /proc/sys/fs/binfmt_misc ]]; then
      mount -t binfmt_misc binfmt_misc /proc/sys/fs/binfmt_misc 2>/dev/null || true
    fi
    if [[ ! -e /proc/sys/fs/binfmt_misc/qemu-aarch64 && -x /usr/lib/systemd/systemd-binfmt ]]; then
      /usr/lib/systemd/systemd-binfmt || true
    fi
    if [[ ! -e /proc/sys/fs/binfmt_misc/qemu-aarch64 ]]; then
      echo "qemu-aarch64 binfmt is not registered, so arm64 package scripts cannot run." >&2
      exit 1
    fi
  fi
}

ensure_mkosi() {
  if [[ -x /opt/mkosi-venv/bin/mkosi ]] && /opt/mkosi-venv/bin/mkosi --version | grep -q '27.1'; then
    MKOSI=/opt/mkosi-venv/bin/mkosi
    return
  fi
  if [[ -x "$ROOT/.cache/mkosi-venv/bin/mkosi" ]] && "$ROOT/.cache/mkosi-venv/bin/mkosi" --version | grep -q '27.1'; then
    MKOSI=$ROOT/.cache/mkosi-venv/bin/mkosi
    return
  fi
  log "Installing mkosi ${COUCHBOX_MKOSI_REF}"
  python3 -m venv "$ROOT/.cache/mkosi-venv"
  "$ROOT/.cache/mkosi-venv/bin/pip" install "git+https://github.com/systemd/mkosi.git@${COUCHBOX_MKOSI_REF}"
  MKOSI=$ROOT/.cache/mkosi-venv/bin/mkosi
}

ensure_dotnet() {
  if [[ -x "$ROOT/.cache/dotnet/dotnet" ]]; then
    export DOTNET_ROOT=$ROOT/.cache/dotnet
    export PATH="$DOTNET_ROOT:$PATH"
  elif [[ -x /tmp/dotnet/dotnet ]]; then
    export DOTNET_ROOT=/tmp/dotnet
    export PATH="$DOTNET_ROOT:$PATH"
  fi
  if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --version | grep -q '^10\.0\.'; then
    log "Installing .NET SDK ${COUCHBOX_DOTNET_SDK}"
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/couchbox-dotnet-install.sh
    bash /tmp/couchbox-dotnet-install.sh --version "$COUCHBOX_DOTNET_SDK" --install-dir "$ROOT/.cache/dotnet"
    export DOTNET_ROOT=$ROOT/.cache/dotnet
    export PATH="$DOTNET_ROOT:$PATH"
  fi
  export DOTNET_CLI_TELEMETRY_OPTOUT=1
  export DOTNET_NOLOGO=1
}

verify_pins() {
  local mkosi=$ROOT/image/mkosi.conf
  grep -q "Snapshot=${COUCHBOX_DEBIAN_SNAPSHOT}" "$mkosi"
  grep -q "SourceDateEpoch=${COUCHBOX_SOURCE_DATE_EPOCH}" "$mkosi"
  [[ $(tr -d '[:space:]' <"$ROOT/VERSION") == "$PINNED_VERSION" ]]
  grep -q "$COUCHBOX_XONE_COMMIT" "$ROOT/image/mkosi.extra/usr/lib/couchbox/couchbox-xone-setup"
}

stage_payload() {
  local extra=$ROOT/image/mkosi.extra
  install -d -m 0755 "$extra/usr/lib/couchbox" "$extra/etc/couchbox/input" "$extra/usr/share/couchbox" "$extra/etc/modprobe.d"
  rm -f "$extra/etc/modprobe.d"/zz-profile-*.conf
  local profile_name=none
  if [[ -n $profile ]]; then
    local profile_dir=$ROOT/profiles/$profile
    if [[ ! -d $profile_dir ]]; then
      echo "Unknown hardware profile '${profile}'. Look in profiles/." >&2
      exit 1
    fi
    if [[ -d $profile_dir/modprobe.d ]]; then
      local fragment
      for fragment in "$profile_dir/modprobe.d"/*; do
        [[ -f $fragment ]] || continue
        install -m 0644 "$fragment" "$extra/etc/modprobe.d/zz-profile-$(basename "$fragment")"
      done
    fi
    profile_name=$profile
    log "Hardware profile: ${profile_name}"
  fi
  install -m 0644 "$ROOT/image/pins.env" "$extra/usr/lib/couchbox/pins.env"
  install -m 0644 "$ROOT/config/defaults/couchbox.toml" "$extra/etc/couchbox/couchbox.toml"
  rm -rf "$extra/etc/couchbox/input"
  mkdir -p "$extra/etc/couchbox/input"
  cp -a "$ROOT/config/input/." "$extra/etc/couchbox/input/"
  rm -rf "$extra/usr/share/couchbox/examples"
  mkdir -p "$extra/usr/share/couchbox"
  cp -a "$ROOT/config/examples/." "$extra/usr/share/couchbox/examples/"
  rm -rf "$extra/usr/share/couchbox/autoconfig"
  mkdir -p "$extra/usr/share/couchbox/autoconfig"
  cp -a "$ROOT/config/games/autoconfig/." "$extra/usr/share/couchbox/autoconfig/"
  local cores_lock=$ROOT/config/cores.lock
  if [[ $arch == arm64 ]]; then
    cores_lock=$ROOT/config/cores.arm64.lock
  fi
  install -m 0644 "$cores_lock" "$extra/usr/share/couchbox/cores.lock"
  COUCHBOX_CORES_LOCK=$cores_lock bash "$ROOT/scripts/fetch-cores.sh" "$extra/usr/lib/libretro"
  if [[ $arch == arm64 ]]; then
    install -d -m 0755 "$extra/usr/share/couchbox/boards" "$extra/etc/couchbox"
    install -m 0644 "$ROOT/config/games/boards/pi4.toml" "$extra/usr/share/couchbox/boards/pi4.toml"
    printf '%s\n' "$board" >"$extra/etc/couchbox/board"
  else
    rm -f "$extra/etc/couchbox/board"
  fi
  local commit=unknown
  if command -v git >/dev/null 2>&1; then
    commit=$(git -c safe.directory="$ROOT" -C "$ROOT" rev-parse HEAD 2>/dev/null || echo unknown)
  fi
  cat >"$extra/etc/couchbox/image-build-info" <<EOF
version=${COUCHBOX_VERSION}
debian=trixie
debian_snapshot=${COUCHBOX_DEBIAN_SNAPSHOT}
source_date_epoch=${COUCHBOX_SOURCE_DATE_EPOCH}
dotnet_sdk=${COUCHBOX_DOTNET_SDK}
mkosi=${COUCHBOX_MKOSI_REF}
git_commit=${commit}
hardware_profile=${profile_name}
video_policy=runtime
arch=${arch}
board=${board:-x86_64}
EOF
  rm -f "$extra/usr/lib/couchbox/admin.authorized_keys"
  if [[ -n $ssh_url ]]; then
    log "Fetching SSH keys from ${ssh_url}"
    curl -fsSL "$ssh_url" -o "$extra/usr/lib/couchbox/admin.authorized_keys"
  elif [[ -n $ssh_file ]]; then
    install -m 0600 "$ssh_file" "$extra/usr/lib/couchbox/admin.authorized_keys"
  fi
  if [[ -f $extra/usr/lib/couchbox/admin.authorized_keys ]]; then
    if grep -q 'PRIVATE KEY' "$extra/usr/lib/couchbox/admin.authorized_keys"; then
      echo "Refusing to bake a private key." >&2
      exit 1
    fi
    if ! grep -Eq '^(ssh-ed25519|ssh-rsa|ecdsa-sha2-|sk-ssh-)' "$extra/usr/lib/couchbox/admin.authorized_keys"; then
      echo "The key file does not look like authorized_keys." >&2
      exit 1
    fi
    chmod 600 "$extra/usr/lib/couchbox/admin.authorized_keys"
  fi
  if [[ ${COUCHBOX_FAIL_HEALTH:-0} == 1 ]]; then
    : >"$extra/usr/lib/couchbox/fail-health"
  else
    rm -f "$extra/usr/lib/couchbox/fail-health"
  fi
  install -d -m 0755 "$ROOT/image/mkosi.conf.d"
  cat >"$ROOT/image/mkosi.conf.d/50-version.conf" <<EOF
[Output]
ImageVersion=${COUCHBOX_VERSION}

[Content]
UnifiedKernelImageFormat=couchbox_${COUCHBOX_VERSION}
KernelCommandLine=root=PARTLABEL=couchbox_${COUCHBOX_VERSION}
KernelCommandLine=ro
EOF
  if [[ $arch == arm64 ]]; then
    cat >"$ROOT/image/mkosi.conf.d/00-arch.conf" <<'EOF'
[Distribution]
Architecture=arm64
EOF
    sed -i -E "s/^Label=.*/Label=couchbox_${COUCHBOX_VERSION}/" "$ROOT/image/mkosi.repart.rpi/10-root-a.conf"
    sed -i -E "s/^Label=boot_.*/Label=boot_${COUCHBOX_VERSION}/" "$ROOT/image/mkosi.repart.rpi/05-boot-a.conf"
  else
    rm -f "$ROOT/image/mkosi.conf.d/00-arch.conf"
    sed -i -E "s/^Label=.*/Label=couchbox_${COUCHBOX_VERSION}/" "$ROOT/image/mkosi.repart/10-root-a.conf"
  fi
}

publish_dotnet() {
  local stage=$ROOT/.cache/publish
  local rid=linux-x64
  if [[ $arch == arm64 ]]; then
    rid=linux-arm64
  fi
  rm -rf "$stage"
  dotnet publish "$ROOT/src/Couchbox.Core/Couchbox.Core.csproj" -c Release -o "$stage/core" --nologo \
    -r "$rid" -p:Version="$COUCHBOX_VERSION" -p:InformationalVersion="$COUCHBOX_VERSION"
  dotnet publish "$ROOT/src/Couchbox.Input.Host/Couchbox.Input.Host.csproj" -c Release -o "$stage/input" --nologo \
    -r "$rid" -p:Version="$COUCHBOX_VERSION" -p:InformationalVersion="$COUCHBOX_VERSION"
  local dest=$ROOT/image/mkosi.extra/usr/lib/couchbox
  install -m 0755 "$stage/core/couchbox-core" "$dest/couchbox-core"
  if [[ -f $stage/core/libe_sqlite3.so ]]; then
    install -m 0755 "$stage/core/libe_sqlite3.so" "$dest/libe_sqlite3.so"
  fi
  install -m 0644 "$stage/core/appsettings.json" "$dest/appsettings.json"
  rm -rf "$dest/wwwroot"
  cp -a "$stage/core/wwwroot" "$dest/wwwroot"
  install -m 0755 "$stage/input/couchbox-input" "$dest/couchbox-input"
}

build_image() {
  local start end elapsed img final
  start=$(date +%s)
  verify_pins
  ensure_host_deps
  ensure_dotnet
  if [[ $skip_tests -eq 0 ]]; then
    log "Unit tests"
    dotnet test "$ROOT/src/Couchbox.slnx" -c Release --nologo
  fi
  log "Publishing couchbox-core and couchbox-input"
  publish_dotnet
  stage_payload
  ensure_mkosi
  mkdir -p "$ROOT/image/mkosi.pkgcache" "$ROOT/out"
  log "mkosi build"
  local mkosi_start mkosi_end
  mkosi_start=$(date +%s)
  local mkosi_arch=x86-64
  # The exit trap runs outside this function, so this cannot be local.
  repart_swapped=0
  restore_repart() {
    if [[ ${repart_swapped:-0} -eq 1 ]]; then
      rm -rf "$ROOT/image/mkosi.repart"
      mv "$ROOT/image/mkosi.repart.x86" "$ROOT/image/mkosi.repart"
      repart_swapped=0
    fi
  }
  trap restore_repart EXIT
  if [[ $arch == arm64 ]]; then
    mkosi_arch=arm64
    # mkosi always reads mkosi.repart, and an extra directory is added to it
    # rather than replacing it. Swap in the Pi table for this build only.
    mv "$ROOT/image/mkosi.repart" "$ROOT/image/mkosi.repart.x86"
    mkdir "$ROOT/image/mkosi.repart"
    cp -a "$ROOT/image/mkosi.repart.rpi"/. "$ROOT/image/mkosi.repart"/
    repart_swapped=1
  fi
  SOURCE_DATE_EPOCH=$COUCHBOX_SOURCE_DATE_EPOCH \
    "$MKOSI" --directory "$ROOT/image" --architecture "$mkosi_arch" --force build
  restore_repart
  trap - EXIT
  mkosi_end=$(date +%s)
  if [[ -f $ROOT/out/couchbox.raw ]]; then
    img=$ROOT/out/couchbox.raw
  elif [[ -f $ROOT/out/couchbox ]]; then
    img=$ROOT/out/couchbox
  else
    echo "mkosi did not write out/couchbox.raw" >&2
    ls -la "$ROOT/out" >&2
    exit 1
  fi
  if [[ $arch == arm64 ]]; then
    final=$ROOT/out/couchbox-${COUCHBOX_VERSION}-rpi.img
  else
    final=$ROOT/out/couchbox-${COUCHBOX_VERSION}.img
  fi
  mv -f "$img" "$final"
  # Give the filesystem its per-version UUID before hashing or compressing.
  # Doing that afterwards makes SHA256SUMS describe a different image than the .zst.
  rm -f "${final}.zst" "${final}.zst.sha256"
  log "Packing per-slot update artifacts"
  COUCHBOX_FAIL_HEALTH=${COUCHBOX_FAIL_HEALTH:-0} python3 "$ROOT/scripts/package-slots.py" "$final" "$COUCHBOX_VERSION"
  sha256sum "$final" >"${final}.sha256"
  if [[ $compress -eq 1 ]]; then
    log "Compressing"
    zstd -T0 -10 -f "$final" -o "${final}.zst"
    sha256sum "${final}.zst" >"${final}.zst.sha256"
    printf '%s  %s\n' "$(awk '{print $1}' "${final}.zst.sha256")" "$(basename "${final}.zst")" >>"$ROOT/out/SHA256SUMS"
  fi
  end=$(date +%s)
  elapsed=$((end - start))
  cat >"$ROOT/out/couchbox-${COUCHBOX_VERSION}.build-info" <<EOF
version=${COUCHBOX_VERSION}
image=${final}
bytes=$(stat -c %s "$final")
disk_usage=$(du -h "$final" | awk '{print $1}')
sha256=$(awk '{print $1}' "${final}.sha256")
elapsed_seconds=${elapsed}
mkosi_seconds=$((mkosi_end - mkosi_start))
debian_snapshot=${COUCHBOX_DEBIAN_SNAPSHOT}
dotnet_sdk=${COUCHBOX_DOTNET_SDK}
EOF
  log "Image: ${final}"
  cat "$ROOT/out/couchbox-${COUCHBOX_VERSION}.build-info"
}

case "$command_name" in
  test)
    ensure_dotnet
    dotnet test "$ROOT/src/Couchbox.slnx" -c Release --nologo
    ;;
  qemu)
    exec "$ROOT/scripts/qemu-smoke.sh"
    ;;
  image)
    build_image
    ;;
esac
