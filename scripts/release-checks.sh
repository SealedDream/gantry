#!/bin/sh
# Every dependency check a release needs, in one run (there is no CI; Codex D04/L04).
# scripts/release.sh runs this first; run it by hand after dependency changes. docs/DEPENDENCIES.md.
set -eu
cd "$(dirname "$0")/.."
sh scripts/audit-deps.sh
sh scripts/deny.sh
# The npm audit covers the Tauri front end only; the public export ships neither.
if [ -f scripts/audit-npm.sh ] && [ -d ui-tauri ]; then sh scripts/audit-npm.sh; else echo "npm audit skipped: no ui-tauri in this tree"; fi
python3 scripts/notices.py --check
sh scripts/sbom.sh
