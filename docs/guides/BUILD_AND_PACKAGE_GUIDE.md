# Build and package

## Projects you test (pipeline jobs)

`dotnet` (restore, build, publish, pack), `python` (install, wheel) and `node` (install, build, test, pack, run) jobs
call the tools installed on this computer. Files listed under `artifacts` are collected with size, SHA-256, version,
platform and a manifest. A directory becomes a zip. Retention follows *Settings*; pinned runs and artifacts that a
deployment references are kept.

## TestForge itself

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1      # artifacts\publish\win-x64
powershell -ExecutionPolicy Bypass -File scripts\package.ps1    # installer and portable zip
APPIMAGETOOL=/path/appimagetool bash scripts/linux/package.sh    # Linux: tar.gz, .deb, AppImage
```

A Linux format whose packaging tool is missing is skipped and reported.

## Tests

```
dotnet test tests/TestForge.UnitTests          # also IntegrationTests, ContractTests
npm test --prefix frontend
cd frontend && npx playwright test             # drives the published app: run build.ps1 first
```

Contract tests run real frameworks and services: `npm install` in the JavaScript examples, Python with `pytest` and
`coverage`, Playwright browsers, Docker, and brokers on loopback:

```
docker run -d -p 127.0.0.1:5672:5672 rabbitmq:3.13-alpine
docker run -d -p 127.0.0.1:6379:6379 redis:7-alpine
docker run -d -p 127.0.0.1:9092:9092 apache/kafka:3.9.0
```
