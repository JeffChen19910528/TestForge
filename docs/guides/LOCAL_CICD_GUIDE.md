# Local CI/CD

A pipeline belongs to a registered project and is a YAML document of stages and jobs. It runs on this computer,
with your user account, in a copy of the project (or a clean checkout of a commit). **It is not a sandbox**: only
trusted projects run.

## First pipeline

1. Register the project and mark it trusted.
2. **Pipelines → New pipeline**, build it in the designer or paste YAML, **Validate**, **Save**.
3. **Run**. The run page shows every job, its log, test results and artifacts.

From a terminal:

```
testforge pipeline validate build.yml
testforge pipeline import my-app build.yml
testforge pipeline run <pipeline> --param publish=yes
```

## Runs

States: Queued, Starting, Running, Passed, Failed, Cancelled, TimedOut, InfrastructureError, Skipped, Interrupted.
A run that was in progress when TestForge stopped or crashed becomes **Interrupted**; it is never reported as passed.
Queued runs are picked up again at the next start. `pipeline run` executes in the terminal; triggered runs are executed
by a running `testforge serve`.

Limits (Settings): parallel pipeline runs (2), parallel jobs per run (4), parallel test executions, memory per test
process tree and minimum free disk space.

## Further reading

[YAML reference](PIPELINE_YAML_REFERENCE.md) · [Designer](PIPELINE_DESIGNER_GUIDE.md) · [Git and triggers](GIT_INTEGRATION.md) ·
[Build and package](BUILD_AND_PACKAGE_GUIDE.md) · [Deployment](DEPLOYMENT_GUIDE.md)
