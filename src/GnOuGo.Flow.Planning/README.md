# GnOuGo.Flow.Planning

A [business contribution](../../docs/incremental-taskplan-construction.md#authoring-from-an-active-business-block) can select operations and supply a typed extension in one decision. The host checks offered contracts and the accepted checkpoint again, reconstructs the ordinary construction step and uses the existing compiler and review gates. Focused metadata requests and partial drafts remain available when information is missing.

A provider-neutral .NET package for progressive TaskPlan construction, semantic validation, scoped repair, review and workflow compilation.

- Inject `HybridWorkflowPlanner` as `IWorkflowPlanner`. Supply an `IPlanningRuntime` for authorized capability discovery, model calls, checkpoint persistence and runtime validation.
- Advance a tenant-owned `PlanningSession` with its expected revision. Persist the returned state. Waiting sessions require the corresponding answer, review or recovery command.
- For an existing typed plan, call `TaskPlanCompiler.Compile(plan, catalog)`. Inspect diagnostics before passing the graph to `PlanningGraphCompiler.Compile(graph, catalog, name)`.
- The host binds approval to the reviewed artifact and enforces execution permissions. The planner never executes business tools while generating the plan.

See [architecture](../../docs/workflow-planning-v9.md), [construction](../../docs/incremental-taskplan-construction.md) and [compiler behavior](../../docs/compact-workflow-bindings.md).

## Validation

Large construction requests can refer to an earlier identical ordered list of
accepted checkpoint items. Schema evidence can refer to the first identical
site instruction in a row group. Each address and its owning scope remain in the
request. During scoped business repair, outputs in a fallback branch identify
their enclosing compound condition and existing editable slots. The normal
repair authority still validates every submitted edit.

When implementation selection reopens a previously inspected producer page,
the planner compares its full contents with the current accepted interface.
A matching page offers its producers and ports under the usual scope and type
checks. A superseded page remains available as historical evidence.

An imported sequence can remain open while the planner submits its accepted
actions for business review. The planner cites the effects and values in their
own scope. This review covers the cited behavior. Later tasks can extend the
sequence, and public outputs still require their own bindings.

A separate loop can iterate an explicitly selected collection exported by a
closed control in the same scope and business block when an accepted transform
in the current implementation step already reads that exact port. The compiler
checks the collection type and the visibility of each binding in the loop.

Initial implementation selection can prioritize an indispensable effect whose
capability is still unknown. A focused discovery response can identify a
technical gap after examining complete provider directories and a possible
composition. It records the affected requirement and suspends the current
session for clarification. Business reviews and execution approvals still
apply to any proposed resolution.

```sh
dotnet test tests/GnOuGo.Flow.Planning.Tests -warnaserror
dotnet pack src/GnOuGo.Flow.Planning -c Release -warnaserror
```
