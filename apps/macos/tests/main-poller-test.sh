#!/bin/sh
# Native Mac: the main-actor poller used by TriggerRuntime and the common-mode timer (MainPoller.swift), MAC-TRIGGER-CRASH.
#   sh apps/macos/tests/main-poller-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -swift-version 6 -o "$T/main-poller" Sources/Bastion/MainPoller.swift tests/main-poller/main.swift
"$T/main-poller"
