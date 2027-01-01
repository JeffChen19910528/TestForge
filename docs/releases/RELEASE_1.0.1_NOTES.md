# TestForge 1.0.1

A hardening release on top of 1.0.0. See [CHANGELOG.md](../../CHANGELOG.md) for the list of changes.

## Downloads

| File | For |
|---|---|
| `artifacts/installer/TestForge-Setup-1.0.1.exe` | Windows x64 installer |
| `artifacts/installer/TestForge-1.0.1-win-x64-portable.zip` | Windows x64 portable |
| `artifacts/linux/TestForge-1.0.1-linux-x64.tar.gz` | Linux x64 |

Checksums: `artifacts/installer/TestForge-1.0.1-BUILD-INFO.json` and the `.sha256` file beside the Linux archive.

**These are unsigned Development Builds.** No production certificate was available, so Windows does not identify the
publisher and SmartScreen may warn.

## Upgrading

Install over 1.0.0. Take `testforge backup` first if you may want to go back: the database migration is one-way.

## Not verified

Clean Windows machine; physical Linux or a fresh Linux VM; ARM64; Production signing with a real certificate;
installing an Internal certificate into the trust stores; SmartScreen behaviour.
