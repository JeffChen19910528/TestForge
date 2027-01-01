# Command line

```
testforge serve [--port 5180] [--open]
testforge project scan <path> | list | trust <project> | remove <project>
testforge test discover <project>
testforge test run <project> [--all | --type <category>... | --failed | --regression | --test <key>...] [--trust]
testforge coverage <project>
testforge report <execution-id> [--format html|json|xml|csv] [--output <file>]
testforge history <project>
testforge doctor
testforge browsers install [chromium|firefox|webkit]
testforge backup <file.zip> | restore <file.zip>
testforge --version
```

`<project>` is a registered name, path or id. `--type` takes unit, component, service, api, integration or e2e and may
be repeated. `--test` takes a test key as printed by `test discover`.

## Housekeeping

```
testforge pin <execution-id>          testforge unpin <execution-id>
testforge cleanup                     # shows what would be removed
testforge cleanup --apply             # removes it
```

## Exit codes of `test run`

| Code | Meaning |
| --- | --- |
| 0 | Everything that ran passed and the gate did not fail |
| 1 | Tests failed |
| 2 | No test failed but the quality gate failed |
| 3 | Infrastructure error, timeout, or nothing was executed |
| 4 | Usage error |
| 5 | Cancelled (Ctrl+C) |

Example for a build script:

```
testforge project scan .
testforge test run . --all --trust
```

A gate that is *NotEvaluated* (for example a coverage threshold with no coverage) exits 0 if all tests passed.
Check the printed gate rules if coverage is mandatory.

## Pipelines, deployment and sign-in (1.1.0)

```
testforge open [--port 5180]                   sign in to a running dashboard
testforge token [--rotate]                     show or replace the API token
testforge pipeline list | validate <file> | import <project> <file> | export <pipeline> [--output <file>]
testforge pipeline run <pipeline> [--param name=value]... | history <pipeline> | cancel <run-id>
testforge pipeline check <pipeline>            evaluate triggers now
testforge pipeline hooks <pipeline> status|install|remove
testforge deploy <deployment-id> <artifact-id> [--confirm <name>]
```

`--data <directory>` selects the data directory for any command.
