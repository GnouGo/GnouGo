# Workflow planning

Agent.Server and the workflow runtime inject the same `IWorkflowPlanner` implementation, `HybridWorkflowPlanner`. A planning session owns one semantic `TaskPlan`. Small requests can proceed directly to global review. Larger requests add scoped contributions and checkpoints to the same plan.

| Owner | Responsibility |
| --- | --- |
| Flow.Core | Session contracts and the workflow runtime |
| Flow.Planning | Progressive construction, contract validation, scoped repair, business review and deterministic compilation |
| Flow.Integrations and Agent.Server | Tenant-owned persistence, model and capability access, approvals and execution |
| Qualification harness | Independent, scenario-specific checks on observed execution and deliverables |

## From request to execution

1. Capture the original request, interfaces, tenant and budget. Index large sources in pages. Questions and answers retain their original scope.
2. Select an outstanding business responsibility. Resolve authorized capability contracts as needed. Draft typed tasks in their owning scope. Reuse earlier producers through exact bindings.
3. Validate each contribution before accepting its checkpoint. Review completed business blocks and repair diagnosed defects within their permitted paths. Global review checks every obligation, including outputs, effects and failure cleanup.
4. Compile the accepted plan and validate the resulting workflow. Approval binds the exact artifact and reviewed requirements. Execution enforces permissions, tenant isolation, workspace confinement and resource limits.

Recovery uses the encrypted session, original issued requests, receipts and reservations. Uncertain effects require reconciliation. A model call, compiler pass, business review and verified deliverable are separate observations.

See [construction and recovery](incremental-taskplan-construction.md), [workflow lowering](compact-workflow-bindings.md), [runtime mapping](runtime-mappings.md) and [qualification](../tests/GnOuGo.Agent.Planning.Benchmark/README.md).
