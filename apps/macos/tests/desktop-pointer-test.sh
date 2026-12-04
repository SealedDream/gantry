#!/bin/sh
# Native Mac: letterbox-margin presses and drags never reach a remote desktop (DesktopPointer.swift, V13-MAC-MARGIN).
#   sh apps/macos/tests/desktop-pointer-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/desktop-pointer" Sources/Bastion/DesktopPointer.swift tests/desktop-pointer/main.swift
"$T/desktop-pointer"
