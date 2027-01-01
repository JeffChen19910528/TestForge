# Known limitations

**Not implemented**
- Class coverage.
- Brokers other than RabbitMQ; disposable SQL Server or PostgreSQL databases; non-HTTP mocks; mock matching on query or headers.
- A dedicated component-testing engine: component tests run through their native framework and are classified.
- Cancelling from the dashboard a run started by the CLI.
- Source location "navigation" shows an excerpt; it does not open an editor.
- AppImage or `.deb` packages (Linux ships as `tar.gz`).
- Signing with keys that cannot be exported to PFX (hardware token, cloud HSM).

**Behaviour to be aware of**
- Static discovery is heuristic. Unusual test declarations, generated tests and custom pytest collection rules appear only after a full run.
- Parameterised rows are reported as one test.
- Execution order applies to targets, not to individual tests within one.
- .NET: VSTest mode only (not Microsoft.Testing.Platform); the project root is copied for each test project, which is slow for very large trees.
- Vitest/Jest selection by name uses a regular expression; tests with identical full names in different files may run together (only selected results are reported).
- The host allow-list and production flag do not restrict native test code.
- No authentication on the local API; not for shared machines (Linux refuses other users, Windows does not).
- The published installer is an unsigned development build. The console window must stay open while the server runs.
- The memory limit is enforced by sampling resident memory every 200 ms, so a very fast spike can overshoot before
  the tree is terminated; shared pages are counted once per process. Windows additionally caps committed memory far
  above the limit.

**Not verified** — see the [acceptance report](../releases/ACCEPTANCE_REPORT_1.0.md).

## 1.1.0

- Pipelines run on this computer only; there are no remote agents. Not a sandbox.
- IIS and Windows Service deployment need an administrator and are not verified on a real system.
- Class coverage exists for .NET and Python only.
- Dashboard translation covers the interface; server messages, logs and reports are English. Documentation other than
  the README is English.
- Linux ARM64 is not verified. Linux validation was done in WSL2, not on physical hardware.
- Rewriting YAML from the designer drops comments.
