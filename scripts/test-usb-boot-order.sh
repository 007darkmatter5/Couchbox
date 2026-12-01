#!/bin/bash
# The EEPROM rewrite does not need a Pi. The copy itself does.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
tool=$ROOT/image/mkosi.extra/usr/lib/couchbox/couchbox-install-usb
tmp=$(mktemp)
printf 'BOOT_UART=0\nBOOT_ORDER=0xf41\n' >"$tmp"
bash "$tool" rewrite-test "$tmp"
grep -qx 'BOOT_ORDER=0xf14' <(grep '^BOOT_ORDER=' "$tmp")
printf 'BOOT_UART=0\n' >"$tmp"
bash "$tool" rewrite-test "$tmp"
grep -qx 'BOOT_ORDER=0xf14' <(grep '^BOOT_ORDER=' "$tmp")
rm -f "$tmp"
echo "usb boot order checks passed"
