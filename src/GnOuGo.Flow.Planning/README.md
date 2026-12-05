# GnOuGo.Flow.Planning

A provider-neutral .NET package for progressive TaskPlan construction, semantic validation, scoped repair, review and workflow compilation.

- Inject `HybridWorkflowPlanner` as `IWorkflowPlanner`. Supply an `IPlanningRuntime` for authorized capability discovery, model calls, checkpoint persistence and runtime validation.
- Advance a tenant-owned `PlanningSession` with its expected revision. Persist the returned state. Waiting sessions require the corresponding answer, review or recovery command.
- For an existing typed plan, call `TaskPlanCompiler.Compile(plan, catalog)`. Inspect diagnostics before passing the graph to `PlanningGraphCompiler.Compile(graph, catalog, name)`.
- The host binds approval to the reviewed artifact and enforces execution permissions. The planner never executes business tools while generating the plan.

See [architecture](../../docs/workflow-planning-v9.md), [construction](../../docs/incremental-taskplan-construction.md) and [compiler behavior](../../docs/compact-workflow-bindings.md).

## Validation

```sh
dotnet test tests/GnOuGo.Flow.Planning.Tests -warnaserror
dotnet pack src/GnOuGo.Flow.Planning -c Release -warnaserror
```
