# Writing an adapter

1. Implement `ITestAdapter` (`src/TestForge.Adapters.Abstractions/Contracts.cs`):
   - `Framework`: unique name.
   - `DiscoverAsync`: read source only. Return stable `Key`s.
   - `RunAsync`: invoke the framework through `context.Processes` (use `context.Spec(...)` to get timeout, memory limit,
     environment and logging), write reports to `context.OutputDirectory` and scratch files to `context.WorkDirectory`.
2. Register it in `src/TestForge.Api/Composition.cs`.
3. Teach `ProjectScanner` to emit a `TestTarget` with that framework name.
4. Add an example project and a contract test in `tests/TestForge.ContractTests`.

Rules:

- Keys from `RunAsync` must equal keys from `DiscoverAsync`, and `context.Selection` (keys) must be honoured.
- Read the framework's structured report; never decide success from the exit code alone. Set `InfrastructureError` when the target could not run.
- `Coverage = null` means not measured. Never return an empty-but-zero report to mean that.
- Do not write inside `context.ProjectRoot`, and do not run shell strings; pass an argument list.
- Parameterised cases share a key (`Results.Aggregate`).
