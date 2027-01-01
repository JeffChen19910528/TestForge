# Security

## The main risk

**Running tests runs the project's code with your user account.** Builds, fixtures, package scripts and `service`
commands can do anything you can. TestForge is not a sandbox. Only trust projects whose source you trust; use a
virtual machine for the rest. Trust is off until you grant it, and scanning never executes anything.

## What is enforced

- On Linux, connections made by another local user (other than root) are refused.
- Server listens on loopback only and has no option to do otherwise; requests with another `Host` are rejected (DNS rebinding); every change needs the `X-TestForge` header and no CORS is granted (cross-site requests).
- Processes: argument lists (no shell), executables resolved from PATH rather than the project folder, per-target timeout, output limit, optional memory limit, process-tree termination (job objects on Windows, process groups on Linux), no elevation.
- Environment variables whose names suggest credentials are not inherited by test processes.
- Profile secrets are encrypted (DPAPI; AES-GCM with an owner-only key file elsewhere), write-only in the API, and masked in stored results, logs, reports and text artifacts. Common credential patterns and passwords inside URLs are masked too.
- API and workflow tests reach only loopback and allow-listed hosts; production profiles are read-only.
- Artifacts download as attachments; HTML reports escape content and forbid scripts; CSV cells are protected against formula injection.
- No telemetry and no outbound traffic of TestForge's own.
- Mocks listen on loopback only. Mocks, disposable databases and message tests are refused while a production profile is selected; message brokers outside loopback must be in the profile's allowed hosts.
- A disposable database is always a new file in the run's scratch directory; there is no setting that points it at an existing one.
- Cleanup deletes only inside the data directory and never follows links or junctions.
- On Linux the data directory is created with mode 0700.

## Limits you should know

- **No user authentication.** Any program you run can call the local API, including starting runs of trusted projects.
  On **Windows, other accounts signed in to the same computer can too**. Do not run it on a shared host.
- TestForge is not a sandbox, and neither are mocks or disposable databases: test code can still reach real systems.
- Host and production rules apply to API, workflow and message tests only. Native test code and `service` commands can connect anywhere.
- Passwords written into suite files (for example a broker URL) are stored as you wrote them; use profile secrets.
- Masking is textual: encoded or transformed secrets, screenshots, Playwright traces and binary artifacts are not masked.
- A test process that starts its own session (Linux) escapes the process group and may survive; so do all test
  processes if TestForge is killed with `SIGKILL` on Linux.
- Backups include the key file (non-Windows). Protect them like the database.

Since 1.1.0 the API also requires a token; see [local authentication](docs/guides/SECURITY_AND_LOCAL_AUTH.md).
