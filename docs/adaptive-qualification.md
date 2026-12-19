# Incremental planner qualification

The [compact scorecard](adaptive-comparison.json) compares the planner at
`b9458214` (unchanged through `3ce7f0af`) with `e69551ba`. Earlier PR and
historical consultation figures use different populations. No inference ran.
All operations, judgments and approvals below are scripted tests.

## Complete requests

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

## Approved and executed chains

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

## Decision boundaries and failures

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

## Scope and limits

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

## Production structure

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

## Validation

The Release solution build reported zero warnings and errors. All 3,976
planning tests, 130 integration tests, 114 selected offline server tests,
eight frozen execution fixtures and eight Python checks passed. Release
packaging, Windows x64 Native AOT publish and both native smoke modes passed.
After extending the approval oracle, all 50 measured cases passed again.
The 32 supplemental baseline cases used the same tests with the original
binary and matched the original phase measurements. The two 27-step/churn
variants retain their original baseline wire measurements only. The rejection
identity test makes no dispatch.

## Reproduction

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
