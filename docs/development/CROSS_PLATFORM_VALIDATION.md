# Cross-platform validation (1.0.1)

## Where it was run

| | Windows | Linux |
|---|---|---|
| System | Windows 11 Pro 10.0.26300, the development machine | Ubuntu 24.04.5 LTS in **WSL2** (kernel 6.6.87.2-microsoft-standard) |
| Isolation | none (has development tools installed) | a new distribution created from the `ubuntu:24.04` image; Windows PATH removed |
| .NET / Node / Python | 11.0.101 SDK (targets net10.0) / 22.20 / 3.11 | 10.0.116 / 22.20.0 / 3.12.3 |

**WSL2 is not a physical Linux machine or a fresh Linux VM**: it has Microsoft's kernel, no systemd-managed desktop,
and shares the network with Windows. A Windows machine without development tools was **not** available.

## Results

| Suite | Windows | Linux (WSL2) |
|---|---|---|
| Unit | 59 | 59 |
| Integration | 35 | 35 |
| Adapter contract (10 example sets, real frameworks, real RabbitMQ) | 11 | 11 |
| Frontend unit | 12 | 12 |
| Playwright E2E against the published application | 16 | 16 |
| Signing modes | 9 | not applicable |
| Install / upgrade / uninstall | 11 (`Acceptance.ps1`, including the interactive wizard) | smoke: 50 as a normal user, 55 as root |

The RabbitMQ used from both sides was one `rabbitmq:3.13-alpine` container bound to loopback.
The Linux binary was built in Linux and run in Linux; nothing is inferred from a Windows cross-build.

The root smoke run adds: a real full disk (24 MB `tmpfs`) and refusal of a second local user.

## Differences found and handled

- Only `python3` exists on many Linux systems: `python` now falls back to it.
- File names are case-sensitive: path and coverage comparisons follow the platform.
- No job objects: each test tree is a process group, measured through `/proc` and killed as a group.
- `SIGTERM`/`SIGHUP` to the CLI must be passed to test processes: handled.
- Free space must be read from the containing mount, not `/`.
- A refused connection takes about 2 s on Windows and is immediate on Linux (affects short client timeouts).

## ARM64

`linux-arm64` publishes successfully (checked to be an aarch64 ELF). It was **not executed**: NOT VERIFIED.

## Acceptance on a clean Windows VM (not yet done)

1. Create a Windows 10/11 x64 VM without .NET SDK, Node.js or Python.
2. Copy `TestForge-Setup-1.0.1.exe`, the portable zip, `TestForge-Setup-1.0.0.exe` and `tests\windows\Acceptance.ps1`.
3. From a desktop session:
   `powershell -ExecutionPolicy Bypass -File Acceptance.ps1 -Setup TestForge-Setup-1.0.1.exe -Zip TestForge-1.0.1-win-x64-portable.zip -PreviousSetup TestForge-Setup-1.0.0.exe -Interactive -ResultFile result.json`
4. Separately, download the installer through a browser and record what SmartScreen shows.

External dependencies of the application itself: none (the .NET runtime is included). `doctor` will report the
project tools as missing on such a VM, which is expected; it exits 0 because they are optional.

## Acceptance on a Linux VM (not yet done)

On a disposable Ubuntu 24.04 VM: `sudo bash scripts/linux/provision.sh`, `bash scripts/linux/package.sh`,
then `bash scripts/linux/smoke.sh artifacts/linux/TestForge-1.0.1-linux-x64.tar.gz <source with npm ci done in the JS examples> result.json`.
