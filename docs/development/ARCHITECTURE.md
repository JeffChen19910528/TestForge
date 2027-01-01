# Architecture

```
React dashboard ──HTTP──► TestForge.Api ─┐
                                         ├─► Application ─► Discovery / Analysis / Reporting
TestForge.Cli (testforge.exe) ───────────┘        │
                                                  ├─► Adapters.Abstractions ◄── DotNet, Python, JavaScript, Api, Playwright
                          Infrastructure (SQLite) ┘                     ▲
                                                           Execution (process runner)
```

| Project | Responsibility |
| --- | --- |
| Domain | Entities and enums. No dependencies. |
| Adapters.Abstractions | `ITestAdapter`, `IProcessRunner`, normalized result, coverage parsers, classifier, host policy |
| Adapters.* | Everything framework-specific: static discovery, invocation, report parsing |
| Execution | Process runner: timeouts, cancellation, output limits, environment scrubbing, Windows job objects |
| Discovery | Read-only project scan |
| Analysis | Regression, quality gate, flakiness, failure grouping (all deterministic) |
| Reporting | HTML, JSON, JUnit XML, CSV |
| Application | Project and execution services, queue, secret masking, storage interfaces |
| Infrastructure | EF Core/SQLite, migrations, secret protection, backup |
| Api | HTTP endpoints, security middleware, composition root |
| Cli | Command line; also hosts the server, so there is one executable |

## An execution

1. Rescan, so the inventory matches the source.
2. Plan: one unit of work per *target* (framework + project file or directory), with a test selection for partial modes; ordered by category.
3. Run targets (sequentially unless configured), each with its own output directory. Then retry failures.
4. Persist items and attempts, mask secrets, merge coverage, compare with the baseline, evaluate the gate.

A per-project lock file serializes runs across the server and CLI. A crash leaves a run "Running"; the next start marks it Faulted.

## Decisions

- **Static discovery.** Listing tests natively means building or importing project code, which discovery must not do. Contract tests require static keys to equal executed keys on the example projects.
- **.NET runs in a copy** of the project root, so `bin/` and `obj/` never appear in your source tree.
- **pytest and unittest report through small scripts** shipped in the adapter, for exact node ids and output capture.
- **Configuration and gate results are JSON columns** rather than separate tables.
- **Polling, not push**, for live status and logs.

## Added in 1.0.1

- `TestForge.Simulation`: mock HTTP servers and disposable SQLite databases (`Sandbox`), shared by the API,
  workflow and message adapters.
- `TestForge.Adapters.Messaging`: the `mq` adapter. `IMessageBroker` is the seam for other brokers.
- `CleanupService` (Application) plans and applies removal of data; `DiskErrors` classifies full-disk failures.
- `ProcessRunner` samples the memory of each process tree (job object on Windows, process group on Linux).
- `scripts/signing` and `scripts/package.ps1` implement the signing modes; `scripts/linux` the Linux package.

## Pipelines (1.1.0)

`TestForge.Pipelines` orchestrates CI/CD above the test engine: `PipelineParser` (definition and graph),
`PipelineService` (save, queue, cancel, recover), `PipelineQueue` → `PipelineRunner` → `JobRunner`, `ArtifactStore`,
`DeploymentService`, `TriggerService` and `GitHooks`. A `test` job calls `ExecutionService`; the test engine knows
nothing about pipelines. `TestForge.Api/Auth.cs` holds local authentication. The dashboard's translations are in
`frontend/src/i18n` (keys are the English text).
