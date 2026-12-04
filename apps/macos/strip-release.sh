#!/bin/sh
# strip-release.sh <executable>: drops the local symbol table (strip -x) and signs the result ad hoc again, as the
# linker had (an edited binary loses its signature and arm64 will not run it unsigned). V13-SPEED-FIX-MAC: the
# local symbols were 26 MB of the 64 MB binary, and the first launch of a new binary pays for every byte while the
# system checks it (pre-main 600 to 1060 ms with them, about 430 ms without). Global symbols stay; bundle.sh
# keeps the full symbols in Gantry.dSYM beside the app (made before stripping) to symbolicate crash reports. Idempotent: an already stripped binary is stripped and signed again unchanged.
set -eu
BIN="$1"
# The identifier the linker signed it with, kept (codesign would otherwise name it after the file).
ID=$(codesign -dv "$BIN" 2>&1 | sed -n 's/^Identifier=//p')
codesign --remove-signature "$BIN"
strip -x "$BIN"
codesign -f -s - ${ID:+-i "$ID"} "$BIN" || { echo "strip-release: ad hoc signing of $BIN failed" >&2; exit 1; }
