# Installation

## Windows (installer)

Run `TestForge-Setup-1.0.1.exe`. It installs for the current user into `%LOCALAPPDATA%\Programs\TestForge`
without administrator rights. The .NET runtime is included. Optional tasks add `testforge` to your PATH and create
a desktop shortcut. The published build is an unsigned **Development Build**, so Windows SmartScreen may warn before running it
(see [CODE_SIGNING.md](../development/CODE_SIGNING.md)).

Silent install: `TestForge-Setup-1.0.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART [/DIR="..."] [/TASKS="addtopath,desktopicon"]`.

Start **TestForge** from the Start menu. A console window hosts the local server (closing it stops TestForge)
and the dashboard opens at http://localhost:5180. The database is created on first launch.

## Portable

Unzip `TestForge-1.0.1-win-x64-portable.zip` anywhere and run `testforge.exe serve --open`.

## Tools needed to test your projects

TestForge does not bundle these. Install only what your projects use, then check **Settings > Tools & frameworks**
or run `testforge doctor`.

| Projects | Needs |
| --- | --- |
| .NET | A .NET SDK able to build them |
| Python | Python 3.9+, plus `pytest` if used; `coverage` for coverage |
| JavaScript / TypeScript | Node.js 20+ and the project's `node_modules` (`npm install`) |
| Browser workflows | `testforge browsers install chromium` (or `firefox`, `webkit`) |
| Existing Playwright suites | `npx playwright install` inside that project |

Installing tools and restoring packages the first time needs network access (or a local package mirror).
TestForge itself runs without one.

## Data, backup and restore

Data lives in `%LOCALAPPDATA%\TestForge` (override with the `TESTFORGE_HOME` environment variable).

```
testforge backup C:\backups\testforge.zip
testforge restore C:\backups\testforge.zip
```

Stop the server before restoring. A backup contains registrations, settings, profiles and history, not artifact files
or logs. On Windows, secrets are encrypted for your user account and cannot be decrypted by another user or machine.

## Uninstall

Use **Apps & features** or the Start menu's *Uninstall TestForge*. Your data directory is kept; delete
`%LOCALAPPDATA%\TestForge` to remove history and settings too.

## Upgrading from 1.0.0

Run the new installer over the old installation (a running dashboard is closed; add `/CLOSEAPPLICATIONS` when
silent). The database is migrated on first start; projects, history, settings and profiles are kept.
The migration is one-way: to go back to 1.0.0, restore a backup taken before upgrading (`testforge backup`).

## Checking an installation

`tests\windows\Acceptance.ps1` runs the install, upgrade and uninstall checks; see
[CROSS_PLATFORM_VALIDATION.md](../development/CROSS_PLATFORM_VALIDATION.md).

## Linux

See [LINUX_INSTALLATION.md](LINUX_INSTALLATION.md).
