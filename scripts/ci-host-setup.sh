#!/usr/bin/env bash
# Packages the image build needs on a fresh Ubuntu runner.
set -euo pipefail

sudo apt-get update
sudo DEBIAN_FRONTEND=noninteractive apt-get install -y \
  bubblewrap \
  ca-certificates \
  curl \
  debootstrap \
  dosfstools \
  e2fsprogs \
  fdisk \
  git \
  gdisk \
  mtools \
  ovmf \
  python3 \
  python3-pefile \
  python3-pip \
  qemu-system-x86 \
  qemu-user-static \
  systemd-container \
  xz-utils

keyring_deb=$(mktemp)
curl -fsSL -o "$keyring_deb" \
  http://deb.debian.org/debian/pool/main/d/debian-archive-keyring/debian-archive-keyring_2025.1_all.deb
sudo dpkg -i "$keyring_deb"
rm -f "$keyring_deb"

if ! command -v mkosi >/dev/null || [[ $(mkosi --version 2>/dev/null) != *27.1* ]]; then
  src=$(mktemp -d)
  git clone --depth 1 --branch v27.1 https://github.com/systemd/mkosi.git "$src"
  # pip's build cleanup cannot delete mkosi's read-only package data and
  # then exits non-zero, so copy the pure-Python package into place.
  chmod -R u+w "$src"
  py=$(python3 -c 'import sys; print(f"{sys.version_info.major}.{sys.version_info.minor}")')
  dest="/usr/local/lib/python${py}/dist-packages/mkosi"
  sudo rm -rf "$dest"
  sudo cp -a "$src/mkosi" "$dest"
  sudo tee /usr/local/bin/mkosi >/dev/null <<'EOF'
#!/usr/bin/python3
from mkosi.__main__ import main

if __name__ == "__main__":
    raise SystemExit(main())
EOF
  sudo chmod 755 /usr/local/bin/mkosi
  rm -rf "$src"
fi

if [[ $(uname -m) != aarch64 && ! -e /proc/sys/fs/binfmt_misc/qemu-aarch64 ]]; then
  sudo mount -t binfmt_misc binfmt_misc /proc/sys/fs/binfmt_misc 2>/dev/null || true
  if [[ -f /usr/lib/binfmt.d/qemu-aarch64.conf && -f /proc/sys/fs/binfmt_misc/register ]]; then
    line=$(sed -n 's/^[[:space:]]*//p' /usr/lib/binfmt.d/qemu-aarch64.conf | head -1)
    echo "$line" | sudo tee /proc/sys/fs/binfmt_misc/register >/dev/null || true
  fi
fi

mkosi --version
