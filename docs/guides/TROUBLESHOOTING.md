# Troubleshooting

Start with `testforge doctor` and the execution's **Log** tab.

| Symptom | Cause and fix |
| --- | --- |
| "Cannot listen on http://localhost:5180" | Already running, or the port is taken: `testforge serve --port 5200` |
| "... not found on PATH" | Install the tool, then restart TestForge so it sees the new PATH |
| "node_modules is missing" / "is not installed in" | `npm install` in the project |
| .NET build errors only under TestForge | The project references files outside the registered folder. Register the solution root |
| .NET coverage unavailable | Add the `coverlet.collector` package to the test project |
| Python coverage unavailable | `python -m pip install coverage` into the interpreter TestForge uses |
| Wrong Python used | Set the interpreter in project settings, or create `.venv` in the project |
| "browser runtime is not installed" | `testforge browsers install chromium` |
| "already answering before the service was started" | Something else uses the service port; stop it |
| "Host '...' is external" | Add it to the environment profile's allowed hosts |
| "secret cannot be decrypted" | Restored under another user or machine: re-enter the secret |
| Timed out | Raise the timeout in project settings |
| Execution "Faulted: TestForge stopped while pending" | The application closed mid-run; run again |
| Database will not open after a crash or disk-full | Restore a backup: `testforge restore <zip>` |

**"Not enough disk space"** — free space or run `testforge cleanup --apply`. The threshold is in Settings > General.

**"exceeded the memory limit"** — the test processes used more than allowed; raise the project's limit if expected.

**"The message broker is not reachable"** — start RabbitMQ or correct `broker.url`.

**Mock answers 501** — no route matches the method and exact path.

**Linux: browsers fail to start** — install system libraries once: `sudo npx playwright install-deps`.

**Linux: "Only the user who started TestForge may use it"** — open the dashboard from the same account.

**WSL: the wrong Node or Python is used** — WSL adds the Windows PATH; set `appendWindowsPath=false` under
`[interop]` in `/etc/wsl.conf`.
