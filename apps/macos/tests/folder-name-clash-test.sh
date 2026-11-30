#!/bin/sh
# Native Mac: renaming a folder to the name of a folder beside it is refused (case-insensitive), as on Windows.
# No app build, no network.
#   sh apps/macos/tests/folder-name-clash-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/folder-name-clash" Sources/Bastion/FolderNameClash.swift tests/folder-name-clash/main.swift
"$T/folder-name-clash"
# Wiring: the outline's inline rename checks the rule before it renames.
grep -q "FolderNameClash.message" Sources/Bastion/LibraryOutline.swift && echo "PASS the inline rename checks FolderNameClash" || { echo "FAIL the inline rename does not check FolderNameClash"; exit 1; }
