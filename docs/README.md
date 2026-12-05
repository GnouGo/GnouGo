# Documentation

Start with the guides below for current architecture, behavior and configuration.
Component-specific setup, APIs and validation commands live in the corresponding
[`src`](../src/) and [`tests`](../tests/) READMEs.

## Current guides

| Topic | Guide |
| --- | --- |
| Planning, compilation, approval and compatibility | [Workflow planning](workflow-planning-v9.md) |
| Business requirements and clarification | [Planning clarification](planning-clarification.md) |
| Deterministic workflow compilation | [Compact workflow bindings](compact-workflow-bindings.md) |
| Extraction, mapping budgets and recovery | [Runtime mappings](runtime-mappings.md) |
| Runtime primitives and migration | [Flow runtime primitives](flow-runtime-primitives.md) and [numeric compilation](numeric-compilation.md) |
| Workspace ownership and operation contracts | [Workspace contracts](workspace-contracts.md) |
| Permissions and workflow visualization | [Agent permissions and animation](agent-permissions-and-animation.md) |
| GitHub operations and approvals | [GitHub MCP workflow execution](github-mcp-workflow-execution.md) |
| Protocol diagnostics and trace retention | [LLM protocol and traces](llm-protocol-and-traces.md) |
| Execution budgets and uncertain outcomes | [Agent budget interruptions](agent-budget-interruptions.md) |

Follow the repository [contribution instructions](../AGENTS.md) and their linked
skills when changing these components.

## Qualification evidence

[Recorded evidence](evidence/) identifies the source revision, run conditions and observed results. The [benchmark guide](../tests/GnOuGo.Agent.Planning.Benchmark/README.md) describes the current runner and its independent oracles.
