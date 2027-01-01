# Changelog

## 1.1.0

- Local CI/CD: YAML pipelines, graphical designer, triggers, persistent runner, artifacts, deployments, analytics.
- API token authentication (`testforge open`, `testforge token`).
- Class coverage (.NET, Python); Redis Streams and Kafka; disposable PostgreSQL and SQL Server.
- Dashboard in English and Traditional Chinese; README in both languages; documentation moved under `docs/`.
- Linux `.deb` and AppImage packages.
- Fixed: tool diagnostics could take over 30 seconds after a reboot (tools and browsers are now reported separately).
- Fixed: Kafka brokers on `127.0.0.1` could be unreachable on Windows.

## 1.0.1

Added: Linux x64 package; signing modes (Development, Internal, Production); RabbitMQ message tests; HTTP mock
dependencies and disposable SQLite databases; cleanup with preview, log and pinned runs; memory limits on Linux and
reporting of over-limit runs; step editor for browser workflows; disk-space checks; `cleanup`, `pin` and `unpin` commands.

Changed: the memory limit now applies to resident memory of the process tree and is named in the result; test process
trees run in their own process group on Linux; cancelled queued runs no longer wait for a free slot; on Linux other
local users are refused and `python` falls back to `python3`.

Fixed: file names were compared case-insensitively on Linux; free space was read from the wrong drive on Linux;
passwords inside URLs were not masked; terminating the CLI could leave test processes running.

Database: new columns and the `CleanupRuns` table (migrated automatically; one-way).

## 1.0.0

First release: project and test discovery; xUnit, NUnit, MSTest, pytest, unittest, Vitest, Jest and Playwright
adapters; API suites and browser workflows; coverage; regression, flaky and failure analysis; quality gates;
HTML/JSON/XML/CSV reports; dashboard; CLI; per-user Windows installer.
