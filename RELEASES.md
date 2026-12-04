# Releases

Downloads and full notes: [GitHub Releases](https://github.com/SealedDream/gantry/releases). Per-release notes: [docs/release/](docs/release/).

## 1.3.0

- Windows: Pause and Resume per transfer; Mac: P pauses or resumes the selected transfer.
- Windows Hello unlock bound to a Hello key signature.
- Plugin opens appear in Recent sessions and the activity log, on Mac and Windows.
- New Plugins page with the catalogue list.
- Windows: redesigned Tasks page; header actions, empty states and table pages match the Mac.
- Mac: Delete with a confirm in the Files pane; the tree keeps its width while a filter is on.
- Mac: faster cold start, toolbar overflow and tree filter.

**Known issues**

- Windows: the first start after a reboot takes about 1.2 s (target 1 s).
- Windows 10: a key pressed right after a click can act on the row that was selected before the click. Fixed in 1.4.
- Mac: some window panels (tunnels, gateways, password generator, host CAs), the library filter, the first local shell and the library slide can stall briefly, up to about 0.1 s. The fix is the 1.4 toolbar work.

Builds are unsigned. First launch: see the README, "First launch".

## 1.2

There is no 1.2: the version went from 1.1.0 to 1.3.0.

## 1.1.0

- Folders hold a main login and ordered backup logins; OpenSSH `IdentityFile`s are tried in order.
- OpenSSH import from a chosen file or folder; credential filter in Properties.
- First launch creates a named library file.
- Windows: Activity, Broadcast Input, Credential Manager, Host CAs, Tunnels, Gateways, Tasks, Settings and Properties match the Mac; "Use Windows Hello next time" at unlock.
- Docker logs open in a large read-only viewer; Linux Services and Processes show as tables.

## 1.0.0

First public release for macOS and Windows: SSH, RDP, VNC and web tabs, SFTP with a transfer queue, saved tunnels, an encrypted vault with Touch ID and Windows Hello, tasks on up to 16 hosts, imports (OpenSSH, PuTTY, `.rdp`, RDCMan, mRemoteNG, CSV) and signed, sandboxed plugins. Offline, no account, no telemetry.
