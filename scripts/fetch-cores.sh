#!/bin/bash
# Download the pinned RetroArch cores and check every file before it is copied
# into the image. The URL and the hashes live in config/cores.lock.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
lock=${COUCHBOX_CORES_LOCK:-$root/config/cores.lock}
dest=${1:-$root/image/mkosi.extra/usr/lib/libretro}

if [[ ! -f $lock ]]; then
  echo "missing $lock" >&2
  exit 1
fi

url=""
archive=""
prefix=""
declare -A want=()
while read -r key rest; do
  [[ -z ${key:-} || $key == \#* ]] && continue
  if [[ $key == archive ]]; then
    kind=${rest%% *}
    value=${rest#* }
    case $kind in
      sha256) archive=$value ;;
      url) url=$value ;;
      prefix) prefix=$value ;;
    esac
    continue
  fi
  if [[ $key == *_libretro.so ]]; then
    want[$key]=${rest%% *}
  fi
done <"$lock"

if [[ -z $url || -z $archive || -z $prefix || ${#want[@]} -eq 0 ]]; then
  echo "cores.lock is incomplete" >&2
  exit 1
fi

seven() {
  if command -v 7z >/dev/null 2>&1; then
    7z "$@"
  elif command -v 7zz >/dev/null 2>&1; then
    7zz "$@"
  else
    return 127
  fi
}

if ! command -v 7z >/dev/null 2>&1 && ! command -v 7zz >/dev/null 2>&1; then
  if [[ $(id -u) -eq 0 ]]; then
    apt-get update -qq
    apt-get install -y -qq p7zip-full || apt-get install -y -qq 7zip
  fi
fi
if ! command -v 7z >/dev/null 2>&1 && ! command -v 7zz >/dev/null 2>&1; then
  echo "7z is required to unpack the pinned cores" >&2
  exit 1
fi

cache=${TMPDIR:-/var/tmp}/couchbox-cores-$archive.7z
fetch_archive() {
  tmp=$cache.partial
  curl -fL --retry 3 -o "$tmp" "$url"
  got=$(sha256sum "$tmp" | awk '{print $1}')
  if [[ $got != "$archive" ]]; then
    rm -f "$tmp"
    return 1
  fi
  mv -f "$tmp" "$cache"
}
if [[ ! -f $cache ]] || [[ $(sha256sum "$cache" | awk '{print $1}') != "$archive" ]]; then
  # The nightly file is replaced in place. A download during that replace
  # hashes wrong; one more fetch is enough when the pin itself is still current.
  if ! fetch_archive; then
    echo "core archive hash mismatch; retrying once" >&2
    sleep 15
    if ! fetch_archive; then
      echo "core archive hash mismatch" >&2
      exit 1
    fi
  fi
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
args=()
for name in "${!want[@]}"; do
  args+=("$prefix/$name")
done
seven e -y -o"$work" "$cache" "${args[@]}" >/dev/null

install -d -m 0755 "$dest"
for name in "${!want[@]}"; do
  file=$work/$name
  if [[ ! -f $file ]]; then
    echo "missing $name in the core archive" >&2
    exit 1
  fi
  got=$(sha256sum "$file" | awk '{print $1}')
  if [[ $got != ${want[$name]} ]]; then
    echo "$name hash mismatch" >&2
    exit 1
  fi
  install -m 0644 "$file" "$dest/$name"
done
echo "pinned ${#want[@]} cores"
