# Code signing policy

Free code signing for the Windows builds of Gantry Terminal is provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What is signed

The Windows release files published on [GitHub Releases](https://github.com/SealedDream/gantry/releases): the setup (`Gantry-<version>-windows-x64-setup.exe`), the program files inside the zip, and the plugin host. They are built from this repository's source by an automated build on GitHub. Microsoft Store packages are signed by Microsoft. Mac builds are signed ad hoc.

Until signing is active, releases are unsigned; every release lists SHA-256 checksums in `SHA256SUMS`.

## Team roles

- Committers and reviewers: [members of the SealedDream organisation](https://github.com/orgs/SealedDream/people)
- Approvers: the project owner (SealedDream)

Every signing request is approved by hand by an approver, for a build of a tagged release only.

## Privacy

This program does not transfer any information to other networked systems unless the user asks it to: it connects only to the hosts the user opens, and to GitHub and the plugin catalogue for updates and plugins the user requests. See [PRIVACY.md](PRIVACY.md).
