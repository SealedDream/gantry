#!/bin/sh
# Native Mac: short windows keep the Library outline's minimum height; the Credentials list gives way (SidebarFit.swift).
# No app build, no network.
#   sh apps/macos/tests/sidebar-fit-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/sidebar-fit" Sources/Bastion/SidebarFit.swift tests/sidebar-fit/main.swift
"$T/sidebar-fit"
