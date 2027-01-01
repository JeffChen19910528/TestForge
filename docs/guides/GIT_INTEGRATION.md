# Git integration and triggers

Triggers are evaluated while `testforge serve` runs, by polling the repository, files and schedules. They only act
for enabled pipelines of trusted projects. The first look records the current state without starting a run.

| Trigger | Starts when |
| --- | --- |
| commit | a local branch moved |
| branch | a new local branch appeared |
| push | a remote-tracking branch moved (after your push or fetch; TestForge never contacts the remote) |
| files | matching files changed and then stayed quiet for `debounceSeconds` |
| schedule | a cron time or interval passed; missed times are made up once |
| webhook | `POST /api/hooks/{pipeline}` with header `X-TestForge-Webhook` and `X-TestForge: 1` |

`workspace: commit` builds a clean checkout of the triggering commit.

## Git hooks (optional)

*Triggers → Install hooks*, or `testforge pipeline hooks <pipeline> install`. Hooks only make TestForge look at once;
polling works without them. An existing hook is renamed to `<name>.testforge-original`, still runs first, and is put
back on removal. A hooks folder outside the project is left alone.
