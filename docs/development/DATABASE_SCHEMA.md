# Database

SQLite at `<data>/testforge.db`, WAL mode, migrated automatically at start (`src/TestForge.Infrastructure/Migrations`).
Timestamps are stored as UTC ticks. Large artifacts are files under `<data>/artifacts/<execution>`; logs under `<data>/logs`.

| Table | Contents |
| --- | --- |
| Projects | Name, path, trust, scan result (JSON), settings including quality gate policy (JSON) |
| TestCases | Inventory: key, framework, target, category and why, critical flag, source location, last result |
| TestExecutions | Request, state, fingerprint, environment, counts, coverage totals, gate result (JSON), warnings |
| TestExecutionItems | One per test per execution: status, timings, error, stack, output, retry count, flaky |
| TestAttempts | Every attempt of an item |
| CoverageResults | Per file per execution |
| ExecutionArtifacts | Relative path and size of each artifact |
| EnvironmentProfiles | Variables, allowed hosts, encrypted secrets |
| ApiSuites, Workflows | Saved definitions (JSON) |
| AppSettings | Parallelism, retention, flaky window |

Add a migration after changing entities:

```
dotnet tool restore
dotnet ef migrations add <Name> -p src/TestForge.Infrastructure -s src/TestForge.Infrastructure
```

## Migration `Release101` (1.0.1)

- `TestExecutions.Pinned`
- `AppSettings.RecordRetentionDays` (0), `KeepLatestPerProject` (5), `DefaultMaxMemoryMb` (null), `MinFreeSpaceMb` (500)
- `CleanupRuns`: when, trigger, counts, bytes and details of each cleanup

## Added in 1.1.0 (migration `Release110`)

`Pipelines`, `PipelineExecutions`, `JobExecutions`, `PipelineArtifacts`, `PipelineTriggers`,
`DeploymentConfigurations`, `DeploymentExecutions`; settings `MaxParallelPipelines` (2) and `MaxParallelJobs` (4);
class coverage on `CoverageResults`. Existing 1.0.x data is kept.
