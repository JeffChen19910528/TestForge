# Linux installation

Supported and tested: x86_64, Ubuntu 24.04 (see `CROSS_PLATFORM_VALIDATION.md` for exactly what was verified and where).
ARM64 is not verified.

## Install

```
tar -xzf TestForge-1.0.1-linux-x64.tar.gz
./TestForge-1.0.1-linux-x64/install.sh           # ~/.local/opt/testforge, command in ~/.local/bin
testforge doctor
testforge serve --open
```

No root is needed. The build is self-contained; it needs `libicu` only if you have disabled invariant globalisation
(it is on by default), plus the usual glibc and OpenSSL libraries.
The archive can also be run in place without installing: `./testforge serve`.

## What testing your projects needs

| For | Install |
|---|---|
| .NET projects | the .NET SDK (`sudo apt-get install dotnet-sdk-10.0`) |
| Python projects | `python3`, and `pytest` / `coverage` in the project's `.venv` |
| JavaScript/TypeScript projects | Node.js 20 or newer and the project's own `node_modules` |
| Browser tests and workflows | `testforge browsers install chromium`, and once, as root: `npx playwright install-deps` |
| Message tests | a reachable RabbitMQ |

## Data, upgrade, uninstall

- Data is in `~/.local/share/TestForge` (override with `TESTFORGE_HOME`), readable only by you.
- Upgrade: stop TestForge and run `install.sh` from the new archive. The database is migrated on first start.
- Uninstall: `~/.local/opt/testforge/uninstall.sh`. Your data is kept; delete the data directory to remove it.

## Differences from Windows

- Stored secrets are encrypted with a key file in the data directory (mode 0600), not DPAPI.
- The dashboard refuses connections made by other local users.
- If TestForge itself is killed with `SIGKILL`, test processes it started keep running. Stop it with Ctrl+C or `SIGTERM`.
- File names are case-sensitive.
