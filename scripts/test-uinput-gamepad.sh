#!/bin/bash
# Creates a virtual Xbox pad with uinput and checks the input reader sees A and Right.
set -euo pipefail
cd "$(dirname "$0")/.."

if ! sudo modprobe uinput; then
  echo "uinput module is not available" >&2
  exit 1
fi
sudo chmod a+rw /dev/uinput

proof="$(mktemp)"
rm -f "$proof"
sudo -E env COUCHBOX_UINPUT_PROOF="$proof" PATH="$PATH" \
  dotnet test src/Couchbox.slnx -c Release --nologo --filter Virtual_gamepad_reaches_the_evdev_reader
if ! grep -q '^ok$' "$proof"; then
  echo "the virtual gamepad test did not run against /dev/uinput" >&2
  exit 1
fi
echo "uinput gamepad ok"
