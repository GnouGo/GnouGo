# Compiling a TaskPlan

`TaskPlanCompiler` resolves typed tasks, scopes, inputs and outputs into a validated planning graph. `PlanningGraphCompiler` lowers that graph to executable YAML. The planner, approval verifier and direct compiler callers share this lowering.

Pure copies, projections, predicates, lookups, arithmetic and object assembly use deterministic expressions. The compiler can combine private intermediates while retaining ordered checks and observable failure locations. It keeps shared values, guards, execution boundaries and cleanup timing observable. Explicit groups compile to isolated workflow calls unless their behavior is provably safe to inline.

An extraction with compatible types takes the deterministic path. A contract requiring adaptation can produce `mapping.dynamic`. Explicit per-item extraction preserves order and resource limits. A bounded interpretation can use `llm.call`. Adaptive tool selection uses the authorized `agent.run` capability with its declared workspace, budget and verification contract.

Approval recompiles and checks the graph, YAML and original catalog bindings before execution. See [runtime mappings](runtime-mappings.md) and [workspace contracts](workspace-contracts.md).
