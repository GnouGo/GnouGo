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

## Adaptive incremental construction

An open block supplies the objective for a contribution. The coordinator can
offer a typed fragment together with the existing selection choices, focus on
a smaller set of authorized contracts, or retain the staged choices when
the complete envelope would exceed its ceiling. All three presentations
produce the same scoped extension and pass through the same candidate,
compiler, checkpoint and review logic. A single completed fragment still
requires global review, artifact-bound approval and execution checks.

A checkpoint makes current producer interfaces available to the next
decision. The host retains the complete declarations and verifies capability
versions, permissions and dependency scope. The model chooses which
operations serve the outstanding result. A new task, a selected port and a
reviewed outcome are distinct facts. Scoped correction can invalidate that
review without discarding independent declarations.

A chain of invocations linked by output bindings can reuse the compact
operation grammar when its visible producers match one current contract.
The host checks scope, version and contract hash. Navigation keeps other
actions available. A directory cursor alone cannot reopen an exhausted
search on an unchanged decision and catalog. The next page is optional
and competes for space in the measured request.

The [offline comparison](adaptive-qualification.md)
records the measured envelopes, failure cases and limits of scripted verification.

Large business reviews continue in the same coordinator. The host checks a
contiguous sequence of receipts and a final composition verdict against the
compiled candidate. Each review shows actual bindings across its boundaries.
An intermediate verdict cannot close a block or authorize an artifact. See
[review coverage and recovery](incremental-taskplan-construction.md#review-coverage-and-recovery).

## Convergence audit at f3a02901

The unit of work is an original obligation and its observable results. A business block owns one or more contributions. A technical step owns its selected contracts, scope and imports. The accepted TaskPlan, original sources, exact catalog versions and review journals remain authoritative. There is no independent executable plan in the prompt.

| Responsibility | Existing path and failure mode | Design constraint |
| --- | --- | --- |
| Coordination | HybridWorkflowPlanner drains mechanical transitions on clones. It must yield for issued work and receipt recovery. Two authoring entrances end in ApplyContributionAsync. | Share the same fragment, validation and review. A navigational choice is still needed for an ambiguous scope or contract. |
| Progress | PlanningProgress combines novelty of evidence and even tentative behavior in a repeat guard. AddEvidenceStall forgets a read streak on the next fragment. Neither answers how long an original outcome has remained open. | Keep useful information and strategy identity for replay. Derive delivery pressure independently from accepted checkpoints, including periods with many distinct tasks. |
| Discovery | Source snapshots already paginate. Model requests also navigate retained history, operation pages, producers, scope exports and checkpoints. Knowing a link after seeing a receipt is hindsight. | Resolve only owned, current links. Offer complementary evidence within the full serialized request budget. Preserve selectable alternatives and explicit navigation. |
| Construction | Compact partials cover intent, selection, decisions, contracts, discovery, imports, continuations, reconstruction, schemas, presentation and validation. Direct and staged routes differ in envelope, authority and visibility. | Keep one implementation directory and one selection assessment per decision. Never let a size estimate choose the business decomposition. |
| Validation | PlanningConstruction applies structural edits. TaskPlanCompiler checks lexical references, guards, branch types, ordering, artifacts and cleanup. Block delivery checks consider only the selected requirements while final commitment coverage examines all originals. | A public binding can commit several producers from different responsibilities. Validate proved disconnections at that boundary. Preserve uncertainty for conditional or opaque lineage. |
| Revision | TaskPlanDependencies separates impact from unavailable exports. Rollback retains placement and definitions. The restoration loop scans only the most recent invalidation, with a blanket same-block test on all subsequent checkpoints. | Prove identity, ownership, contract and dependency availability per affected region. Recompile ordinary candidates before acceptance. A restored definition may need another review and never proves execution. |
| Review and delivery | Local review checks a coherent block. Final global review checks composition against every original. A report, approval or public binding cannot establish a runtime outcome. | Preserve scoped defect evidence, review invalidation, effect confirmations and external checks. |

The [qualification record](evidence/planner-convergence/refactor-qualification.md) separates historical provider outcomes, offline measurements and verification.

### Progress and composition

A new schema or description is recorded once. It preserves any existing nonproductive call count. Repeated administrative actions still consume that allowance. The strategy fingerprint, explicit new original, selected version, exact prerequisite and technical behavior retain their independent roles.

Checkpoint accounting reports elapsed active time, logical calls and settled cost since accepted behavior, changed public binding and reviewed closure separately. Missing historical checkpoints break the observation window. Unpriced or uncertain use has no cost delta. The existing captured window triggers a business focus when obligations remain open, even across intervening reads and accepted tasks. It prioritizes missing public results in the original directory, preserving the selected block. This is guidance for an offered decision. The captured call, correction, checkpoint, repeat and financial rules still determine admissibility.

A newly appended public return occupies its name. Check all explicit producer commitments for it immediately, including those from other obligations. An intermediate may instead export locally. Only an explicit closure owes all its declared required returns and reachable invocations. Indexed source links describe ownership. A proven disconnection is actionable and uncertain paths retain review.

### Issuing one construction decision

A requested action, the selected block and the current contract identities establish authority. The implementation directory resolves the exact known operations once per decision. Direct authoring offers a connected fragment, with navigation available for missing evidence or a different action. The prepared request determines if the whole contract set and navigation can coexist. An omitted or partially shown contract stays discoverable. Explicit navigation remains valid across intervening reads with the same basis.

Selection, discovery and drafting render their own admissible schemas through one measured packing loop. It can drop optional views and offer their exact addresses. It cannot change the approved capabilities, selected step or original history. Recently inspected operation pages are included only after checking their content identity. Available room can also carry the current producer, checkpoint and selected contracts. Relevant rejection and producer directories take priority during a delivery delay. Supplemental views grant no authority.

Both direct entry points use the original issued request for decoding. A durable request resumes before new request construction. A technical transition works on an isolated session snapshot, then uses normal validation and review.

### Revision and recovery

The dependency index has two consequences. Affected definitions are candidates for removal or revalidation. A larger set includes enclosing controls that can no longer vouch for a result. Both rollback and authorized revision withdraw reviews of those results and their imports, including separate closure checkpoints. Independent branches keep their task definitions. The editable paths remain those explicitly granted. The existing pre-revision journal restores checkpoint and requirement state if the proposal is discarded.

An intervening prerequisite may belong to another block. Reuse requires a continuous sequence of pending checkpoints from the recorded rollback hash to the current plan. The latest correction of every diagnosed target must belong to the responsible block. Original operations still require the local review's pinned contract evidence, a unique current capability and the original selection. Neither a restored definition nor a prior verdict bypasses validation or approval.

The action schema determines applicable guidance. A single walker resolves action alternatives and references. Nested payloads never authorize actions. Fresh requests insert guidance before the canonical JSON and compute identity after any size fallback. Input readiness shares traversal and byte measurement for authored and lowered locations. It cannot authorize dispatch.

Inspection reports the last accepted task separately from a public binding. A checkpoint that only binds a result or closes an obligation leaves the task clock running. This adds no persisted fields or model context.

When comparing optional navigation trims, measure every complete issued envelope for admission. Once two alternatives fit, rank the underlying request sizes so the amount of newly affordable guidance cannot reverse the choice.
