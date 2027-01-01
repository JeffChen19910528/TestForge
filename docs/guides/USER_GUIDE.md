# User guide

## Add a project

**Projects > Add project**, enter the folder. Scanning only reads files. The **Discovery** tab lists languages,
test targets, dependencies, API specifications and anything missing. Removing a project deletes TestForge's records,
never your files.

## Trust and run

The first run asks you to trust the project, because tests and builds execute its code.

- **Run all**, **Run category**, **Run failed** (tests whose last result failed), **Run regression** (everything, compared with the previous run).
- In **Test explorer**, select tests and **Run selected**.

A run shows a live log and can be cancelled; the process tree is terminated.

![Execution results](../screenshots/execution-results.png)

## Test explorer and categories

![Test explorer](../screenshots/test-explorer.png)

Categories come from, in order: tags in the code (`[Trait("Category", …)]`, `[Category]`, `[TestCategory]`,
`pytest.mark`, `@tag` in JavaScript titles), folder names such as `integration/`, the words *unit*, *integration* or
*e2e* in file or class names, then the framework default. Change one in the table to fix it; manual choices are kept.
Mark a test **Critical** in its detail panel to have the quality gate treat its failure specially.

Tests are found by reading source, so generated tests appear only after a run. Rows of a parameterised test are one test.

## Results

| Status | Meaning |
| --- | --- |
| Failed | The test ran and an assertion or exception failed it |
| TimedOut | The time limit ended the process |
| InfrastructureError | It could not be run: build failure, missing tool, collection error, unreachable service |
| NotRun | Selected, but no result was produced |
| Cancelled / Skipped / Passed | As named |

With retries enabled, a test that passes on a later attempt is shown as passed **and flaky**, keeps the first error,
records every attempt, and turns the quality gate to Warning.

## Coverage

![Coverage](../screenshots/coverage.png)

"Unavailable" means nothing measured it; it is not 0%. The dashboard uses full runs only (*all* or *regression*),
because partial runs cover less by construction.

## Quality gate and regression

Set thresholds under the project's **Settings**. Result: *Passed*, *Warning*, *Failed*, or *NotEvaluated* when a
required measurement or baseline is missing. Each run is compared with the latest earlier run of the same
configuration; otherwise with the latest run, with a stated limitation. Any two runs can be compared under **Executions**.

## API tests

Create a suite on the **API tests** tab (form or JSON), import a Postman v2 collection, generate one from an OpenAPI
file, or keep `*.testforge-api.json` files in the project (see `examples/api-service`).

![API editor](../screenshots/api-editor.png)

- `expect`: `status`, `headers` (contains), `bodyContains`, `json` (`path`, `value`, `op` = equals/contains/exists/absent), `schema`, `maxMs`.
- `extract` stores a response value for later requests: `{"token": "$.token"}` then `Bearer {{token}}`.
- `service` (`command`, `args`, `readyUrl`) starts the application under test and stops it afterwards.
- A status of 400 or higher fails a request that declares no expected status.

## Browser workflows

On **Browser workflows**, or in `*.testforge-workflow.json` files. Settings: `browser`, `viewportWidth`,
`viewportHeight`, `deviceScaleFactor`, `navigationTimeoutMs`, `actionTimeoutMs`, `failOnConsoleError`, `service`.
Steps: goto, click, fill, check, uncheck, select, press, expectText, expectVisible, expectHidden, expectValue,
expectUrl, expectTitle, screenshot. Failures save a screenshot, a Playwright trace and the console/network log.

## Environment profiles

**Settings > Environment profiles** holds variables (`{{name}}`, also passed to test processes as environment
variables), secrets, allowed external hosts and a *production* flag. Choose one in the project's settings.
API and browser tests reach only loopback and allowed hosts; a production profile permits only GET, HEAD and OPTIONS.
These limits do not sandbox native test code (see [SECURITY.md](../../SECURITY.md)).

Workflows are edited step by step (add, change, reorder, delete) or as JSON.

## Message tests (RabbitMQ)

Put a `*.testforge-mq.json` file in the project (see `examples/mq-orders`):

```json
{ "broker": { "url": "amqp://guest:guest@127.0.0.1:5672/" },
  "tests": [ { "name": "delivers", "queues": ["q-{{runId}}"],
      "publish": { "routingKey": "q-{{runId}}", "body": { "id": 1 } },
      "expect": { "queue": "q-{{runId}}", "json": [ { "path": "$.id", "value": 1 } ] } } ] }
```

`queues` are created if missing and only those are deleted afterwards. `bindings` bind them to exchanges.
`expect` supports `json`, `bodyContains`, `headers`, `none`, `timeoutMs`, `mockCalls` and `database`.
`{{runId}}` is unique per run; a `service` started by the suite receives it as `TESTFORGE_RUN_ID`.
A local broker: `docker run -d -p 127.0.0.1:5672:5672 rabbitmq:3.13-alpine`.

## Simulated dependencies and disposable databases

API, workflow and message suites accept `mocks` and `database` blocks (see `examples/mock-service`):

- `mocks[]`: `name`, `env` (variable that gives your service the URL), `variable`, `offline: true` to refuse
  connections, and `routes[]` with `method`, `path`, `status`, `body`, `headers`, `delayMs`, `times`,
  `fault` (`reset` or `hang`). Paths match exactly. Calls can be asserted with `expect.mockCalls`.
- `database`: a new SQLite file per suite with `schema`/`schemaFile`, `seed`/`seedFile`, `reset` (`suite` or `test`),
  handed to your service through `env`. Assert with `expect.database`. It is deleted afterwards.

## Resource limits and cleanup

- **Settings > General**: parallel runs, default memory limit, minimum free disk space, retention.
  A project can set its own memory limit. The limit covers the test processes, not TestForge; the peak is shown under
  *Environment & artifacts*.
- **Settings > Data cleanup**: preview what would be removed, delete it, and read the log. Cleanup also runs when
  the server starts. Record removal is off until you set a number of days. Pinned runs (switch in *Executions*),
  the newest runs of each project and their comparison baselines are kept.

## 1.1.0: sign-in, language, pipelines

The dashboard asks for a token: run `testforge open`, or paste the output of `testforge token`
([details](SECURITY_AND_LOCAL_AUTH.md)). Choose English or 繁體中文 at the top of the side menu; the first visit
follows the browser's language. Messages produced by the server and by test tools stay in English.
For pipelines and deployments see the [local CI/CD guide](LOCAL_CICD_GUIDE.md).
