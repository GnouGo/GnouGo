# Planner convergence qualification

## Current offline qualification

The [Apple Silicon report](mac-offline.md) records the 7,999-token ceiling,
paired measurements against PR #123, diagnostic coverage and the 500-task
correction probes. The dated measurements below describe the earlier builds.
Their observed maxima and historical records have been preserved.

## Second phase · coordinator qualification

**Scope.** The three columns below use production planning assemblies with
the same scripted inputs or the same read-only histories. The tests issue
ordinary requests to a local double through `HybridWorkflowPlanner.AdvanceAsync`.
They deserialize between turns, check the issued grammar and inspect the
accepted plan. Replay only regenerates requests. Neither proves live savings
or that a semantic decision can be skipped.

| Coordinator measure | f3a02901 | 44a79837 | febdb696 |
|---|---:|---:|---:|
| Unchanged selection / abandonment, calls to end of trace | 27 | 27 | 4 |
| Calls without an accepted checkpoint in that trace | 27 | 27 | 3 |
| Checkpoints / closed obligations / root returns | 0 / 0 / 0 | 0 / 0 / 0 | 1 / 0 / 0 |
| Serialized request bytes / estimated input tokens | 364,450 / 128,407 | 378,221 / 132,991 | 64,713 / 22,597 |
| Linked producers, calls / checkpoints | 27 / 27 | 27 / 27 | 27 / 27 |
| Linked bytes / estimated input tokens | 1,051,185 / 357,310 | 1,056,881 / 359,218 | 1,056,881 / 359,218 |
| Unjustified stops on these two traces | 0 | 0 | 0 |
| Immediate strict selections / calls / extra reads | incompatible | 1 of 6 / 11 / 5 | 6 of 6 / 6 / 0 |
| Strict initial prompt + schema bytes | — | 60,684 | 63,720 |
| Immediate advisory selections / calls / extra reads | incompatible | 6 of 6 / 6 / 0 | 6 of 6 / 6 / 0 |
| Advisory initial prompt + schema bytes | — | 78,072 | 78,072 |
| Interrupted diamond, effective corrections / invalidations | failed | 2 / 2 | 2 / 2 |
| Tasks kept / restored / replaced, first repair | — | 1 / 6 / 1 | 1 / 6 / 1 |
| Tasks kept / restored / replaced, second repair | — | 4 / 3 / 1 | 4 / 3 / 1 |
| Coarse / fine / repacked execution cases passed | 9 / 9 | 9 / 9 | 9 / 9 |
| Deterministic fixtures with verified outputs | 8 / 8 | 8 / 8 | 8 / 8 |
| Production lines / methods / decision nodes | 32,520 / 1,320 / 14,797 | 32,410 / 1,332 / 14,752 | 32,361 / 1,335 / 14,752 |
| Compact partials / lines / methods / nodes | 26 / 11,585 / 460 / 4,789 | 26 / 11,564 / 466 / 4,786 | 26 / 11,488 / 468 / 4,783 |
| Largest method by decision nodes | ValidateCore 336 | ValidateCore 336 | Preflight 206 |

The nine executable responsibility cases vary operation granularity, server
layout, direct submission and fragment size. All three builds use one business
selection, one global judgment and one public result. A direct fragment takes
three calls. A single ordinary fragment takes four. Single-task fragments
take six for the coarse operation and eight for the decomposed operation.
Each executable is checked for its numeric result, call order and cleanup.
The separate benchmark fixtures make zero logical planning calls and zero
planning or execution HTTP attempts in each arm. They validate execution.

The original 331-test slice at 782f335c passed 323 cases against f3a02901
and all 331 against 44a79837. The base failed two issued-choice scripts,
two progress checks, both disconnected-return cases and two incremental
repair cases. The new suite adds cases and tightens the traces. A dash
means no comparable result. The second repair adds one new check as well
as replacing its target, ending with nine tasks.

### What the coordinator can decide

- **Stagnation.** The 27-call loop models an empty provider search.
  After one abandonment on an unchanged baseline the deferred choice is
  invalid. A scripted alternative creates a technical result on call four.
  A new source restores exploration after restart. The other trace passes
  each cursor to the next task. Neither trace claims a verified delivery.
  The historical run had a populated catalog. Its recovery remains unproven.
- **Administrative decisions.** The strict trace removes five follow-up
  choices while adding 5.0% to the six initial prompt and schema pairs.
  Two differently packaged 14-operation catalogs each take one read, two
  host page continuations and one binding decision across restart. The
  tested permutations change ordering, names, schema size and server layout.
  The retained comparison fell from two calls at 8a7306db to one, with
  29,981 versus 59,764 request bytes and 10,250 versus 20,434 estimated
  tokens. Invalidated evidence still requires both calls (60,938 bytes).
  A first attempt exposed stale directories. The corrected path excludes
  operation pages from ordinary history batching. All 33 focused cases passed.
- **Public results.** At 868125a2 three of five new checks failed.
  Following recovery, direct and computed unrelated returns now stop with
  the disconnected-result diagnostic when correction is disabled. Neither
  publishes. Both unrestricted controls publish one return and a checkpoint
  without an extra call. Arithmetic using a promised port still requires
  judgment. All 296 focused commitment and review cases passed.
- **Earlier defects.** A maintained review finding repairs the producer,
  preserves the independent consumer bytes and reaches final review in
  three calls including two judgments. Fresh rollback costs one call,
  receipt recovery costs zero. Both invalidate the target and its dependent
  while retaining the independent task. The defect tests distinguish a
  moved finding from a changed dependency. Technical changes alone cannot
  close an obligation.
- **Structure.** Scope choices now derive directly from imports. Provider
  reads share one schema builder and catalog previews one admission rule.
  Cycle checks share the completed-attempt suffix. Validation and compilation
  share stable ordering. Graph contract lookup no longer runs validation of
  every workflow to capture a callback. The resolver and its validation
  consumer have 163 and 170 decision nodes respectively. The total is flat
  against 44a79837 and methods increased by three. Separate issued envelopes,
  repair authority, tentative fragments and business judgments remain.
  There is no evidence for removing those guarantees.

### Six historical exports

| Run prefix | Calls | Consultations | Host skips | Replans | Checkpoints | Definitions | Closed | Exit |
|---|---:|---:|---:|---:|---:|---:|---:|---|
| deckcraft-69ee178e | 89 | 38 | 5 | 7 | 7 | 41 | 0 | cancelled |
| deckcraft-4a14927b | 65 | 24 | 4 | 0 | 2 | 38 | 0 | cancelled |
| amazon-69ee178e | 60 | 14 | 9 | 1 | 10 | 34 | 0 | stopped |
| amazon-96f879e6 | 26 | 4 | 3 | 2 | 3 | 14 | 0 | stopped |
| amazon-7aa9dc34 | 23 | 5 | 2 | 0 | 2 | 10 | 0 | stopped |
| code-69ee178e | 13 | 1 | 3 | 0 | 2 | 9 | 2 | saved |

These are earlier outcomes. The common 69ee178e runs account for 53
consultations in 162 calls, including 20 discovery, 19 implementation,
11 draft and 3 replan calls. They used 804,682 recorded input and 15,453
output tokens. Calls 63–89 in the first run were administrative and shared
the same abbreviated useful-state identifier. The last accepted behavior
was at 62. The natural shopping profile now counts separate listing
occurrences even if identifiers repeat. A unique-product variant requires
a separate comparison.

The [86-decision census](fresh19-reads.csv) distinguishes 31 mixed batches,
8 retained items, 5 retained value pages, 2 retained indexes, 3 task-only
reads, 2 operation-only reads, one producer index and one schema-only
batch in the common 53. Of 184 address occurrences, 79 have explicit page
addresses. 27 match earlier pages across 19 decisions, 17 on the same
abbreviated useful state. Identical offsets can refer to changed content.
Non-page exports hide individual identifiers and cannot establish repeats.

| Needed information | What the host can identify beforehand | Remaining decision |
|---|---|---|
| Retained items, comparisons and indexes | Current history cursor, exact stored values and a fitting first comparison | Which other archived version matters |
| Catalog, descriptions, contracts, schemas and ports | Current allowed identities, admitted successors and selected operation dependencies | Which capability or field answers the requirement |
| Tasks, interfaces, scopes and producer indexes | Explicit bindings, owning scopes, accepted producers and selected result dependencies | Which independent branch to use |
| Checkpoints, fragments, contributions and rejected attempts | Current owners, selected block, dependency and exact rejection on this baseline | Which earlier choice is wrong |
| Source and provider directories | Authorized source and issued cursor | Which source to explore and why |

### Matched request preparation

| Measurement | f3a02901 | 44a79837 | febdb696 |
|---|---:|---:|---:|
| Common paired requests / historical calls | 152 / 162 | 152 / 162 | 152 / 162 |
| Common bytes / estimated input tokens | 12,210,765 / 4,109,216 | 12,256,367 / 4,124,426 | 12,409,107 / 4,175,338 |
| Common exact targets resolved after receiving their addresses | 119 / 184 | 119 / 184 | 119 / 184 |
| Common exact targets already displayed | 0 / 184 | 0 / 184 | 8 / 184 |
| Common consultations fully / partly covered | 0 / 0 | 0 / 0 | 2 / 5 |
| All paired requests / historical calls | 264 / 276 | 264 / 276 | 264 / 276 |
| All request bytes | 19,175,793 | 19,258,720 | 19,491,434 |
| All estimated input tokens | 6,459,601 | 6,487,253 | 6,564,822 |
| Regeneration seconds / thread allocations in decimal GB | 546.99 / 55.87 | 525.39 / 56.06 | 609.83 / 58.28 |
| Exact targets resolved after / visible before, all 273 | 208 / 0 | 208 / 0 | 208 / 12 |
| Regenerated schema findings / provider calls | 0 / 0 | 0 / 0 | 0 / 0 |

**The 70% objective is unproven.** It would require removing at least
38 of the common 53 consultations. The host can resolve complete batches
for 38 once told what to read. Only two were fully present before the
response (Amazon call 42 and Code call 10). Five more had partial coverage.
Even the two are candidates for live verification. Neither establishes
that a model would omit a turn. In particular, exact advance coverage
does not improve for the last 27 DeckCraft calls. Adding the first retained
page improved coverage from one complete common batch to two and from
one to four across all six runs. Total estimated input grew 1.2% and
allocations grew 4.0% relative to 44a79837. Unbounded history would
charge every request for evidence of uncertain relevance.

The six stores held 767 managed revisions with no expired records.
Thirteen replay entries have no score. Two shopping revisions have no
journaled logical request, two repairs lack a usable scope and nine
presentation revisions fail typed reconstruction. That leaves twelve
unpaired logical calls. Six of the common consultations (27 addresses)
have no matched projection. Another nine have no scoreable exact resolution,
including two history indexes. An unresolved batch is not evidence that
each member was absent. The census labels grouping by existing batch or
cursor and flags choices that still need a target. It makes no claim to
recover a model's private intent.

### Reproduction and limits

Use SDK 11.0.100. Keep the same benchmark host including the journal
ordinal from 782f335c. Supply each version of the planner assembly in a
separate output directory. For each of the six run prefixes execute the
benchmark DLL with `--schema-portability decision-replay --all-revisions`,
the authorized workspace, campaign `pr120-agent-routing-20261126-30` and
the run name ending in `-fresh19`. Each arm uses
`<prefix>-<run>-fresh19.json`. Keep raw files outside version control.
Join the redacted metrics and verify the counts with

```text
python scripts/measure-planner-convergence.py <metrics> <csv> --arm base=<prefix> --arm ref=<prefix> --arm new=<prefix>
python scripts/test-planner-qualification.py
```

The benchmark matches logical request hashes within each run. The census
uses journal call numbers and verifies phase and batch size. A hidden read
can still have an equivalent summary elsewhere in the prompt. Scoring
requires complete JSON equality in active, historical or supporting evidence.
A matched request can be regenerated despite a change in response grammar.
No response was submitted to a new live model or used to select its own
input. Timing is a single local sum under varying load. Allocations cover
the measuring thread. Neither is a controlled performance comparison.

Run the Release planner suite, including `CompactDeferredBindingTests.Convergence`,
`FunctionalResponsibilityVariationTests`, `OverallProgressTests`,
`BusinessProgressTests`, `CompactCachedDiscoveryTests`,
`CompactDraftReselectionTests`, `CompactEvidenceStopTests`,
`ConstructionDefectProgressTests`, `BusinessReviewProtocolTests`,
`ScopedReconstructionTests` and `IncrementalRepairTests`. The current
source and the two archived revisions use the same syntax count below.
The [PR checks](https://github.com/GnouGo/GnouGo/pull/122/checks) track
the latest head. Offline results do not establish population-wide rates
of false stops, successful replanning, verified delivery, cost or latency.

The local Windows Release solution built with zero warnings and errors.
The library packed successfully. The qualified DeckCraft CLI enabled all
130 integration tests, including the headless rendering case. The five
offline qualification tests passed. The PR description records the final
planner, native executable and workflow outcomes against the submitted head.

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
