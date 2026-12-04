<div align="center">

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/media/logo.svg">
    <img src="docs/media/logo.svg" alt="Gantry" width="112">
  </picture>
</p>

<h1>Gantry Terminal: remote administration for sysadmins</h1>

<p>SSH, RDP, VNC, files, tunnels and credentials in one native app for macOS and Windows. One Rust core, an encrypted vault, no account and no telemetry. Works fully offline.</p>

<p align="center">
  <a href="https://github.com/SealedDream/gantry/releases/latest"><img src="https://img.shields.io/github/v/release/SealedDream/gantry?style=for-the-badge&label=release&color=5B54D6" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue.svg?style=for-the-badge" alt="Apache 2.0 License"></a>
  <img src="https://img.shields.io/badge/macOS-14%2B-14171A?style=for-the-badge&logo=apple&logoColor=white" alt="macOS 14 or later">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-14171A?style=for-the-badge&logo=windows&logoColor=white" alt="Windows 10 and 11">
</p>

<p align="center">
  <a href="https://github.com/SealedDream/gantry/releases/latest/download/Gantry-macos-arm64.dmg"><img src="https://img.shields.io/badge/Download_for_Mac-.dmg-14171A?style=for-the-badge&logo=apple&logoColor=white" alt="Download for Mac"></a>
  &nbsp;
  <a href="https://github.com/SealedDream/gantry/releases/latest"><img src="https://img.shields.io/badge/Download_for_Windows-setup.exe-14171A?style=for-the-badge&logo=windows&logoColor=white" alt="Download for Windows"></a>
</p>

<p align="center">
  <strong>
    <a href="#first-connection">Quickstart</a> ·
    <a href="docs/README.md">Docs</a> ·
    <a href="docs/features.md">Features</a> ·
    <a href="https://github.com/SealedDream/gantry/releases/latest">Download</a> ·
    <a href="SECURITY.md">Security</a>
  </strong>
</p>

<!-- VIDEO: replace here -->
<!-- GitHub plays video inline only from a user-attachments URL. When the new film is uploaded in the
     GitHub web editor, replace this whole block (up to "VIDEO: end") with that single URL line. -->
<p align="center">
  <a href="docs/media/video/gantry-launch.mp4"><img src="docs/media/poster.png" alt="Gantry launch film: click to play" width="900"></a>
  <br><sub><a href="docs/media/video/gantry-launch.mp4">Watch the launch film (68 s)</a></sub>
</p>
<!-- VIDEO: end -->

<p align="center">
  <img src="docs/images/gantry-window.png" alt="The Gantry window: a library of servers in folders on the left, the Web folder's hosts with address, type, status and user on the right" width="900">
</p>

</div>

---

## Before you begin

You need one of:

- macOS 14 or later, on Apple silicon
- Windows 10 or 11, x64

## Install

| Platform | Get it |
|---|---|
| macOS 14+ (Apple silicon) | `Gantry-macos-arm64.dmg` or `.zip` from [Releases](https://github.com/SealedDream/gantry/releases/latest) |
| Windows 10 and 11 (x64) | `Gantry-<version>-windows-x64-setup.exe` or `Gantry-windows-x64.zip` from [Releases](https://github.com/SealedDream/gantry/releases/latest) |
| Windows, Microsoft Store | Coming |

Windows builds will be code-signed through the [SignPath Foundation](https://signpath.org/) ([policy](CODE-SIGNING.md)). Privacy: [PRIVACY.md](PRIVACY.md).

Windows from PowerShell (per user, no admin):

```powershell
irm https://github.com/SealedDream/gantry/releases/latest/download/install.ps1 | iex
```

Every release has a `SHA256SUMS` file. Check it before you open a download:

```bash
shasum -a 256 -c SHA256SUMS --ignore-missing
```

On Windows use `Get-FileHash` and compare with `SHA256SUMS`.

<details>
<summary><b>First launch (unsigned builds)</b></summary>

Gantry is not signed with a paid certificate, so your system warns you once.

- **Mac:** drag Gantry to Applications, then right-click it › **Open** › **Open**. If you only see **Done**, go to **System Settings › Privacy & Security** and click **Open Anyway**.
- **Windows:** run the setup (or `Gantry.exe` from the zip). At "Windows protected your PC", click **More info › Run anyway**.

Windows setup options: a version or all users with `& ([scriptblock]::Create((irm <install.ps1 url>))) -Version <version> -AllUsers`; silent with `setup.exe /VERYSILENT /CURRENTUSER`. Uninstall from **Settings › Apps › Gantry Terminal**; your library in `%APPDATA%\Gantry` stays unless you tick remove.
</details>

After that, Gantry updates itself: **Check for Updates** installs only a release whose signed manifest verifies.

## First connection

1. Open Gantry. The first launch creates a library file.
2. Add a server: a new SSH Terminal entry with its host and user. Or import what you have: OpenSSH config, PuTTY, `.rdp`, RDCMan, mRemoteNG or CSV.
3. Double-click it. On first connect Gantry shows the host key fingerprint; check it and click **Trust and Connect**.
4. Save the password or key in the vault when asked. It is encrypted and unlocked with Touch ID or Windows Hello.

## Features

- **Library:** folders, tags and search; settings inherit down the tree.
- **SSH:** strict host keys, jump hosts, agent, certificates, split panes, broadcast, snippets, tmux and Mosh.
- **RDP, VNC and web pages** in tabs next to your terminals.
- **Files:** SFTP browser with a transfer queue; SCP and FTPS.
- **Tunnels:** saved local, remote and SOCKS forwards.
- **Vault:** Argon2id and XChaCha20-Poly1305; optional Vaultwarden.
- **Tasks:** one command on up to 16 hosts, with a check before production.
- **Command palette** for every command and host.

The full list: [docs/features.md](docs/features.md). Screenshots: [gallery](docs/media/gallery/README.md).

## Plugins

Plugins are signed WebAssembly components that run in a sandbox. They see only the host they were opened on and never see your password. Official plugins ship with each release in `plugins/`: Docker, Kubernetes, Proxmox VE, VMware ESXi and vCenter, PostgreSQL. Add them in **Settings › Plugins › Install from File…**.

Write your own: [docs/plugins/AUTHORING.md](docs/plugins/AUTHORING.md).

## Build from source

Each crate (`core`, `core-ffi`, `core-cabi`, `rdp-ffi`) has its own `Cargo.toml`; there is no root workspace.

```bash
cd core && cargo test
```

Mac:

```bash
cd apps/macos && ./build-core.sh && ./build-rdp.sh && swift build -c release && ./bundle.sh
```

Windows, in `apps\windows`: `build-core.ps1`, `cargo build --release` in `..\..\cli`, `dotnet publish BastionShell.csproj -c Release -p:Platform=x64 -r win-x64`, then `package-windows.ps1 -NoInstaller`.

Tests: [docs/TESTING.md](docs/TESTING.md). Design: [ARCHITECTURE.md](ARCHITECTURE.md).

## Security

Offline by default. A changed SSH host key is always refused. Secrets stay in the encrypted vault, never in documents, backups or logs. Telnet and plain FTP stay off until you accept the risk.

Details: [SECURITY.md](SECURITY.md) and [THREAT_MODEL.md](THREAT_MODEL.md). Report a vulnerability privately: **Security › Report a vulnerability** on this repository.

## Contributing

Open an issue before a large change. See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md). What comes next: [ROADMAP.md](ROADMAP.md). What changed: [RELEASES.md](RELEASES.md).

## License

[Apache-2.0](LICENSE). See [NOTICE](NOTICE); third-party notices are in [licenses/](licenses/).
