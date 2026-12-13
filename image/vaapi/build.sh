#!/usr/bin/env bash
# Builds the Intel VA-API driver Plex's sandbox needs on chips its stock driver is too old for (Arrow Lake etc.).
#   image/vaapi/build.sh [output-tree]      default: out/vaapi-tree
# Writes <tree>/usr/lib/couchbox/vaapi/ :
#   dri/iHD_drv_video.so   intel-media-driver, built against the Plex runtime's libva 2.19 (exports __vaDriverInit_1_19)
#   dri/libigdgmm.so.12    gmmlib; iHD finds it next to itself (RUNPATH $ORIGIN)
#   vaprobe                small libva test program, built in the same runtime
#   MANIFEST, licenses/    versions and sha256 of the three files; the upstream licenses
# mkosi copies the tree into PC images only (image/mkosi.conf.d/10-pc.conf). Nothing here is installed on the build host.
# Needs: flatpak, bwrap, curl, sha256sum, and sudo only if unprivileged user namespaces are blocked. Takes about 10 minutes.
set -euo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
# shellcheck source=pins.env
. "$here/pins.env"
tree=${1:-$root/out/vaapi-tree}
work=${VAAPI_WORK:-$root/out/vaapi-work}
mkdir -p "$work" "$(dirname "$tree")"
work=$(cd "$work" && pwd)
tree=$(cd "$(dirname "$tree")" && pwd)/$(basename "$tree")
log() { printf '== vaapi: %s\n' "$*"; }

# 1. The SDK, at the pinned commit.
export FLATPAK_USER_DIR=$work/flatpak
flatpak --user remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
if ! flatpak --user info "$SDK_REF" >/dev/null 2>&1; then
  flatpak --user install -y --noninteractive --no-related flathub "$SDK_REF"
fi
if [[ $(flatpak --user info --show-commit "$SDK_REF") != "$SDK_COMMIT" ]]; then
  flatpak --user update -y --noninteractive --no-related --commit="$SDK_COMMIT" "$SDK_REF"
fi
if [[ $(flatpak --user info --show-commit "$SDK_REF") != "$SDK_COMMIT" ]]; then
  echo "SDK commit is not the pinned $SDK_COMMIT" >&2
  exit 1
fi
sdk=$(flatpak --user info --show-location "$SDK_REF")/files
log "SDK $SDK_REF at ${SDK_COMMIT:0:12}"

# 2. The sources, checked against their sha256.
fetch() { # name url sha256 destdir
  local tgz=$work/$1.tar.gz
  [[ -f $tgz ]] || curl -fsSL --retry 5 --retry-delay 5 -o "$tgz" "$2"
  echo "$3  $tgz" | sha256sum -c - >&2
  rm -rf "$4"
  mkdir -p "$4"
  tar -xzf "$tgz" -C "$4" --strip-components=1
}
fetch "gmmlib-$GMMLIB_VERSION" "$GMMLIB_URL" "$GMMLIB_SHA256" "$work/src-gmmlib"
fetch "media-driver-$MEDIA_VERSION" "$MEDIA_URL" "$MEDIA_SHA256" "$work/src-media"

# 3. Build inside the SDK. The sandbox has no network and sees only /usr (the SDK), /work and a private /tmp.
inbox() {
  # root's bwrap needs no user namespace (CI runners block them); otherwise use sudo when it works without a password.
  local bw=(bwrap)
  if [[ $EUID -ne 0 ]] && sudo -n true >/dev/null 2>&1; then
    bw=(sudo bwrap)
  fi
  local rc=0
  "${bw[@]}" --ro-bind "$sdk" /usr --symlink usr/bin /bin --symlink usr/lib /lib --symlink usr/lib64 /lib64 \
    --symlink usr/sbin /sbin --proc /proc --dev /dev --tmpfs /tmp --bind "$work" /work --ro-bind "$here" /here \
    --chdir /work --unshare-ipc --unshare-pid --unshare-uts --unshare-net --clearenv --setenv PATH /usr/bin --setenv HOME /tmp "$@" || rc=$?
  # root-run sandboxes leave root-owned files in the work folder
  [[ ${bw[0]} != sudo ]] || sudo chown -R "$(id -u):$(id -g)" "$work"
  return "$rc"
}
rm -rf "$work/b-gmm" "$work/b-media" "$work/inst"
log "libva in the SDK"
libva=$(inbox pkg-config --modversion libva)
if [[ $libva != "$LIBVA_EXPECT" ]]; then
  echo "SDK libva is $libva, expected $LIBVA_EXPECT" >&2
  exit 1
fi
log "building gmmlib $GMMLIB_VERSION"
inbox bash -c 'set -e
  cmake -S src-gmmlib -B b-gmm -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_TYPE=release -DCMAKE_INSTALL_PREFIX=/work/inst >/dev/null
  ninja -C b-gmm install >/dev/null'
log "building intel-media-driver $MEDIA_VERSION against libva $libva (this is the long step)"
inbox bash -c 'set -e
  export PKG_CONFIG_PATH=/work/inst/lib/pkgconfig
  cmake -S src-media -B b-media -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=/work/inst \
    -DENABLE_PRODUCTION_KMD=ON -DMEDIA_RUN_TEST_SUITE=OFF -DBUILD_CMRTLIB=OFF \
    -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON -DCMAKE_INSTALL_RPATH=\$ORIGIN -DLIBVA_DRIVERS_PATH=/work/inst/lib/dri >/dev/null
  ninja -C b-media install >/dev/null'
log "building vaprobe"
inbox bash -c 'set -e; gcc -O2 -Wall -Werror -o /work/inst/vaprobe /here/vaprobe.c -lva -lva-drm'

# 4. Check what came out, then lay out the tree.
dest=$tree/usr/lib/couchbox/vaapi
rm -rf "$tree"
mkdir -p "$dest/dri" "$dest/licenses"
inbox bash -c 'strip --strip-unneeded /work/inst/lib/dri/iHD_drv_video.so /work/inst/lib/libigdgmm.so.12 /work/inst/vaprobe'
cp "$work/inst/lib/dri/iHD_drv_video.so" "$dest/dri/"
cp -L "$work/inst/lib/libigdgmm.so.12" "$dest/dri/"
cp "$work/inst/vaprobe" "$dest/"
cp "$work/src-media/LICENSE.md" "$dest/licenses/intel-media-driver-LICENSE.md"
cp "$work/src-gmmlib/LICENSE.md" "$dest/licenses/intel-gmmlib-LICENSE.md"
chmod 755 "$dest/vaprobe" "$dest/dri/iHD_drv_video.so"
chmod 644 "$dest/dri/libigdgmm.so.12" "$dest/licenses/"*
# Output goes to variables first: "grep -q" closing the pipe early would make nm fail under pipefail.
exports=$(nm -D "$dest/dri/iHD_drv_video.so")
if ! grep -q ' T __vaDriverInit_1_19$' <<<"$exports"; then
  echo "iHD does not export __vaDriverInit_1_19" >&2
  exit 1
fi
if grep -Eq ' T __vaDriverInit_1_(2[0-9]|[3-9][0-9])$' <<<"$exports"; then
  echo "iHD exports a newer VA-API entry than libva 2.19 knows" >&2
  exit 1
fi
runpath=$(readelf -d "$dest/dri/iHD_drv_video.so" | grep -E 'RUNPATH|RPATH' || true)
if [[ $runpath != *'[$ORIGIN]'* || $runpath == *work* ]]; then
  echo "iHD run path is not \$ORIGIN only: $runpath" >&2
  exit 1
fi
{
  echo "Couchbox Plex VA-API driver"
  echo "intel-media-driver $MEDIA_VERSION (source sha256 $MEDIA_SHA256)"
  echo "intel-gmmlib $GMMLIB_VERSION (source sha256 $GMMLIB_SHA256)"
  echo "built in $SDK_REF commit $SDK_COMMIT with libva $libva (VA-API; the SDK has libva 2.19)"
  (cd "$dest" && sha256sum dri/iHD_drv_video.so dri/libigdgmm.so.12 vaprobe)
} > "$dest/MANIFEST"
chmod 644 "$dest/MANIFEST"
cat "$dest/MANIFEST"
du -sh "$dest"
log "done: $dest"
