#!/bin/sh
# Native Mac: Personal recovery when this Mac has no device key (LibraryRecovery.swift), 1.1. No app build.
#   sh apps/macos/tests/library-recovery-test.sh
set -eu
cd "$(dirname "$0")/.."
T=$(mktemp -d); trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/library-recovery" Sources/Bastion/LibraryRecovery.swift tests/library-recovery/main.swift
"$T/library-recovery"
