# Pipeline YAML reference

```yaml
name: build and release
version: 1                       # schema version, only 1
releaseVersion: "1.4.{{number}}"  # {{number}} is the run number
workspace: copy                  # copy (default) or commit
parameters:
  - { name: publish, default: "no", required: false, description: publish packages }
env: { CONFIG: Release }
profile: staging                 # environment profile: its variables and secrets reach every job
triggers:
  manual: true
  commit: { branches: ["main"] }
  branch: { branches: [] }       # a new branch
  push:   { branches: [] }       # a remote-tracking branch moved (push or fetch)
  files:  { paths: ["src/**/*.cs"], debounceSeconds: 5 }
  schedule:
    - { cron: "0 2 * * *" }
    - { everyMinutes: 60 }
  webhook: false
concurrency: { maxParallelJobs: 4 }
stages:
  - name: build
    parallel: false              # true: the stage's jobs run side by side
    jobs:
      - name: compile
        type: dotnet
        action: publish
        project: src/App/App.csproj
        configuration: "{{env.CONFIG}}"
        artifacts:
          - { path: "publish/app", name: app, type: build }
  - name: verify
    dependsOn: [build]           # absent: after the previous stage; []: starts immediately
    jobs:
      - { name: tests, type: test, category: unit }
      - name: gate
        type: quality
        needs: [tests]
        gate: { maxFailedTests: 0, minLineCoverage: 70, noNewFailures: true }
```

## Job fields

| Field | Meaning |
| --- | --- |
| `type` | `command`, `test`, `dotnet`, `python`, `node`, `quality`, `deploy`, `artifact` |
| `needs` | Other jobs: `name` in the same stage, or `stage/name` |
| `if` | Condition, see below |
| `env`, `workingDirectory` | Variables; directory inside the workspace |
| `timeoutSeconds`, `maxMemoryMb` | Limits for the job's process tree |
| `retry` (0-10), `continueOnError` | Every attempt is kept in the log |
| `artifacts` | `path` (file, directory or pattern inside the workspace), `name`, `type` |
| `command`, `shell` | `command` jobs; `auto`, `powershell`, `pwsh`, `bash` |
| `category`, `categories`, `mode` | `test` jobs; mode `all`, `failed`, `regression` |
| `action` | `dotnet`: restore, build, publish, pack. `python`: install, wheel. `node`: install, build, test, pack, run |
| `project`, `configuration`, `runtime`, `selfContained`, `args` | Build options |
| `gate` | `quality` jobs: `maxFailedTests`, `minLineCoverage`, `minBranchCoverage`, `noNewFailures` |
| `target`, `artifact` | `deploy` jobs: deployment configuration name and artifact name from this run |

## Conditions

`success()`, `failure()`, `always()`, `==`, `!=`, `!`, `&&`, `||`, parentheses, `branch`, `params.x`, `env.X` and
`'quoted text'`. Nothing is executed. Without a status function, a job is skipped when something it depends on failed.

## Variables

`{{NAME}}` is replaced in `workingDirectory`, `env` values, `args`, `project` and `target`; an unknown name is an error.
Jobs also receive `TESTFORGE_PIPELINE`, `TESTFORGE_BUILD_NUMBER`, `TESTFORGE_VERSION`, `TESTFORGE_COMMIT`,
`TESTFORGE_BRANCH` and `TESTFORGE_WORKSPACE` as environment variables. Commands are not expanded: read variables
through the shell.

## Limits

500 KB, 50 stages, 200 jobs. Dependency cycles, unknown references and unknown fields of conditions are rejected before saving.
