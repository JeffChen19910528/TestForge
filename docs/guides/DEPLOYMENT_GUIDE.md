# Deployment

Deployment is opt-in: nothing is deployed until you create a configuration (**Deployments → New deployment**) and
deploy an artifact, or add a `deploy` job.

| Target | Settings | Needs |
| --- | --- | --- |
| directory | `path` | - |
| iis | `path`, `appPool` | Windows, IIS, administrator |
| windows-service | `path`, `serviceName`, `executable` | Windows, administrator |
| systemd | `path`, `serviceName`, `executable`, `scope` (user or system) | Linux with systemd |
| docker | `image`, `containerName`, `ports`, `dockerfile` | Docker |

Optional for all: `healthUrl`, `healthTimeoutSeconds`, `rollback` (`false` disables).

A deployment verifies the artifact's SHA-256, runs a pre-check, replaces the release, runs the health check and, if
it fails, restores the previous release. A non-empty directory or a container that this configuration did not create
is never replaced. Paths may not overlap a project's source, TestForge's data or your profile folder.

**Production** configurations require typing their name to confirm (CLI: `--confirm <name>`), unless you explicitly
enable unattended deployment. Secrets come from an environment profile and are masked in logs; they are not written
into systemd unit files.

What was actually exercised is listed in the [acceptance report](../releases/RELEASE_1.1.0_ACCEPTANCE_REPORT.md).
IIS and Windows Service deployments need an administrator and were **not** verified on a real system.
