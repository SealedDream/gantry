#!/bin/sh
# Native Mac: Edit Locally's trusted editor is TextEdit at its system path (TrustedEditor.swift, ER-C02).
#   sh apps/macos/tests/trusted-editor-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/trusted-editor" Sources/Bastion/TrustedEditor.swift tests/trusted-editor/main.swift
"$T/trusted-editor"
