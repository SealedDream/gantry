# Features

Gantry Terminal for macOS 14+ and Windows 10/11. Both apps share one Rust core and have the same features, except things that belong to one OS (Touch ID on the Mac, Windows Hello on Windows).

![The Gantry window](images/gantry-window.png)

## Library

- Folders, tags, favourites and search. Settings (user, credential, gateway) inherit down the tree.
- Several library files; workspaces reopen a set of tabs.
- Recent sessions, including plugin views.
- Imports: OpenSSH config (file or folder), PuTTY, `.rdp`, RDCMan, mRemoteNG, CSV. Passwords are never imported.

## Connections

- **SSH:** strict host-key checking (a changed key is always refused), jump hosts, agent, host certificates and CAs, ordered backup logins.
- **Terminal:** split panes, broadcast input, snippets, session logs, tmux attach, Mosh, local shells.
- **RDP:** certificate pinning, NLA, clipboard, sound, one shared folder.
- **VNC** and **web pages** in tabs.
- **Files:** SFTP browser with a transfer queue (pause, resume, retry); SCP and FTPS.
- **Tunnels:** saved local, remote and SOCKS forwards on `127.0.0.1`, started on demand.
- **Gateways** for routing connections.

## Credentials

- Encrypted vault: Argon2id and XChaCha20-Poly1305.
- Touch ID or Windows Hello unlock; auto-lock on screen lock and sleep.
- Optional Vaultwarden provider. Password generator.

## Automation

- Tasks: one command on 1–16 hosts, with a check before production. Triggers.
- Command palette for every command and host.
- Command-line tool (`cli/`).

## Plugins

Signed WebAssembly components in a sandbox, limited to the host they were opened on. Official: Docker, Kubernetes, Proxmox VE, VMware ESXi / vCenter, PostgreSQL. See [plugins/AUTHORING.md](plugins/AUTHORING.md).

## Privacy

No account, no telemetry, fully offline. Updates install only after their Ed25519-signed manifest verifies.
