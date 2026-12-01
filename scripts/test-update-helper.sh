#!/bin/bash
# Unit checks for the release picker. No network and no image build.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
python3 - "$ROOT/image/mkosi.extra/usr/lib/couchbox/update_check.py" <<'PY'
import contextlib
import importlib.util
import io
import json
import sys

path = sys.argv[1]
spec = importlib.util.spec_from_file_location("update_check", path)
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)

assert mod.best_newer("0.2.0", {"0.2.0", "0.2.1"}) == "0.2.1"
assert mod.best_newer("0.2.1", {"0.2.0", "0.2.1"}) is None
assert mod.best_newer("0.2.0", {"0.10.0", "0.2.1"}) == "0.10.0"
text = """
aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  couchbox_0.2.1_11111111-2222-3333-4444-555555555555.root.gz
bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  couchbox_0.2.1.efi
cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  couchbox-0.2.1.img.zst
dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd *couchbox_0.2.2_aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee.root.gz
"""
assert mod.versions_in_sums(text) == {"0.2.1"}
pi = """
aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  couchbox_0.4.1_11111111-2222-3333-4444-555555555555.root-rpi.gz
bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  couchbox_0.4.1_rpi.boot.gz
cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  couchbox_0.4.1.efi
"""
assert mod.versions_in_sums(pi) == set()
assert mod.versions_in_sums(pi, "rpi4") == {"0.4.1"}
assert mod.versions_in_sums(text, "rpi4") == set()
plain = mod.TAG_RE.match("v0.2.3")
suffixed = mod.TAG_RE.match("v0.2.3-m2-test")
assert plain and plain.group(1) == "0.2.3"
assert suffixed and suffixed.group(1) == "0.2.3"
assert not mod.TAG_RE.match("latest")
assert mod.best_newer("0.2.2", {"0.2.2", "0.2.3"}) == "0.2.3"
out = io.StringIO()
err = io.StringIO()
with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
    mod.report_failure("0.4.0", TimeoutError("urlopen error timed out"))
body = json.loads(out.getvalue())
assert body["message"] == "The update check did not finish. Try again."
assert "urlopen error timed out" in err.getvalue()
assert "urlopen" not in body["message"]
print("update helper checks passed")
PY
