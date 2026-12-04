#!/bin/sh
# Native Mac: the Library column split between the outline and its sections (SidebarFit.swift, V13-TREE-150).
# No app build, no network.
#   sh apps/macos/tests/sidebar-fit-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/sidebar-fit" Sources/Bastion/SidebarFit.swift tests/sidebar-fit/main.swift
"$T/sidebar-fit"
