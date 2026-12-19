# Incremental planner qualification

## Strict scaling through 500 tasks

**Five 500-task workflows passed.** The clean chain, corrected chain,
corrected independent reads, repaired two-block handoff and six-block
fan-out and fan-in used the production incremental coordinator,
compiler, checkpoint recovery, artifact-bound delegated test approval and
in-memory execution. The largest request was a 7,870-token input edit.
All token totals are estimates. No inference ran.

The [scale scorecard](scale-comparison.json) compares production at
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
