#!/bin/sh
# Native Mac, U107: the Telnet allow rule, and that only the app's own settings model is registered with TelnetPolicy
# (a temporary SettingsModel() replaced it, and Telnet read as off although security.allow-telnet was true).
# No app build, no network.
#   sh apps/macos/tests/telnet-policy-test.sh
set -eu
cd "$(dirname "$0")/.."
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
swiftc -O -o "$T/telnet-policy" Sources/Bastion/TelnetPolicyRule.swift tests/telnet-policy/main.swift
"$T/telnet-policy"
# Wiring: SettingsModel.init must not register itself; BastionApp registers the app's model once.
if grep -n "TelnetPolicy\.\(settings =\|use(\)" Sources/Bastion/SettingsModel.swift; then echo "FAIL SettingsModel registers itself with TelnetPolicy"; exit 1; fi
n=$(grep -c "TelnetPolicy.use(" Sources/Bastion/*.swift | awk -F: '{s+=$2} END {print s}')
[ "$n" = 1 ] && echo "PASS one TelnetPolicy.use, in the app" || { echo "FAIL TelnetPolicy.use called $n times"; exit 1; }
