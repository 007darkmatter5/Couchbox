#!/bin/bash
# A hung getent must not hold the boot check open. The fake lookup sleeps
# longer than the deadline; the check has to print dns-failed and exit.
set -euo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
bin=$(mktemp -d)
trap 'rm -rf "$bin"' EXIT

cat >"$bin/systemctl" <<'EOF'
#!/bin/bash
exit 0
EOF
cat >"$bin/getent" <<'EOF'
#!/bin/bash
sleep 30
echo "1.2.3.4 api.github.com"
EOF
chmod 755 "$bin/systemctl" "$bin/getent"

start=$(date +%s)
set +e
PATH="$bin:$PATH" COUCHBOX_NET_CHECK_LOOKUP_TIMEOUT=1 COUCHBOX_NET_CHECK_RESOLVE_WAIT=2 COUCHBOX_NET_CHECK_DNS_WAIT=3 \
  bash "$root/image/mkosi.extra/usr/lib/couchbox/couchbox-net-check" >"$bin/out" 2>&1
code=$?
set -e
elapsed=$(( $(date +%s) - start ))
if [[ $code -eq 0 ]]; then
  echo "hung lookup was treated as success" >&2
  cat "$bin/out" >&2
  exit 1
fi
if ! grep -q 'couchbox-net-check: dns-failed' "$bin/out"; then
  echo "missing dns-failed line" >&2
  cat "$bin/out" >&2
  exit 1
fi
if [[ $elapsed -gt 15 ]]; then
  echo "check ran for ${elapsed}s; a hung getent was not bounded" >&2
  exit 1
fi
echo "net-check bounded a hung lookup in ${elapsed}s"
