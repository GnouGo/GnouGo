# Planner convergence qualification

## Second phase · offline coordinator campaign

The six read-only `fresh19` exports are present. The build identifier is part of
each run name. These are historical outcomes of earlier code, not executions of
any of the three versions compared below.

| Run prefix | Calls | Consultations | Host skips | Replans | Checkpoints | Definitions | Closed | Exit |
|---|---:|---:|---:|---:|---:|---:|---:|---|
| deckcraft-69ee178e | 89 | 38 | 5 | 7 | 7 | 41 | 0 | cancelled |
| deckcraft-4a14927b | 65 | 24 | 4 | 0 | 2 | 38 | 0 | cancelled |
| amazon-69ee178e | 60 | 14 | 9 | 1 | 10 | 34 | 0 | stopped |
| amazon-96f879e6 | 26 | 4 | 3 | 2 | 3 | 14 | 0 | stopped |
| amazon-7aa9dc34 | 23 | 5 | 2 | 0 | 2 | 10 | 0 | stopped |
| code-69ee178e | 13 | 1 | 3 | 0 | 2 | 9 | 2 | saved |

Calls 63–89 in the first run have the same abbreviated useful-state identifier
and only administrative transitions. The last accepted behavior was at 62.
The [consultation census](fresh19-reads.csv) keeps one row per decision, including
mixed batches. Only the three 69ee178e rows enter the 53/162 denominator.
Use `python scripts/measure-planner-convergence.py artifacts/pr121-construction19 <csv>`
to check the exports. To join an arm, add `--arm ref=<prefix>` with one
`<prefix>-<run>-fresh19.json` per run from the benchmark's read-only
`--schema-portability decision-replay --all-revisions` command. The join uses
journal call numbers. No prompt, response body, business identifier or private
workspace path belongs in the census.

Run the Release planner tests filtered by `CompactDeferredBindingTests.Convergence`,
`BusinessProgressTests`, `OverallProgressTests`, `CompactCachedDiscoveryTests`,
`CompactDraftReselectionTests`, `CompactReviewedTransitionTests`,
`CompactSuspendedConsumerTests`, `CompactEvidenceStopTests`,
`ConstructionDefectProgressTests`, `TentativeContinuationRepairTests`,
`BusinessSelectionCoverageContextTests`, `BusinessBlockCompletionAffordanceTests`,
`ScopedReconstructionTests` and `IncrementalRepairTests`. The two
`BusinessReviewProtocolTests` cases starting with `MaintainedRealFinding` and
`RecoveredIdentical` exercise an earlier producer and a repeated verdict.
Keep the provider interruption and selected directory cases in
`CompactDeferredBindingTests` with that set. A scripted turn runs the production
coordinator on a deserialized snapshot. The projections and dependency tests
are complementary checks. No partial plan establishes delivery.

The natural shopping arm now uses the historical occurrence policy. Two cards
with the same identifier at different positions count twice. A distinct-product
experiment would be a different task and is outside this comparison.

At 44a79837 the four new cases passed. The two 27-call fixtures respectively
accepted zero and 27 dependent checkpoints. They sent 378,221 and 1,056,881
serialized logical request bytes (132,991 and 359,218 estimated input tokens)
to a local test double. The idle fixture alternates an unbound selection and
abandonment with no available provider. It models the observed churn, not the
exact content of all 27 historical responses. The selection fixtures took
11 strict and 6 advisory decisions to bind six requested contracts. These
are scripted choices, not predictions of live usage.

The same 331-test slice passed 323 cases at f3a02901 and all 331 at
44a79837. The base fails both new selection traces at the issued choice,
two progress cases, both disconnected-return cases and two incremental
repair cases. Its 27-call traces used 364,450 / 1,051,185 bytes and
128,407 / 357,310 estimated input tokens. Do not count the interrupted
selection traces as savings.

The next 67-test slice passed. Reusing an exact archived directory after
packing makes all six strict targets actionable in six scripted decisions
instead of eleven. The six initial prompt + schema pairs grew from 60,684
to 63,720 bytes (+5.0%). Advisory stayed at six decisions and 78,072 bytes.
Two differently packaged 14-operation catalogs each take one explicit
directory read and one binding decision across restart. The two host-read
successors are part of the same admitted transition. They establish no
commitment to invoke an operation.

The second slice passed 460 cases, followed by 411 with the shared graph
resolver and evidence changes. The unchanged empty discovery branch became
inadmissible after the first abandonment. The scripted local alternative
reached a verified technical checkpoint on call four (64,713 request bytes,
22,597 estimated input tokens). It did not close an obligation or publish
a result. A new provider restored discovery on the same saved state. All
27 linked contributions still reached checkpoints. This only tests one
cause of churn. The historical catalog was populated.

The revised scope builder removes the template expansion and second pass
over selection schemas. Validation and compilation share dependency ordering.
Graph producer lookup no longer runs the whole validator to capture a
callback. The former 336-branch method separated into a contract resolver
and its validation consumer. The largest remaining method is now
`Preflight` (206). The assembly-wide reduction is much smaller. Direct
contributions and ordinary drafts still need different wire envelopes,
issued requests still need their captured schema and tentative repairs
still need separate authorization from edits to accepted work.

At 868125a2 two technically valid partial returns crossed a later obligation
after recovery. The third failing case was a disconnected arithmetic operand
tree. Both unrestricted controls already passed. With the shared delivery
check, the two reserved returns stopped with a precise disconnection and
zero publications when correction was disabled. The two controls each
published a checkpoint without another call. A calculation that uses the
promised port remains uncertain. All 296 review and commitment cases passed.

The first request regeneration at 868125a2 presented only 7 of the 184
common read targets exactly. A second experiment grouped a small retained
page with the draft. The ordinary comparison fell from two calls to one,
59,764 to 29,981 logical request bytes and 20,434 to 10,250 estimated
input tokens. The invalidated comparison still needed both decisions
(60,938 bytes and 20,826 estimated tokens). Both accepted the same task.
An intermediate run exposed a stale operation directory through the general
history route. Excluding operation pages from that route restored the
content check. All 33 focused cases then passed.

## First phase

The branch starts at PR #121 head `f3a02901`. The project and CI pin SDK 11.0.100 and net11.0. The comparison uses the whole production assembly, including untouched files. Roslyn counts methods and branch syntax nodes as in [the previous study](incremental-qualification.md), including logical operators and pattern branches. The compact partials are a subset. Physical lines include comments and blank lines.

| Production | Before files / lines / source / methods / branches | After |
| --- | --- | --- |
| Flow.Planning | 126 / 32,520 / 29,474 / 1,320 / 14,797 | 126 / 32,410 / 29,362 / 1,332 / 14,752 |
| PlanningCompactConstruction | 26 / 11,585 / 10,351 / 460 / 4,789 | 26 / 11,564 / 10,331 / 466 / 4,786 |
| Flow.Core/Planning | 23 / 2,113 / 1,806 / 93 / 269 | 23 / 2,113 / 1,806 / 93 / 269 |

### Historical provider results

The last local three-case set with a common build is `69ee178e-fresh19`. These are historical observations from the existing *-metrics.json and *-outcome.json exports in artifacts/pr121-construction19, before later changes on #121. The [earlier comparison](incremental-qualification.md) at 3159dd53 had 51 consultations in 141 planning calls and no verified deliveries. Neither campaign measures a live run at the branch point. The table counts logical planning calls and execution HTTP attempts, host skips, replan calls and retained definitions outside rollback. Costs are known EUR, excluding any unresolved reservations.

| Metric | Amazon | DeckCraft | SlimFaas | New live |
| --- | ---: | ---: | ---: | --- |
| Planning / execution calls | 60 / 0 | 89 / 0 | 13 / 6 | Unrun |
| Administrative / automatic | 14 / 9 | 38 / 5 | 1 / 3 | Unrun |
| Repairs / rollbacks | 1 / 0 | 7 / 0 | 0 / 0 | Unrun |
| Outside rollback / restored / changed | 34 / 0 / 0 | 41 / 0 / 0 | 9 / 0 / 0 | Unrun |
| Closed obligations / bound returns | 0 of 9 / 1 of 1 | 0 of 6 / 0 of 5 | 2 of 2 / 1 of 1 | Unrun |
| Planning tokens in / out | 865699 / 47933 | 1657433 / 55390 | 132073 / 9767 | Unrun |
| Execution tokens in / out | 0 / 0 | 0 / 0 | 226212 / 1497 | Unrun |
| Planning / execution seconds | 2403.27 / — | 3418.93 / — | 473.12 / 272.02 | Unrun |
| Planning / execution EUR | 2.235366 / 0 | 4.110594 / 0 | 0.352443 / 0.532839 | Unrun |
| Verified delivery | Stopped | Cancelled | Private report verified | Unrun |

**53 of 162 planning calls were consultations.** There were 19 during implementation, 20 during discovery, 11 during drafting and 3 during repair. Fifteen requested only retained items, indices or values. Two requested only operation pages, one only a schema. The other 35 include task, producer, consumer, checkpoint, rejection, scope and mixed requests. Preparing the exact dependency group matters more than showing a single extra producer. The [earlier 47-call audit](admin-reads.csv) also contains original-only repair reads. The [paired reconstruction](dec16-live.md) matched only 6 of 125 historical consultations before their addresses were known. It does not justify counting every resolvable read as a saved call.

Amazon's bound return preceded validation of any obligation. DeckCraft accumulated 41 definitions and seven checkpoints without any bound return. SlimFaas passed independent verification with two checkpoints. A fixed task ceiling would penalize legitimate composition and would not distinguish any of these outcomes.

No live authorization, dispatch, recovery, release or change to a campaign is part of this comparison. The target of 70% fewer administrative calls requires a separately funded, matched live comparison with the same or better verified outcomes.

### Convergence and public results

The baseline test process was stopped after 3,728 tests to eliminate competing compiler and test processes. Its partial summary is excluded. On the first progress-only assembly both new cross-obligation cases failed (no diagnostic). Independent strict and advisory cases cover information, prerequisite binding, tentative behavior, acceptance, review and elapsed accounting. The initial convergence changes added 46 physical lines and six branch nodes across the assembly.

The fresh Release run passed 185 focused cases including both previously failing cases.

### Request preparation and execution

One packing loop replaces the separate selection and draft loops. Compact and staged decisions share issued-request handling. This stage removes 75 net production lines. The maximum measured input still depends on the phase and the complete issued schema. A selected block can reuse a content-identified directory without advancing the cursor, exposing a stale page or altering a restored prompt.

Eight new runtime cases use frozen semantic choices, in-memory MCP discovery, production compilation and workflow execution. Three change name, ordering, schema size, provider layout or granularity and check numeric results. Two also remove a required capability and check compilation failure. Three exercise a conditional second page with its observed cursor and check single cleanup on success, failure and the short path. Two verify document content despite an identical write receipt. This tests deterministic execution. It provides no evidence of model choice or of real external artifact delivery.

The wider intermediate run passed 758 of 760 cases. A historical hash alone removed the archived read option in two selection cases. After requiring a current catalog match and preserving strict mode the corrected slice passed 39 of 39, including a third page. The final regression test loads a real contract directory through the planner.

A paired in-process probe used the f3a02901 Release assembly and the same CompactDeferredBindingTests.ReadyKnown inputs on both sides. Register read_00 onwards, inspect all successor pages, append nine older task entries and leave the last task as the sole inspected window entry. Issue ImplementationRequest and PrepareRequest for sizes 2, 6, 10, 14, 18 and 22 under strict and diagnostic advisory settings. Check the last operation with ValidateKnownSelection. All inputs are synthetic. Bytes count UTF-8 prompt text and serialized response schema before transport.

| Offline measurement | Base | Shared packing | With shorter guidance |
| --- | ---: | ---: | ---: |
| Target immediately selectable, strict | 1/6 | 1/6 | 1/6 |
| Target immediately selectable, advisory | 2/6 | 6/6 | 6/6 |
| Total prompt / schema bytes | 82,345 / 55,516 | 84,744 / 55,548 | 83,208 / 55,548 |

The larger set of immediately available choices cost 2,431 extra bytes before prompt simplification, then 895 bytes above baseline (+0.65%). The probe records neither a model decision nor a saved call. Across the historical exports, consultations consumed 804,682 input and 15,453 output tokens. Their 184 requested addresses included 35 tasks, 22 export pages, 18 schemas, 17 interface pages and 13 rejection records. Multiple addresses can belong to one decision.

### Incremental repair

All six IncrementalRepairTests passed, including a separate prerequisite checkpoint from another block between rollback and repair, two consecutive corrections, restart, and refusal on broken history or foreign target ownership. The original diamond test retained one definition and restored six, then retained four and restored three. The second correction also adds the requested check. Restoration leaves business review outstanding. The new nested revision case checks surviving siblings, reopened imports and closure, unchanged editable paths and exact discard after restart. The runtime catalog tests also reject a rediscovered incompatible input at the same endpoint.

The repair code adds six net lines. Of 489 tests in the combined intermediate run, 487 passed. Two caught the missing explicit distinction between native controls and MCP contracts. The guidance now states it explicitly again. The original assertions remain.

### Production changes

The final code count is down 110 physical lines, 112 non-comment source lines and 45 branch nodes. There are 12 more methods. ValidateCore remains the largest at 336 branches. These are small assembly-wide reductions. Individual methods still warrant attention and the number of compact partials did not decrease.

### Qualification inputs

Historical prompts remain byte-for-byte unchanged. The product prompt gives the model a readback procedure, the presentation prescribes discovery and loop structure, and the private review specifies tools, bindings, limits and cleanup actions. Preserve these as the historical arm. The three English natural variants in tests/GnOuGo.Agent.Planning.Benchmark/Profiles/convergence-natural.json separate user intent, environment, interface, data, optional technical instructions and independent checks. The technical lists are empty. Language and instruction changes preclude attributing cross-arm differences to the planner.

Run `python scripts/test-planner-qualification.py` and `python scripts/prepare-planner-qualification.py` locally. Both preparation tests passed. The script outputs only a manifest, with frozen source and template hashes. Templates for products, presentations and private review have 733, 1,704 and 925 UTF-8 bytes. Changing the checks leaves the template unchanged. No historical request, ledger, reservation or campaign is opened by either command.

Before any future live dispatch obtain explicit funding authorization, allocate fresh run identities under the existing controls and resolve the run path, permissions, exact catalog, review pins and output contracts through the host. The manifest is offline input, without a dispatch option. Feed only the natural template with the approved environment information into the authorized runner. Keep verification and recipes outside that input. Match model, host, per-phase settings, trials, independent oracles and catalog within each baseline/candidate pair. Retain all failed and partial runs. Compare calls, cost, delays, public bindings, delivery, false successes and cleanup separately for each arm. The historical procedural checks may reject a valid alternative strategy. Report such mismatches separately and keep the original oracle verdict.

### Validation

The corrected guidance passed 116 focused Release tests. The client production build and two offline qualification tests passed. The first Windows x64 Native AOT publish and executable passed before the final guidance and inspection changes. One overlapping planner build hit a locked PDB. The subsequent clean Release runs use separate artifacts directories in this checkout.

At aa4c085c the solution built in Release with zero warnings and errors. Eight of eight deterministic benchmark fixture executions were verified. Both local Release and Linux CI found the same single failure in 3,918 planner tests. Restoring optional guidance after a successful trim made a smaller context look less efficient than a larger one. Admission still uses the entire request. Where both complete requests fit, the planner compares their underlying views. In the regression case this removes the longest duplicate preview and keeps the other producers visible. The unchanged assertion and two additional input limits now pass in a 112-test focused Release run. All twelve paired measurements were unchanged by this correction.

The draft PR description and checks carry the full verification status for the submitted source.
