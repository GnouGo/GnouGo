# Incremental planner qualification

## Matched local comparison

The [follow-up qualification](evidence/planner-convergence/mac-incremental.md)
separates scripted scale tests, native controls, planning, artifact review,
execution and independent verification. Preserve the old TRX when comparing
a new revision. For example, use
`python3 scripts/measure-incremental-planner.py scale --baseline "$before/scale.trx" --directory "$after"`
with a fresh results directory. Compare matched cases and identify projection
probes separately from executed workflows.

The [obligation and composition measurements](evidence/planner-convergence/mac-obligations.md)
separate development pairs, first-use tests, reasoning profiles and
the interrupted pilot. The linked report includes the historical
estimator audit and the 500-task recovery and review maxima.

The [provenance follow-up](evidence/planner-convergence/mac-provenance.md)
keeps the failed count presentation, expanded synthetic runs and independent
producer-to-consumer checks separate. The previously used fixtures are
regression controls, so they cannot establish first-use transfer.

The [two-tool qualification](evidence/planner-convergence/mac-composition.md)
reports a targeted follow-up with frozen contracts, an independent plan
check and separate measurements of scoped input repair.

The [generic contribution qualification](evidence/planner-convergence/mac-generic.md)
also checks two frozen catalog seeds at eight lengths. Run the separate
`UnfamiliarCatalogs` and `CapturedDecisionExecutionTests` filters to reproduce
the simulated reader traces and typed step traces. The former begins with
resolved metadata. The [local-only holdouts](local-ollama-qualification.md#frozen-planning-only-holdouts)
start with a fresh session and exercise actual model decisions.

## Previous offline qualification

The [Apple Silicon report](evidence/planner-convergence/mac-offline.md) records the 7,999-token ceiling,
paired measurements against PR #123, diagnostic coverage and the 500-task
correction probes. The dated measurements below describe the earlier builds.
Their observed maxima and historical records have been preserved.

## Heterogeneous and fresh-session qualification

The baseline for this comparison is `b3c45dc1`. The measured planner at
`38531256` keeps one incremental coordinator. Every reported request size
estimates the complete serialized request, including the response schema
and envelope. There was no provider inference. These results test particular
scripted decisions and execution traces. They establish neither reviewer
quality nor general semantic correctness.

### Strict construction and execution

A fresh run begins before intent, catalog discovery and responsibility
selection. The other constructed workflows begin with an indexed request,
an empty plan, a selected block and known synthetic capabilities. The other
reader cases start with four inspected contracts. Their adapter receives the issued
request and remembers earlier responses. Both task and operation names are
seeded, and the catalog is shuffled. Each reader review checks the argument at
each primary declaration, including the producer at a span boundary.
After approval a separate oracle checks the compiled workflow, observed
method frequencies, ordered inputs and returned string.

The [machine-readable comparison](scale-comparison.json) includes smaller
cases and per-case admission and execution checks. The tables use decimal
GB for cumulative allocations and MB for the process peak working set.
The peak is shared across tests in one process. CPU and allocations cover
planning through the final review, before the independent execution check.
The restored chain, three 500-task repairs and branch join force recovery.
The other strict rows below run in memory.
A dash means the phase did not run. The 500-task case with 500
methods varies operation identity while keeping a shared, simple port
contract. Its peak was 7,335 draft tokens and 6,675 global review tokens.
Across 37 completed strict executions the largest request was a 7,956-token
edit. Smaller workflows can have larger individual reviews because the
coordinator can fit more of the plan in one window.

| Scenario | Tasks | Used ops | Catalog | Blocks | Originals | Outputs | Intent | Selection | Implementation | Discovery | Draft | Local | Global | Repair | Input | Calls | CPU s | GB allocated | Peak MB | Final review | Execution |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Fresh | 5 | 1 | 1 | 1 | 1 | 1 | 3,288 | 2,393 | 3,959 | 3,911 | 6,861 | - | 3,713 | - | 27,327 | 7 | 0.84 | 0.193 | 746 | yes | yes |
| Readers | 20 | 20 | 20 | 1 | 1 | 1 | - | - | - | - | 7,334 | - | 7,678 | - | 42,405 | 6 | 0.67 | 0.190 | 746 | yes | yes |
| Restored chain | 500 | 1 | 20 | 1 | 1 | 1 | - | - | - | - | 6,214 | - | 7,259 | - | 345,356 | 67 | 26.61 | 8.022 | 642 | yes | yes |
| In-memory chain | 500 | 1 | 20 | 1 | 1 | 1 | - | - | - | - | 6,214 | - | 7,259 | - | 345,356 | 67 | 59.03 | 6.991 | 191 | yes | yes |
| Fresh | 500 | 1 | 1 | 1 | 1 | 1 | 3,289 | 2,393 | 3,960 | 3,913 | 6,862 | - | 7,369 | - | 363,474 | 72 | 21.20 | 7.085 | 746 | yes | yes |
| Readers | 500 | 20 | 20 | 1 | 1 | 1 | - | - | - | - | 7,335 | - | 6,375 | - | 762,606 | 115 | 33.48 | 10.895 | 746 | yes | yes |
| Readers | 500 | 50 | 50 | 1 | 1 | 1 | - | - | - | - | 7,335 | - | 6,313 | - | 749,278 | 113 | 32.09 | 10.986 | 746 | yes | yes |
| Readers | 500 | 100 | 100 | 1 | 1 | 1 | - | - | - | - | 7,335 | - | 6,375 | - | 836,852 | 125 | 43.83 | 14.502 | 746 | yes | yes |
| Readers | 500 | 500 | 500 | 1 | 1 | 1 | - | - | - | - | 7,335 | - | 6,675 | - | 1,207,209 | 175 | 94.09 | 29.712 | 746 | yes | yes |
| Producer edit | 500 | 1 | 20 | 1 | 1 | 1 | - | - | - | - | 6,214 | - | 7,259 | 7,783 | 358,610 | 69 | 38.42 | 10.936 | 599 | yes | yes |
| Independent edit | 500 | 1 | 20 | 1 | 1 | 1 | - | - | - | - | 7,251 | - | 6,919 | 7,523 | 492,320 | 69 | 42.39 | 11.924 | 699 | yes | yes |
| Handoff edit | 500 | 1 | 1 | 2 | 1 | 1 | - | 2,800 | - | - | 7,368 | 7,053 | 7,247 | 7,741 | 391,259 | 75 | 48.17 | 13.153 | 699 | yes | yes |
| Branch join | 500 | 1 | 1 | 6 | 1 | 1 | - | 3,352 | - | - | 7,621 | 6,413 | 7,532 | - | 452,497 | 80 | 36.00 | 10.265 | 280 | yes | yes |
| Batches | 500 | 1 | 1 | 50 | 1 | 1 | - | 3,371 | - | - | 7,952 | 3,250 | 6,864 | - | 1,046,263 | 202 | 115.12 | 39.286 | 699 | yes | yes |

### Isolated projection probes

These cases begin with assembled declarations. The table measures the
complete last request with one primary task and a prior link. A request
above 8,000 is a failed fit. These sizes say nothing about whether prior
verdicts would be granted.

| Tasks | Distinct | Originals | Outputs | Before | After |
| --- | ---: | ---: | ---: | ---: | ---: |
| 20 | 20 | 1 | 1 | 5,435 | 3,962 |
| 100 | 100 | 1 | 1 | 11,863 | 3,964 |
| 500 | 1 | 1 | 1 | 3,976 | 3,974 |
| 500 | 1 | 1 | 50 | 9,189 | 6,055 |
| 500 | 1 | 50 | 1 | 7,176 | 7,174 |
| 500 | 20 | 1 | 1 | 5,450 | 4,037 |
| 500 | 50 | 1 | 1 | 7,879 | 4,037 |
| 500 | 100 | 1 | 1 | 11,863 | 4,037 |
| 500 | 500 | 1 | 1 | 43,996 | 3,964 |

Three 500-task probes also walked all 100 five-task spans. Peaks were
7,286 for 50 original obligations, 6,146 for 50 public returns and 7,223
for 50 verbatim global rules. A separate nested case combined group calls, conditions,
loops and cleanup. Two groups with ten tasks peaked at 4,178 and 100 groups
with 500 tasks peaked at 4,525. No execution or approval is counted for
these tests. In particular, 50 blocks with one original is a different
experiment from 50 independent originals.

The empty-plan selection probe for 50 originals first took 5,043 against
a limit of 4,000. Replacing off-page source menus with requirement links
initially admitted the last, shorter page but a full page reached 4,492.
Focusing the requested originals brought the initial menu to 3,767 and
the largest recovered follow-up to 3,813. Each offered page was loaded
separately and the union included all 50 texts. The selection with 50
public returns took 3,283. The independent 500-checkpoint probe measured
3,123 for selection and 4,000 for implementation.

### What failed and what changed

* A heterogeneous final composition used to repeat one row per distinct
  classification. With 500 different operations even one primary action
  needed 43,996 tokens. The composition field alone had 62,001 characters.
  Each classification now travels with its first primary declaration.
  The final decision reconciles those exact counts and the linked verdicts.
  Every primary action and its dependencies still require semantic review.
* An intermediate build exhausted the visible readers after 132 tasks for
  500 operations, 473 tasks for 100 and 496 tasks for 50. The last completed
  drafts measured 7,434, 7,977 and 5,927 tokens respectively. The next
  menu omitted all eligible readers. The script stopped before logging the
  failed response, so its exact input is unavailable. No admission error
  was recorded. Each contribution repeated the invocation commitments.
  The menu now considers the active block's accepted uses.
  Original obligations, missing invocations and public result commitments
  stay visible, and validation retains the entire ledger.
* A fresh strict greeting failed before dispatch at 9,787 tokens, including
  20,731 schema bytes. Concise guidance admitted the same typed choices
  at 7,922. The first provider follow-up in the reader case measured
  4,832. Factoring identical schema branches, sharing intent and shortening
  discovery guidance made the follow-up fit. A subsequent operation draft
  measured 8,940. Where reselection is permitted, the coordinator can
  offer an operation binding first and keep computation selection available.
  Calls already issued retain their requests and captured policy.
* The first early edits measured 10,454 to 10,475 tokens. The accepted
  tasks offered guard and input slots together, which had bypassed compact
  repair. A second independent edit reached 9,187 because both tasks'
  contracts and navigation were repeated. The projected edit now uses
  the issued slots, exact input schemas and available producer ports.
  Legacy chains still use scripted task sequences to inject defects.
  The correction function only receives the displayed request context.
  Its negative control removes the displayed alternative and requires a read using the issued directory
  alias. This tests the decision to request evidence. It does not simulate
  a complete multi-page search for a hidden producer.

### Context policy and capacity

The original policy permitted 6,000 navigation and 16,000 drafting or
patch tokens, with 8,000 for review. SmallContext was opt-in. The ordinary
scale rows below use the captured defaults. A separate fresh greeting
used 9,826 draft tokens with defaults and 7,922 with strict admission.

| Scenario | Tasks | Used ops | Catalog | Blocks | Originals | Outputs | Intent | Selection | Implementation | Discovery | Draft | Local | Global | Repair | Input | Calls | CPU s | GB allocated | Peak MB | Final review | Execution |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Default chain | 1 | 1 | 5 | 1 | 1 | 1 | - | - | - | - | 8,926 | - | 2,957 | - | 11,883 | 2 | 0.33 | 0.048 | 699 | yes | yes |
| Default chain | 80 | 1 | 20 | 1 | 1 | 1 | - | - | - | - | 8,927 | - | 5,154 | - | 58,854 | 11 | 1.31 | 0.350 | 699 | yes | yes |
| Default chain | 160 | 1 | 100 | 1 | 1 | 1 | - | - | - | - | 8,928 | - | 7,060 | - | 111,457 | 21 | 3.97 | 1.122 | 699 | yes | yes |

Changing only new-session ceilings in a temporary local build reproduced
the compatibility problem. Earlier the failure count was 390 of 3,979.
At `bcc4274d` the disjoint compatibility batch failed 231 of 3,947.
The runs shared 3,941 test names, of which 383 failed earlier and 225
failed in the repeat. Seven formerly passing cases failed in the repeat.
The captured ceilings for existing sessions and explicit policies were
left alone. The trial restored the default source file byte for byte.

| First explicit input-limit error | Earlier count | Earlier range | Repeat count | Repeat range |
| --- | ---: | ---: | ---: | ---: |
| Intent | 1 | 4,001 | 1 | 4,001 |
| Implementation | 17 | 4,047–5,704 | 19 | 4,047–5,704 |
| Discovery | 41 | 4,037–4,958 | 3 | 4,013–4,357 |
| Draft | 101 | 8,007–13,003 | 40 | 8,211–13,003 |
| Replan | 10 | 8,605–10,913 | 6 | 8,609–10,918 |
| Code without size | 3 | - | 2 | - |

Of the 160 other failures, 55 reported unverifiable dispatch, 54 were
assertion mismatches, 19 failed while admitting an evidence follow-up,
14 hit evidence limits, nine hit discovery limits, six reported invalid
responses and two hit contract limits. One imported selection had no
current step while estimating the review count. The subsequent fix keeps
the block review required when that claim is absent. These categories
describe the first test failure. A downstream assertion does not identify
the size or cause of a missing earlier call. The trial does not qualify
a default policy change.

Navigation, contribution, repair and review apply their captured maxima
and any lower generation ceiling. Review evidence still shares the review
ceiling. A separate 4,000-token retrieval limit and a separate 4,000-token
structural repair target remain unqualified. A single large obligation,
complex export, tightly coupled dependency set, broad enum domain,
cross-cutting constraint or many simultaneous outstanding findings can
still fail admission. Rejected calls do not establish completed review.

The ordinary 64 calls and 300 graph steps are separate from request size.
Trusted hosts can already configure call and graph capacity independently.
The existing `large` construction preset supplies up to 384 model calls
and 5,000 graph nodes by default. These tests explicitly allow 192 or
512 scripted calls and 1,500 graph steps. They measure no entitlement to
spend, execute external effects, relax workspace controls or bypass approval.

### Repair and invalidation

Positions are zero-based. The 80-task tests inject incorrect independent
literals. The 500-task cases correct an input in the final declaration.
All listed repairs reached a new final verdict and verified execution.
The edit columns count the first patch request and all calls through
acceptance, excluding the initial rejection. CPU and allocations cover
the whole run. An invalid checkpoint is a checkpoint with invalidated task
IDs. The final candidate can change before it has an accepted checkpoint.

| Scenario | Tasks | Edits at | Unchanged declarations | Invalid checkpoints | Rejected reviews | Reused global spans | Calls from edit | Input from edit | All calls | All input | CPU s | GB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Input edit | 80 | 0 | 79 | 1 | 1 | 0 | 2 | 13,441 | 13 | 89,377 | 2.41 | 0.646 |
| Input edit | 80 | 20 | 79 | 1 | 1 | 0 | 2 | 13,461 | 13 | 89,615 | 2.33 | 0.647 |
| Input edit | 80 | 20, 60 | 78 | 2 | 2 | 0 | 4 | 28,164 | 15 | 104,755 | 2.97 | 0.812 |
| Input edit | 80 | 40 | 79 | 1 | 1 | 0 | 2 | 13,461 | 13 | 89,615 | 2.50 | 0.647 |
| Input edit | 80 | 60 | 79 | 1 | 1 | 0 | 2 | 13,461 | 13 | 89,615 | 2.22 | 0.647 |
| Input edit | 80 | 79 | 79 | 0 | 1 | 0 | 2 | 13,282 | 13 | 89,000 | 2.45 | 0.647 |
| Handoff edit | 500 | 499 | 499 | 0 | 1 | 3 | 2 | 12,755 | 75 | 391,259 | 48.17 | 13.153 |
| Independent edit | 500 | 499 | 499 | 0 | 1 | 3 | 2 | 12,440 | 69 | 492,320 | 42.39 | 11.924 |
| Producer edit | 500 | 499 | 499 | 0 | 1 | 3 | 2 | 12,809 | 69 | 358,610 | 38.42 | 10.936 |

The 80-task review fits one span. Each rejected span needs a replacement
verdict. The two-error case corrected the tasks in separate edits. The
500-task cases reused three global spans and repeated the final one. The
two-block case also retained four byte-identical local reviews. Recovery
checks compare issued requests before resumption and count dispatches.
Removing a prior link or altering the artifact prevents approval.

In the 500-task fork, production dependency analysis reaches all 500
declarations from the shared seed. An edit at the start of the first arm
reaches 125 including the joins, leaving 375 outside the dependency set.
Those are impact counts only. The test changes a join to read the wrong
compatible producer, changes the shared seed and adds a conflicting global
instruction in separate copies of the reviewed state. All three stale
approvals fail. This tests the artifact boundary. A scripted reviewer can
still miss a semantic error in a new plan.

An unchanged ID cannot establish unchanged behavior. Each span includes
the previous receipt fingerprint. A changed predecessor breaks that chain
even for unrelated later spans. Earlier independent block reviews can
survive when their evidence is unchanged. The impact test grants no
independent suffix reuse and measures no repaired execution for the shared
seed or policy edits.

### CPU and memory

The original published 250 and 500 restored chains measured 11.56 and
48.94 CPU seconds with 3.625 and 13.083 GB allocated. The before column
below measures the same production revision again with the new harness.
Repeat runs the two sparse series separately from the mixed qualification
suite. That repeat preceded the imported-cursor guard, which is outside
the sparse workload. The memory mode advances the coordinator normally without forced
test snapshots. Restore serializes checkpoints and round-trips the state
after each advance. Production validation, transactional clones and
artifact fingerprints stay active in both. Writes count harness checkpoint
callbacks. Snapshot MB counts allocations in the harness checkpoint
callback alone and excludes the additional restore after each advance.

| Mode | Tasks | Before CPU s | Repeat CPU s | Before GB | Repeat GB | Peak MB before | Peak MB repeat | Suite CPU s | Suite GB | Writes | Snapshot MB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Memory | 20 | 0.50 | 0.59 | 0.091 | 0.078 | 249 | 256 | 0.42 | 0.078 | 14 | 0 |
| Memory | 40 | 6.17 | 4.89 | 0.185 | 0.142 | 97 | 96 | 10.48 | 0.304 | 22 | 0 |
| Memory | 80 | 1.59 | 1.94 | 0.459 | 0.317 | 249 | 256 | 2.22 | 0.317 | 42 | 0 |
| Memory | 160 | 10.88 | 5.70 | 1.440 | 0.906 | 249 | 256 | 5.75 | 0.905 | 82 | 0 |
| Memory | 250 | 19.84 | 12.91 | 3.291 | 2.013 | 249 | 256 | 14.59 | 2.012 | 132 | 0 |
| Memory | 500 | 93.83 | 58.05 | 11.918 | 6.933 | 167 | 171 | 59.03 | 6.991 | 260 | 0 |
| Restore | 20 | 0.77 | 0.70 | 0.098 | 0.084 | 249 | 256 | 0.52 | 0.084 | 14 | 5 |
| Restore | 40 | 1.42 | 1.06 | 0.188 | 0.148 | 249 | 256 | 0.72 | 0.148 | 22 | 9 |
| Restore | 80 | 3.45 | 2.44 | 0.497 | 0.355 | 249 | 256 | 1.28 | 0.356 | 42 | 26 |
| Restore | 160 | 5.97 | 3.36 | 1.560 | 1.031 | 249 | 256 | 3.47 | 1.030 | 82 | 83 |
| Restore | 250 | 17.08 | 8.17 | 3.595 | 2.315 | 249 | 256 | 7.41 | 2.314 | 132 | 200 |
| Restore | 500 | 53.08 | 26.16 | 12.996 | 8.024 | 249 | 256 | 26.61 | 8.022 | 260 | 738 |

Doubling from 250 to 500 gives the following process CPU and allocation
ratios. Cold starts, test order, concurrent machine load and garbage
collection can dominate the smaller cases. No timing threshold gates CI.

| Mode | Before CPU / GB | Repeat CPU / GB | Suite CPU / GB |
| --- | ---: | ---: | ---: |
| Memory | 4.73x/3.62x | 4.50x/3.44x | 4.04x/3.48x |
| Restore | 3.11x/3.61x | 3.20x/3.47x | 3.59x/3.47x |

The 500-task forced-recovery suite case ended with a 2.44 MB session.
Its 260 checkpoint callbacks allocated 738 MB and took 3.45 seconds
of wall time. One cannot subtract the two CPU columns to price recovery.
For example, the 40-task memory run occurred while the process was
warming up. In this order the in-memory cases have higher
CPU at 500 than the restored cases, even though they allocate less.

The remaining superlinear work includes repeated full-session transitions,
validation against a growing graph and repeated materialization of review
and request data. The clean chain still uses 67 calls for 345,356 estimated
input tokens at 500 tasks, versus 34 for 175,607 at 250. Call and input
growth do not predict CPU or working set.

### Where CPU and allocations went

EventPipe recorded allocation ticks and sampled stacks for the six
in-memory sizes in a separate process, including test setup, checks and
execution. Rows are inclusive and overlap. MB are rounded allocation
samples. Stack counts are sample hits, not milliseconds. Different run
lengths, inlining and unresolved frames affect the counts. Use the
untraced table above for planning costs.

| Work on sampled stacks | Before MB | After MB | Before hits | After hits |
| --- | ---: | ---: | ---: | ---: |
| In-memory cases | 24,337 | 10,544 | 94,418 | 34,272 |
| Dataflow validation | 11,843 | 110 | 57,060 | 459 |
| Dataflow index | 11,813 | 73 | 56,763 | 266 |
| Binding identities | 1,780 | 13 | 34,649 | 164 |
| Operation port materialization | 2,482 | 688 | 1,122 | 553 |
| JSON deep clone | 4,175 | 874 | 1,209 | 205 |
| Transactional session round trip | 854 | 865 | 4,273 | 4,575 |
| Plan serialization and candidate hash | 274 | 337 | 645 | 818 |
| Fingerprint computation | 166 | 171 | 1,506 | 1,458 |
| TaskPlanSymbols construction | 734 | 763 | 1,513 | 1,579 |
| Commitment binding index | 10 | 12 | 31 | 41 |
| Review validity and receipt links | 74 | 73 | 163 | 169 |
| Coverage reconstruction | 19 | 19 | 40 | 29 |
| Business projection | 36 | 27 | 129 | 114 |
| Request and context preparation | 672 | 662 | 2,649 | 2,521 |
| Schema generation | 364 | 359 | 2,008 | 1,824 |
| Draft schema | 113 | 109 | 357 | 330 |
| Progress task identity | 3,446 | 3,440 | 9,537 | 9,631 |

The original index repeatedly walked producers unrelated to the read
under validation. Indexing the workflow once per validation and resolving
the referenced sites removed most of those samples. Computing the identity
of an operation no longer materializes every schema. The largest remaining
progress cost includes 2,566 MB under task-node construction. The identity
incorporates behavior, owners and producer identities. Reusing an earlier
value just because a task ID survives an edit would be unsound.

Session serialization and deserialization beneath the transition clone
had 1,111 and 1,045 resolved serializer sample hits respectively after the
change. Many generated serializer frames have no such match. The sparse
profile did not resolve enough separate dependency graph or reachability
frames to estimate their costs reliably. The branch impact probe measures
affected declarations directly.

A separate nine-case forced-recovery trace attributed 1,121 MB and
4,177 hits to the checkpoint callback, including issued-request capture.
Other test-fixture clones, including the restores after advances, showed
558 MB and 2,372 hits. Within the latter, serializer and deserializer
stacks had 1,957 and 594 hits. Production transition clones appeared
separately at 868 MB and 4,272 hits. The timing and allocation tables
exclude profiler overhead.

### Complexity and validation

The Roslyn measurement counts production code only. The compact partials
are a subset of the planning project.

| Scope | Revision | Files | Lines | Source lines | Methods | Decision nodes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Project | b3c45dc1 | 126 | 32,795 | 29,651 | 1,351 | 14,978 |
| Compact | b3c45dc1 | 26 | 11,652 | 10,377 | 472 | 4,887 |
| Project | 38531256 | 126 | 33,037 | 29,851 | 1,357 | 15,070 |
| Compact | 38531256 | 26 | 11,772 | 10,479 | 474 | 4,941 |

The size and decision counts increased. Reading operation identities
directly removes repeated port construction. A per-validation dataflow
index shares the existing workflow facts, and review trials reuse symbols.
The extra code verifies distributed totals, retains applicable scope
interfaces, fits issued contract choices and navigates to original text.
No new planner, persisted cache or parallel workflow representation was
introduced. Reducing the remaining branching and repeat traversals is
still open.

Release built with zero warnings and errors. The two disjoint planning
batches passed 3,947 compatibility and 82 scale tests, including 37
strict execution rows. All 130 integration, 114 selected host and 30
selected runtime tests passed, as did ten scorecard checks and eight
frozen execution fixtures. Release packaging, trimmed self-contained
win-x64 Native AOT publish, smoke and literal comparison passed. The
temporary default-policy trial is separate from those results.

## Earlier five-workflow comparison through b3c45dc1

**Five 500-task workflows passed.** The clean chain, corrected chain,
corrected independent reads, repaired two-block handoff and six-block
fan-out and fan-in used the production incremental coordinator,
compiler, checkpoint recovery, artifact-bound delegated test approval and
in-memory execution. The largest request was a 7,870-token input edit.
All token totals are estimates. No inference ran.

The [historical scale scorecard](https://github.com/GnouGo/GnouGo/blob/b3c45dc10237196a8e5d6adf7d16393f55d3384d/docs/scale-comparison.json) compares production at
`faa8c19f` with `0c57639a`. The chain starts with one indexed obligation,
one selected block, an empty plan, and a known contract in a catalog of 20.
Each advance serializes and restores the session. A scripted reviewer
checks the actual issued argument sequence, including the boundary producer.
The execution oracle checks every invocation and the public result.
Test capacity was 192 calls and 1,500 steps. Ordinary limits of 64 calls
and 300 total steps independently constrain this workload.

The baseline had an 8,000-token generation ceiling. The new runs use
`SmallContext()` with the same ceiling, a lower draft target and 4,000
for navigation. Input includes instructions, schema and the entire envelope.
Baseline totals include dispatched calls only. A rejected review is shown
at its actual prepared size. No execution is credited for that attempt.

| Tasks | Draft max before | Global max before | Input before | Calls before | Verified before |
| ---: | ---: | ---: | ---: | ---: | :--- |
| 1 | 6,671 | 2,957 | 9,628 | 2 | Yes |
| 5 | 6,671 | 3,981 | 10,652 | 2 | Yes |
| 10 | 6,673 | 3,744 | 15,276 | 3 | Yes |
| 20 | 6,673 | 4,024 | 20,440 | 4 | Yes |
| 40 | 6,673 | 4,234 | 30,490 | 6 | Yes |
| 80 | 6,673 | 5,154 | 56,600 | 11 | Yes |
| 160 | 6,674 | 7,060 | 109,203 | 21 | Yes |
| 250 | 6,674 | 9,221 rejected | 162,971 | 32 | No |
| 500 | 6,674 | 15,221 rejected | 320,110 | 63 | No |

| Tasks | Selection max | Draft max | Local review max | Global review max | Repair max | Total input tokens | Model calls | Final review passed | Execution verified |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :--- | :--- |
| 1 | — | 6,211 | — | 2,957 | — | 9,168 | 2 | Yes | Yes |
| 5 | — | 6,211 | — | 3,981 | — | 10,192 | 2 | Yes | Yes |
| 10 | — | 6,212 | — | 3,744 | — | 14,815 | 3 | Yes | Yes |
| 20 | — | 6,212 | — | 4,024 | — | 19,979 | 4 | Yes | Yes |
| 40 | — | 6,212 | — | 4,234 | — | 30,029 | 6 | Yes | Yes |
| 80 | — | 6,212 | — | 5,154 | — | 56,139 | 11 | Yes | Yes |
| 160 | — | 6,214 | — | 7,060 | — | 108,743 | 21 | Yes | Yes |
| 250 | — | 6,214 | — | 7,261 | — | 175,612 | 34 | Yes | Yes |
| 500 | — | 6,214 | — | 7,261 | — | 345,365 | 67 | Yes | Yes |
| 5, two blocks | 2,673 | 7,188 | 3,615 | 4,124 | 7,261 | 34,969 | 7 | Yes | Yes |
| 500, two blocks | 2,800 | 7,368 | 7,055 | 7,250 | 7,828 | 391,365 | 75 | Yes | Yes |
| 20, six blocks | 3,343 | 7,603 | 3,813 | 4,378 | — | 79,253 | 17 | Yes | Yes |
| 500, six blocks | 3,352 | 7,621 | 6,413 | 7,534 | — | 452,700 | 80 | Yes | Yes |
| 20, wrong producer | — | 6,212 | — | 4,556 | 7,694 | 32,469 | 6 | Yes | Yes |
| 500, wrong producer | — | 6,214 | — | 7,261 | 7,870 | 358,707 | 69 | Yes | Yes |
| 500, independent reads | — | 7,251 | — | 6,922 | 7,610 | 492,420 | 69 | Yes | Yes |

An uncalled phase has a dash. The small two-block run locally reviews four
lookups before selecting the handoff. Its final consumer uses a technically
compatible earlier record. The reviewer observes the mismatch on the wire,
requests the specific input correction and then checks composition again.
All three large edits change only the last invocation. Each reuses three spans.
Removing a prior verdict blocks artifact approval.

At 500 tasks the two-block test locally reviews 499 links in four calls.
The first run failed the producer visibility check. The new block had seen
the first interface page without the actual last producer. After prioritizing
the named dependency, all ten interrupted requests (four local, five global,
one correction) resumed byte for byte and dispatched once. The local review
records remained identical and valid after correcting the final input.

The six-block test starts from a single seed. Four independent paths of
122, 123, 125 and 126 reads lead to a three-step join. First attempts at
20 and 500 tasks stopped at the join because the response grammar omitted
its optional second input. The contribution now offers the exact remaining
scalar port on a small contract. The draft must see all four terminal
producers. Five selections, 66 drafts, five local reviews and four global
reviews completed the large case. The execution oracle computes the
expected argument sequence and result separately from the task graph.

At 250 and 500 tasks the clean chains took 32 and 63 drafts plus two and
four global reviews. Input grew 1.97 times. Repeated independent calls used
a wider contribution grammar than linked successors. These measurements
cannot establish provider quality, latency or actual inference cost.

The largest clean chain used 63 productive calls and no administrative
calls. Median / P95 / maximum draft input was 5,069 / 5,069 / 6,214,
and review input was 7,081 / 7,261 / 7,261. Four reviews used 25,715
tokens, 7.4% of total input. A defect added one edit and one further
composition review. None of the 16 strict execution cases had a failed
admission, false completion or premature stop.

| Unrelated checkpoints | Business selection before → after | Implementation before → after |
| ---: | ---: | ---: |
| 5 | 3,329 → 3,117 | 4,174 → 3,892 |
| 20 | 6,996 → 3,120 | 4,283 → 4,000 |
| 50 | 14,336 → 3,120 | 4,283 → 4,000 |
| 80 | 21,676 → 3,120 | 4,283 → 4,000 |
| 160 | 41,289 → 3,123 | 4,283 → 4,000 |
| 500 | 124,702 → 3,123 | 4,283 → 4,000 |

These are separate projection probes with fixed dependencies. The final
requests grew by 6 and 108 tokens. They do not prove construction of 500
independently reviewed responsibilities.

| Chain tasks | Process CPU seconds before → after | Allocated MB before → after | Session bytes before → after |
| ---: | ---: | ---: | ---: |
| 80 | 15.42 → 2.16 | 513 → 502 | 413,983 → 414,458 |
| 160 | 8.56 → 5.14 | 1,553 → 1,573 | 791,858 → 792,324 |
| 250 | 19.73 → 11.56 | 2,829 → 3,625 | 662,729 → 1,236,379 |
| 500 | 69.52 → 48.94 | 10,198 → 13,083 | 1,290,439 → 2,441,332 |

The snapshots stop at failure or FinalReview. Process deltas include the
test runner, repeated checkpoint clones and recovery, exclude execution,
and are sensitive to test order and concurrent test classes. Allocations
are cumulative. Restoring a growing session on every advance remains costly.
The harness attributes requests and bytes to phases. It measures CPU,
allocations and storage once per scenario because an advance can cross
several phases without dispatching a request.
The two largest baselines stopped before persisting a completed review.
Doubling from 250 to 500 tasks multiplied CPU by 4.2 and allocated bytes
by 3.6. The table below reports decimal GB of cumulative allocations.
Peak resident memory was not measured.

| Other 500-task cases | Process CPU seconds | Allocated GB | Session bytes |
| --- | ---: | ---: | ---: |
| Corrected chain | 74.19 | 17.27 | 2,477,286 |
| Independent reads | 45.38 | 13.44 | 2,426,095 |
| Two-block handoff | 74.92 | 18.43 | 2,844,552 |
| Six-block fan-out and fan-in | 107.70 | 14.48 | 2,896,867 |

### Limits of the strict run

* The strict profile is opt-in. A universal-default experiment failed 390 of
  3,979 compatibility tests. Many existing discovery and repair grammars
  still need work. The single-task limit probes passed at 4,096 (512 output),
  8,192, 12,288, 16,384 and general defaults, with maxima of 4,047, 6,671,
  8,926, 8,926 and 8,926. A separate fresh-session default draft reached
  9,826. The strict profile therefore has a narrower demonstrated scope.
* The fixture suite separately exercises groups, controls, collections,
  fan-in and cleanup. No 500-task result is claimed for arbitrary nested
  controls, broad fan-in, 500 public outputs or hundreds of original clauses.
  Mandatory cross-cutting context can still fail admission. A review evidence
  follow-up uses the captured review policy. A separate 4,000-token retrieval
  maximum has not been demonstrated.
* Reuse covers a contiguous unchanged prefix of simple plans. Repairs early
  in an ordered traversal or changes to shared assumptions may trigger wider
  review. The linked records prove which decisions occurred. Semantic quality
  still depends on the reviewer. Arbitrary nonlocal invariants can require
  further exact evidence.
* Final composition groups declarations by scope, phase, kind, operation
  and group. The number of distinct combinations, original clauses, scope
  interfaces and outputs can itself grow. Extending this result to wide
  workflows requires separate coverage for these items and their interactions.
  Discarding rows to meet the ceiling would lose review authority.
* The earlier convergence detector and shared stalled-work presentation
  remain in use. The long runs show continued productive work. They say
  little about a model alternating between unrelated administrative actions.
  Existing cycle and recovery tests remain separate from these measurements.

Run `python scripts/measure-incremental-planner.py scale` for the detailed
scorecard. `compare-scale` uses the saved pre-change TRX files described in
the benchmark README. Keep full measurements and raw logs local.

### Validation and production complexity

The Release solution build completed with zero warnings and errors.
All 3,995 planning tests and 130 integration tests passed. The focused
offline runs passed 114 host tests and 30 Flow tests. No .NET tests in
these runs were skipped. Eight Python qualification tests passed. All
eight frozen deliverables verified separately. The 48-test measurement
run overlaps the planning suite. The final planning run also checked
recovery of exact pending calls, unchanged declarations outside the patch,
missing review receipts and unresolved targets across review boundaries.
Release packaging, the trimmed win-x64 Native AOT publish, normal native
smoke and native literal comparison all succeeded.

The updated measurements at `0c57639a` include three additional
multi-block cases. All 16 execution rows
matched the compact scorecard, including their phase maxima and call counts.

| Production scope | Files | Lines | Nonblank, excluding line comments | Methods | Decision nodes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Planning, PR base `74a69f71` | 126 | 32,361 | 29,297 | 1,335 | 14,752 |
| Planning, before scale work `faa8c19f` | 126 | 32,489 | 29,382 | 1,347 | 14,810 |
| Planning, first pass `3aab9ec4` | 126 | 32,772 | 29,634 | 1,351 | 14,962 |
| Planning, multi-block `0c57639a` | 126 | 32,795 | 29,651 | 1,351 | 14,978 |
| Compact partials, PR base | 26 | 11,488 | 10,245 | 468 | 4,783 |
| Compact partials, before scale work | 26 | 11,577 | 10,313 | 472 | 4,851 |
| Compact partials, first pass | 26 | 11,629 | 10,360 | 472 | 4,871 |
| Compact partials, multi-block | 26 | 11,652 | 10,377 | 472 | 4,887 |

`scripts/measure-planner-source.cs` measured the planning project.
The partials are a subset. The Core phase policy factory adds seven
lines outside this count. Since `faa8c19f`, Git reports 339 production
additions and 26 deletions. The multi-block follow-up added 23 of those
lines and 16 decisions in `OfferContribution`. The complexity reduction
goal remains open. Review target selection now groups identifiers once
and action presentation already indexed consumed ports. The new receipt,
pagination and correction checks increased branching. Repeated recovery,
symbol indexing and candidate hashing still merit profiling.

## Earlier adaptive comparison

The [compact scorecard](adaptive-comparison.json) compares the planner at
`b9458214` (unchanged through `3ce7f0af`) with `e69551ba`. Earlier PR and
historical consultation figures use different populations. No inference ran.
All operations, judgments and approvals below are scripted tests.

### Complete requests

The same 50 tests produced 212 scripted exchanges on each side, including
2 explicit evidence or navigation calls. The totals fell from
1,696,636 estimated input tokens and 4,926,907 bytes to
1,263,548 estimated input tokens and 3,627,634 bytes (25.5% less input).
This includes recovery and alternate-state checks within individual tests.
On each side 26 cases reached artifact-bound approval and verified execution.
These comprise one fresh greeting, nine packaging variants and 16 chains.
Two prepared repair cases independently checked execution after renewed
FinalReview without an approval command. The rest test intermediate states.

| Phase | Calls each | Before median / P95 / max | After median / P95 / max | After total | After schema bytes % |
| --- | ---: | ---: | ---: | ---: | ---: |
| discovery | 6 | 3,170.0 / 5,168 / 5,168 | 3,173.0 / 5,171 / 5,171 | 22,718 | 42% |
| draft | 119 | 9,934 / 14,359 / 15,118 | 5,069 / 14,361 / 15,121 | 902,201 | 53% |
| global_judge | 33 | 3,366 / 5,528 / 7,060 | 3,366 / 5,154 / 7,060 | 117,076 | 15% |
| implementation | 24 | 4,798.5 / 5,933 / 5,961 | 4,801.5 / 5,936 / 5,964 | 110,976 | 34% |
| intent | 6 | 3,256.0 / 3,256 / 3,256 | 3,256.0 / 3,256 / 3,256 | 19,012 | 59% |
| local_judge | 6 | 2,996.0 / 3,996 / 3,996 | 2,996.0 / 3,996 / 3,996 | 19,976 | 15% |
| select | 13 | 2,428 / 2,428 / 2,428 | 2,428 / 2,428 / 2,428 | 31,300 | 38% |
| replan | 5 | 7,175 / 9,606 / 9,606 | 7,175 / 9,606 / 9,606 | 40,289 | 31% |

Inputs use the coordinator's serialized admission estimate. Scripted response
bytes are measured after wire conversion. Output estimates exclude the fixed
request allowance. Their median, nearest-rank P95 and maximum were
122.5, 711, 743 before and 122.5, 704, 735 after. The scorecard gives both
distributions by phase. No identical addressed evidence values repeated within
one adapter. This narrow counter misses other context repetition. Null means
unobserved.

The schema was the largest single component outside review, where instructions
dominated. The draft schema total fell by 1,001,391 bytes. Broad menus for the
equivalent capability layouts still drove the upper tail. Implementation and
discovery instructions were eight bytes longer per call in this checkout.
The implementation median still exceeds 4,000. The largest typed repair
remained at 9,606. No threshold was raised.

### Approved and executed chains

All 16 runs on each side reached FinalReview, approved the exact artifact and
executed it in memory. The oracle checked every invocation and the final string.
The current run uses a delegated test receipt. Each case starts with a selected
obligation and resolved contracts. Each advance crosses a serialization boundary.
The default rows count admitted contributions plus one global judgment.

| Tasks | Catalog | Calls | Total input before | Total input after | Max later draft | Global judge |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 5 | 1 + 1 | 11,883 | 11,883 | — | 2,957 |
| 5 | 20 | 1 + 1 | 12,907 | 12,907 | — | 3,981 |
| 10 | 50 | 2 + 1 | 24,192 | 17,530 | 4859 | 3,744 |
| 20 | 100 | 3 + 1 | 32,450 | 22,694 | 4884 | 4,024 |
| 40 | 5 | 5 + 1 | 52,256 | 32,744 | 4932 | 4,234 |
| 40 | 100 | 5 + 1 | 52,256 | 32,744 | 4932 | 4,234 |
| 80 | 20 | 10 + 1 | 102,708 | 58,854 | 5063 | 5,154 |
| 160 | 100 | 20 + 1 | 203,962 | 111,457 | 5069 | 7,060 |

Across all 16 cases, input fell from 573,154 to 381,353
(33.5%). Each run closed one obligation and bound one verified result.
No observed false completion, premature stop or admission failure occurred in
this slice. One task with five operations also passed at 4,096 (512 output),
8,192, 12,288 and 16,384 input tokens. This does not establish feasibility
for large chains at those smaller limits.

### Decision boundaries and failures

* With one dependency fixed and 5, 50 and 500 independent checkpoints,
  implementation selection measured 5,122 / 15,765 / 123,282 then 4,174 / 4,283 / 4,283.
  This constructs a projection, without counting it as a planning success.
* In three matched populated catalogs, exposing one exact successor page after
  abandonment eliminated 3 of 3 avoidable reads. Calls went from 12 to 9
  and input from 50,923 to 38,900. Each selected the same operation, with no
  accepted checkpoint. An explicit subsequent directory read did not reopen
  the exhausted search. Changed or incomplete discovery remained selectable.
  Cold catalogs of 5, 20, 50 and 100 each required one semantic source choice.
* The 27 single-task contributions used 359,172 then 117,706 tokens.
  They delivered no obligation. Technical progress kept the chain possible.
  The churn control excluded an unchanged unproductive search after restart.
* Nine packaging and fragment-size combinations verified equivalent results and cleanup for three inputs
  each. Two late corrections passed renewed global review and execution. Both
  restricted variants withheld the edit. Repeated unchanged patches produced
  feedback on the original value. A separate interrupted diamond restored six
  then three task definitions. These scoped checks include prepared plans and
  are separate from planning success. Frozen fixtures test execution only.

### Scope and limits

Intent, business ownership, choice of source, operation, binding, public return,
review and correction need semantic decisions. The host resolves exact references,
continues selected pages, reuses pinned receipts and checks types, scope, coverage
and authority. Shorter offers keep explicit navigation for other work. A target
known only after selection cannot be prefetched as a fact about intent.

The implementation view filters accepted results before rendering them. The
business chooser can still need a wide set of possible dependencies. Local
review keeps transitive executable provenance and cleanup. Global review
still examines cross-block composition, using lossless repeated rows when
possible. Stale reviews cannot authorize changed behavior. Indivisible evidence
can still yield `CONSTRUCTION_REVIEW_INCONCLUSIVE`. Full first-draft grammars,
multiple choices and typed correction contracts still exceed the experimental
targets in some cases. No ceiling changed. Scripted runs establish neither
model quality nor universal convergence.

### Production structure

`scripts/measure-planner-source.cs` counts method declarations and syntax
decisions across the planning project, excluding build outputs.

| Scope | Files | Lines | Methods | Decisions |
| --- | ---: | ---: | ---: | ---: |
| Planner before | 126 | 32,459 | 1,344 | 14,807 |
| Planner after | 126 | 32,489 | 1,347 | 14,810 |
| Compact partials before | 26 | 11,548 | 471 | 4,833 |
| Compact partials after | 26 | 11,577 | 472 | 4,851 |

The change added 189 and removed 159 production lines. It removed duplicate
schema traversal, parsing and repair slot computation but missed the net
complexity reduction goal. The five largest methods stayed at 206 decisions
for Preflight, 170 for Validate, 163 for Contracts, 155 for DirectCheckedValues
and 147 for AdvanceAsync. In construction, OfferContribution grew from 112
to 116, tying DraftSchema. The next three stayed at 86 for ExtensionFindings,
78 for PresentSupportingEvidence and 77 for Context. Both versions have two
authoring entry points, an inline extension and a staged draft. They share
TaskPlan contribution validation, checkpoint acceptance and review.

### Validation

The Release solution build reported zero warnings and errors. All 3,976
planning tests, 130 integration tests, 114 selected offline server tests,
eight frozen execution fixtures and eight Python checks passed. Release
packaging, Windows x64 Native AOT publish and both native smoke modes passed.
After extending the approval oracle, all 50 measured cases passed again.
The 32 supplemental baseline cases used the same tests with the original
binary and matched the original phase measurements. The two 27-step/churn
variants retain their original baseline wire measurements only. The rejection
identity test makes no dispatch.

### Reproduction

Run `python scripts/measure-incremental-planner.py before` at the instrumented
baseline and `python scripts/measure-incremental-planner.py after` after the edit.
Reprocess an older TRX with `before --summarize` using the current script.
Use `compare` to generate the compact comparison. Detailed JSON and TRX stay
under `artifacts/local-planner`. The two additional probe sets use detailed
console output with `GNOUGO_OFFLINE_MEASURE=1` and the filters
`LocalRequestWithIndependentCheckpoints` and `ConvergencePopulatedSearch`.
Pass their logs to `--summarize --probes PATH` on each side. The initial probes
recorded the missing page and issued the read. The new regression assertions
require the page to be present. The optional `--observations PATH` accepts a
supplementary TRX only when all per-phase measurements agree.
