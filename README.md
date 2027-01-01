# TestForge

**English** · [繁體中文](README.zh-TW.md)

An offline-first, local platform that discovers, runs, analyzes and reports the automated tests of your projects,
and builds, packages and deploys them with local pipelines. No cloud service, account or telemetry.
Dashboard and CLI in one executable; the dashboard is available in English and Traditional Chinese.

![Overview](docs/screenshots/overview.png)

## Supported

| Area | Supported |
| --- | --- |
| .NET | xUnit, NUnit, MSTest (`dotnet test`, TRX), line, branch and class coverage |
| Python | pytest, unittest, Coverage.py (including class coverage) |
| JavaScript / TypeScript | Vitest, Jest (with coverage), existing Playwright Test suites |
| API | HTTP/REST suites with assertions and JSON schema, Postman import, OpenAPI as a starting point |
| Browser | Saved Playwright workflows (Chromium; Firefox and WebKit selectable) |
| Messaging | RabbitMQ, Redis Streams and Kafka publish/consume tests |
| Simulation | HTTP mock dependencies; disposable SQLite, PostgreSQL and SQL Server databases (the last two need Docker) |
| CI/CD | YAML pipelines with a graphical designer, git/file/schedule/webhook triggers, artifacts, local deployments |
| Analysis | Regression comparison, flaky detection, failure grouping, quality gates |
| Reports | HTML, JSON, JUnit XML, CSV |
| Platforms | Windows x64 and Linux x64 ([what was verified](docs/releases/RELEASE_1.1.0_ACCEPTANCE_REPORT.md)) |

Only the tools a project actually uses need to be installed. See [known limitations](docs/guides/KNOWN_LIMITATIONS.md).

## Quick start

Install with `TestForge-Setup-1.1.0.exe` ([Windows](docs/guides/INSTALLATION.md), [Linux](docs/guides/LINUX_INSTALLATION.md)),
start **TestForge** and add a project folder. Or from a terminal:

```
testforge project scan C:\code\my-app
testforge test run my-app --all --trust
testforge serve --open
```

`--trust` is required once: running tests executes the project's code. Read [SECURITY.md](SECURITY.md).
The dashboard asks for a token; `testforge open` signs you in, or paste the output of `testforge token`.
The language switch is at the top of the side menu.

## Building from source

Needs the .NET SDK 10 or later, Node.js 22+, and Python 3.9+ with `pytest` and `coverage` for the tests.

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1      # self-contained app in artifacts\publish
powershell -ExecutionPolicy Bypass -File scripts\package.ps1    # installer and portable zip
bash scripts/linux/package.sh                                   # on Linux: tar.gz, .deb, AppImage
```

See [Build and package](docs/guides/BUILD_AND_PACKAGE_GUIDE.md) for the tests and what they need.

## Documentation

| | |
| --- | --- |
| Using it | [User guide](docs/guides/USER_GUIDE.md) · [CLI](docs/guides/CLI_GUIDE.md) · [Troubleshooting](docs/guides/TROUBLESHOOTING.md) |
| Local CI/CD | [Guide](docs/guides/LOCAL_CICD_GUIDE.md) · [YAML reference](docs/guides/PIPELINE_YAML_REFERENCE.md) · [Designer](docs/guides/PIPELINE_DESIGNER_GUIDE.md) · [Git](docs/guides/GIT_INTEGRATION.md) · [Deployment](docs/guides/DEPLOYMENT_GUIDE.md) |
| Test environments | [Message queues](docs/guides/MESSAGE_QUEUE_ADAPTERS.md) · [Databases](docs/guides/DATABASE_TEST_ENVIRONMENTS.md) |
| Security | [Policy](SECURITY.md) · [Local authentication](docs/guides/SECURITY_AND_LOCAL_AUTH.md) |
| Developing | [Architecture](docs/development/ARCHITECTURE.md) · [Adapters](docs/development/ADAPTER_DEVELOPMENT.md) · [Database](docs/development/DATABASE_SCHEMA.md) · [Code signing](docs/development/CODE_SIGNING.md) |
| Releases | [Changelog](CHANGELOG.md) · [1.1.0 notes](docs/releases/RELEASE_1.1.0_NOTES.md) · [1.1.0 acceptance](docs/releases/RELEASE_1.1.0_ACCEPTANCE_REPORT.md) |
