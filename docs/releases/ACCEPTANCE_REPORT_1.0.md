# Acceptance report — TestForge 1.0.1 (2027-01-01)

The full report, generated from the result files by `scripts/release_report.py`, is
`artifacts/reports/RELEASE_1.0.1_ACCEPTANCE_REPORT.html` (and `.json`).
Environments and limits: [CROSS_PLATFORM_VALIDATION.md](../development/CROSS_PLATFORM_VALIDATION.md).

| Suite | Windows | Linux (WSL2) |
| --- | --- | --- |
| Unit | 59 passed | 59 passed |
| Integration (processes, database, HTTP API, CLI, browsers, resources, security) | 35 passed | 35 passed |
| Adapter contract | 11 passed | 11 passed |
| Frontend unit | 12 passed | 12 passed |
| Playwright E2E against the published application | 16 passed | 16 passed |
| Signing modes | 9 passed | — |
| Installer / package runtime | 11 passed | 50 passed (user), 55 passed (root) |

## Not verified

- Clean Windows machine or VM. Physical Linux or fresh Linux VM. ARM64 execution.
- Production signing with a real certificate; adding an Internal certificate to the trust stores.
- SmartScreen/Defender behaviour; operation with the network disconnected.
- Dashboard tree view, Postman upload and OpenAPI buttons, history filters and the remove button have no E2E test.
- .NET multi-targeted projects; MSTest.Sdk projects; Jest/Vitest with TypeScript or ESM transforms.

## Not implemented

Class coverage; brokers other than RabbitMQ; disposable SQL Server/PostgreSQL; non-HTTP mocks; AppImage/`.deb`;
signing with non-exportable keys; separate `ProjectConfigurations`, `QualityGate*` and `FrameworkAdapters` tables.

## Blocked by environment

No code signing certificate; Windows Sandbox unavailable and no administrator rights; no physical Linux or VM.

## 1.0.0 (previous release)

Its installer and portable zip are preserved unchanged in `artifacts/releases/1.0.0/`:

```
15E8B7014B07F870A8DC9C32570D781F005951099BF0569346BC76315B124914  TestForge-Setup-1.0.0.exe
FE4F62D92F7AC7F2D2010408C4AEAF01F2B0BBE27EC87B3F136F28602DEE30BB  TestForge-1.0.0-win-x64-portable.zip
```

The result files in test-results (not included in the repository) belong to 1.0.0.
