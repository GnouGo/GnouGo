# Incremental planning on Apple Silicon

**Draft qualification, 29 December 2026.** The baseline was `e67ff880` on
PR #123. The final paired comparison uses `a2537961` on the same Mac.
The later targeted runs D2 and F use `96d8ceda`. They are reported
separately so the original matched matrix stays intact.
No remote inference, paid provider, new financial reservation policy, model
download, production capacity increase or production auto-approval was used.
Keep both model defaults unchanged pending successful business delivery
and repeatable final review.

**15/44 ordinary trials reached independently verified execution**, up
from 0/44. All 15 were arithmetic. Qwen 4 delivered 9/22 and Qwen 3.6
delivered 6/22. No business case or 500-task live trial completed.
The [ordinary comparison](#ordinary-cold-and-warm-comparison) and the
[targeted follow-up](#targeted-follow-up-after-the-ordinary-comparison)
use different builds.

The export contains 44 historical and 213 fresh trials across development
and qualification. The new trials made 1,525 physical planning calls with
zero adjacent identical bodies, 46 pre-dispatch refusals and a maximum
admitted estimate of 7,999. Combining these batches would mix code
versions, case weights and capacity settings. Use E for paired results.

## How to read the measurements

* [Trial CSV](mac-incremental.csv) contains the original 44 rows, every
  development attempt and the new 44 matched trials. [Request CSV](mac-incremental-calls.csv)
  includes pre-dispatch refusals with a blank physical call number.
  [Scale JSON](mac-incremental-scale.json) covers the deterministic suite.
* Compare `batch=baseline` against `batch=e` by case, model and start.
  The two groups use ordinary limits of 64 planning calls and 300 graph
  nodes. The C series uses 512 calls and 5,000 nodes, only for isolated
  large arithmetic. Both retain the lower applicable phase limits, the
  strict 7,999 estimated-token ceiling and the existing conservative estimator.
* Ready means the planner reached final review with a compiled artifact.
  A favorable business verdict can still be wrong. Separate columns record
  test approval, successful runtime completion and independent verification.
  Only exact synthetic fixtures were eligible for automatic test approval.
  Business cases remained planning-only. A missing measurement is blank.
* Every trial starts a fresh protected Server session in a new private home.
  Cold unloads the model. Warm starts another trial on the loaded deployment.
  No prior response is supplied. Caches, model randomness, other local tests
  and thermal effects can influence timings. Repeated trials are observations
  on a single machine, with no claim of statistical independence of timings.
* Complete estimates include the serialized envelope, identifiers, settings,
  instructions, tools, contracts, context, evidence, diagnostics and schema.
  Maxima and nearest-rank p95 use admitted requests. Proposed refusals are
  separate. The schema check runs first. An oversized request that also
  fails strict validation counts as one schema refusal. Separate input
  refusals include violations of lower phase limits. Native token counts and measured nanosecond rates come from
  Ollama. Missing usage is excluded from observed totals and rates. Compare
  `reportedCalls` with `planningCalls` before using a total.
* `callsPerTask` uses tasks accepted at termination. `tasksPerContribution`
  counts nonempty accepted checkpoints. Both ratios are undefined when
  their denominator is zero. `repeatedBodies` compares consecutive physical
  request digests within one trial. `repeatedDiagnostics` counts repeated
  codes in the recorded diagnostic sequence. `effectiveCorrections` counts
  transition groups signaling an effective correction. `nonproductiveCalls`
  counts groups ending with a positive nonproductive-call streak.
  `consultations` and `rollbacks` come from the host. A review can span
  several calls and include a request for evidence.
* `cpuMs` is process CPU of the benchmark host through verification.
  `peakMemoryBytes` is sampled aggregate Ollama RSS. It can miss GPU storage
  and double-count shared pages. Swap is system-wide. Neither measure is
  comparable to managed bytes allocated during the scripted planning loop.
  The old CSV contains only some final schema estimates and no host CPU
  or transition signals. Do not interpret missing observations as zeros.

## Reproduced baseline

The [original trial CSV](mac-ollama.csv) and [original call CSV](mac-ollama-calls.csv)
are unchanged. Filtering both to thinking off gives 44 stops, 233 physical
calls, zero ready plans, zero accepted tasks at stop and zero executions.
Of these calls, 143 indexed intent, 12 selected a block, 68 selected an
implementation, seven drafted, two replanned and one performed local review.
No global review occurred. All 61 adjacent identical bodies in 27 trials
were intent requests, taking 268,617 ms. There were 16 trials with
`CONSTRUCTION_SOURCE_COVERAGE`, 12 with `PROPOSAL_ACTION_INVALID` and
12 input refusals. Among the nine refused draft or replan estimates with
component data, schemas took 52.0–77.6%. One interrupted stream has no
terminal token usage. The 232 observed calls used 235,587 input tokens
and generated 126,729 tokens. Retain the [original controls](mac-ollama-controls.csv)
and the [original report](mac-ollama.md) for the other reasoning experiment.

## Environment and scope

The Apple M5 Pro has 48 GiB of unified memory. Ollama 0.40.26 served only
`127.0.0.1:11434` with cloud disabled, one loaded deployment, one request
at a time and 32,768 effective context tokens. The native controls verified
both digests, the context and disabled thinking. Cold, warm, nonstreaming,
nested and recursive responses passed on both models. The deliberate
output-limit probes ended with length stops, and the tool-format probes
passed without invoking tools. Later trials record the loaded context
directly. The baseline and earliest runs use the native control reading.

| Tag | Installed digest |
| --- | --- |
| `qwen4:35b-a3b-nvfp4` | `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0` |
| `qwen3.6:35b` | `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba` |

The verifier checks the unchanged prompt, every task including unused fields,
the initial value, operands and previous-result ports, the single public
return, generated graph and compiled step identities. A matching receipt
binds tenant, session, revision, obligations and artifact hash. Approval
goes through the normal endpoint and is checked again. Only the set executor
is registered for these isolated runs. The verifier checks each observed
intermediate integer and the final total. The first verified development
runs (A3–A8 and C1–C4) used the independent runtime oracle and recorded
step counts. They did not retain the integer arrays for a second offline
check. From A9 onward the small runs, E and F also retain observed integer
traces privately for independent Python scoring. There were no execution
model calls. No Amazon.fr visit, presentation publication, repository review,
message or other external business action took place. The DeckCraft CLI
was unavailable. Its headless integration check remains skipped.

## Ordinary cold and warm comparison

Out of 44 ordinary trials, 15 reached final review with a compiled artifact,
15 were approved, 15 ran and 15 passed the independent oracle.
These executions verified 797 ordered intermediate results.
The original comparison was 0/44 in every one of these categories.
Each table entry below covers one cold and one warm trial. The trial CSV
gives individual outcomes and reasons, including those for the early stops.

| Frozen case | Qwen 4 ready | Qwen 4 verified | Qwen 3.6 ready | Qwen 3.6 verified |
| --- | --- | --- | --- | --- |
| sum-1 | 0/2 | 0/2 | 2/2 | 2/2 |
| sum-5 | 2/2 | 2/2 | 1/2 | 1/2 |
| sum-10 | 2/2 | 2/2 | 2/2 | 2/2 |
| sum-20 | 1/2 | 1/2 | 1/2 | 1/2 |
| sum-50 | 0/2 | 0/2 | 0/2 | 0/2 |
| sum-100 | 2/2 | 2/2 | 0/2 | 0/2 |
| sum-250 | 2/2 | 2/2 | 0/2 | 0/2 |
| sum-500 | 0/2 | 0/2 | 0/2 | 0/2 |
| amazon | 0/2 | 0/2 | 0/2 | 0/2 |
| deckcraft | 0/2 | 0/2 | 0/2 | 0/2 |
| code-local | 0/2 | 0/2 | 0/2 | 0/2 |

| Observation | Baseline Q4 | Final Q4 | Baseline Q3.6 | Final Q3.6 |
| --- | --- | --- | --- | --- |
| Ready | 0/22 | 9/22 | 0/22 | 6/22 |
| Verified | 0/22 | 9/22 | 0/22 | 6/22 |
| Accepted tasks | 0 | 1646 | 0 | 1647 |
| Planning calls | 118 | 291 | 115 | 282 |
| Calls per accepted task | — | 0.18 | — | 0.17 |
| Accepted tasks per contribution | — | 7.8 | — | 7.84 |
| Corrections | 74 | 4 | 69 | 6 |
| Consultations | 26 | 1 | 27 | 0 |
| Rollbacks | 0 | 0 | 0 | 0 |
| Local review calls | 0 | 0 | 1 | 0 |
| Global review calls | 0 | 37 | 0 | 25 |
| Input refusals | 10 | 7 | 2 | 6 |
| Schema refusals | 0 | 1 | 0 | 3 |
| Other refusals | 0 | 0 | 0 | 0 |
| Known length stops | 1 | 1 | 4 | 2 |
| Repeated bodies | 33 | 0 | 28 | 0 |
| Time on repeats (ms) | 121304 | 0 | 147313 | 0 |
| Estimated p95 / max | 5,513 / 7,957 | 4,410 / 6,278 | 7,649 / 7,993 | 4,875 / 5,967 |
| Max observed input | 2,431 | 3,956 | 2,103 | 3,545 |
| Observed input | 125,235 | 211,154 | 110,352 | 178,173 |
| Observed output | 39,481 | 39,707 | 87,248 | 56,426 |
| Observed total | 164,716 | 250,861 | 197,600 | 234,599 |
| Planning (s) | 569.3 | 707.1 | 763.2 | 672.0 |
| Execution (s) | — | 3.50 | — | 1.56 |
| Peak Ollama RSS (GiB) | 23.42 | 26.33 | 22.74 | 23.64 |
| Peak swap (MiB) | 3.19 | 5542.75 | 3.19 | 5294.62 |

Call and token totals include unsuccessful attempts. Successful larger workflows
spend more cumulative work than early stops. Ratios divide totals across
the entire matrix, including work on failures. The old Qwen 3.6 usage total
is a lower bound. Global review calls include intermediate span verdicts.

## Request sizes and failures

| Cases | Phase | Dispatched | p95 | Max | Schema max | Refused | Refusal max |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1–10 | draft | 16 | 1,140 | 1,140 | 281 | 0 | — |
| 1–10 | global_judge | 12 | 4,011 | 4,011 | 508 | 0 | — |
| 1–10 | intent | 12 | 1,264 | 1,264 | 324 | 0 | — |
| 1–10 | replan | 2 | 2,630 | 2,630 | 348 | 0 | — |
| 20–500 | draft | 417 | 1,141 | 1,144 | 281 | 1 | 8,203 |
| 20–500 | global_judge | 50 | 5,883 | 6,278 | 706 | 0 | — |
| 20–500 | implementation | 1 | 4,214 | 4,214 | 1,351 | 0 | — |
| 20–500 | intent | 21 | 1,264 | 3,410 | 1,613 | 0 | — |
| 20–500 | select | 1 | 2,852 | 2,852 | 845 | 0 | — |
| 20–500 | replan | 3 | 2,143 | 2,143 | 335 | 5 | 15,401 |
| Business | discovery | 1 | 5,924 | 5,924 | 2,638 | 1 | 6,003 |
| Business | draft | 0 | — | — | — | 7 | 10,544 |
| Business | implementation | 9 | 5,986 | 5,986 | 1,696 | 3 | 6,843 |
| Business | intent | 17 | 5,742 | 5,742 | 1,613 | 0 | — |
| Business | select | 11 | 4,217 | 4,217 | 899 | 0 | — |

For Qwen 4, terminal outcomes outside the verified set were 7 × MODEL_INPUT_LIMIT, 2 × REPLAN_NO_PROGRESS, 2 × CONSTRUCTION_REVIEW_ALLOWANCE, 1 × MODEL_SCHEMA_INVALID, 1 × CONSTRUCTION_REVIEW_INCONCLUSIVE.
For Qwen 3.6, terminal outcomes outside the verified set were 6 × MODEL_INPUT_LIMIT, 3 × MODEL_SCHEMA_INVALID, 3 × REPLAN_NO_PROGRESS, 2 × CONSTRUCTION_REVIEW_ALLOWANCE, 1 × MODEL_OUTPUT_LIMIT, 1 × CONSTRUCTION_REVIEW_INCONCLUSIVE.

## What changed in the paired trials

All 15 favorable final reviews reached compilation, approved execution and
independent verification. The success rate was 15/32 for arithmetic and
0/12 for business planning. The 3,293 accepted tasks include unfinished
prefixes. Only 797 tasks ran. Both models completed the ten-task case
twice. The small repeated series below reached 45/60 verified executions.
One additional artifact in that series passed review and failed the oracle
before approval. Only Qwen 4 on five tasks reached ten successes in a row.

* Adjacent repeated bodies fell from 61 to zero. Terminal records contain
  no `CONSTRUCTION_SOURCE_COVERAGE` or `PROPOSAL_ACTION_INVALID`. Earlier
  coverage errors did occur. Inspection of the actual correction requests
  identified four recoveries after coverage failures (Amazon Q4 cold,
  DeckCraft Q4 cold and Q3.6 warm, SlimFaas Q3.6 cold) and one after a
  required default was missing (Amazon Q3.6 warm). All five advanced beyond
  intent on changed inputs. All five later failed. An additional sum-20
  Q4 call opened detailed indexing without a rejection.
* The host recorded ten replans, ten repeated diagnostic occurrences,
  58 groups ending in a nonproductive streak, one evidence consultation and
  no rollbacks. No transition carried the narrower `effective_correction`
  signal. That counter does not capture the five intent recoveries. The
  historical receipts lack equivalent intermediate logs. Ratios based on
  accepted tasks include work that never reached approval.
* There were 573 physical calls, up from 233. They consumed 389,327
  observed input tokens and generated 96,133. The prior 232 complete
  receipts totalled 362,316 tokens. The new total was 485,460. Planning
  took 1,379.1 seconds and approved execution took 5.06 seconds in aggregate.
  Peak system swap exceeded 5 GiB during concurrent local validation.
  These data do not establish lower cumulative cost or lower peak memory.
* Complete admitted estimates peaked at 6,278 with p95 of 4,565. For 1–10
  tasks no separate selection or implementation request was necessary.
  The intent, draft, repair and review maxima were 1,264, 1,140, 2,630 and
  4,011. The largest small draft schema used 281 estimated tokens.
  The ceiling held across all recorded experiments, including early trials.
* Seven business drafts never passed admission. The proposed schema
  components alone used 4,385–6,010 estimated tokens. Four failed strict
  schema validation, including three also above the phase limit. Three
  failed the input check. Three implementation requests and one discovery
  request exceeded lower phase limits. The remaining business case exhausted
  the intent output allowance. Arithmetic corrections also remain expensive,
  reaching 15,401 proposed tokens. No refused request was dispatched.
* A correct one-step candidate was rejected for using a fixed operand
  instead of a loop variable. Another verdict questioned functional
  composition despite observing the right results for all five steps.
  At 50 tasks the first review page showed positions 1–32 beside 49 and 50
  to expose the actual caller result. Both deployments interpreted some
  supporting rows as evidence of missing work. All four stopped with 48
  accepted tasks. Qwen 4 verified 100 and 250 twice each. Qwen 3.6 stopped
  at 96 and 248 respectively. In all four 500-task ordinary trials the
  remaining allowance could no longer cover the draft and mandatory review
  after 51 calls. Each stopped at 400 accepted tasks with
  `CONSTRUCTION_REVIEW_ALLOWANCE`. The expanded series below is separate.

## Focused real-model runs

The repeated small-case series combines A9–A12 and the comparable
cases in E. Each row has ten fresh trials per model, five cold and five
warm. The correction message changed after A10. These are observed
successes, with no substitution of successful reruns.

| Synthetic case | Qwen 4 verified | Qwen 3.6 verified |
| --- | --- | --- |
| sum-1 | 6/10 | 5/10 |
| sum-5 | 10/10 | 8/10 |
| sum-10 | 9/10 | 7/10 |

The expanded series below includes **every** C attempt, including early
versions. Sample counts differ between
sizes and deployments. An accepted prefix or a complete-looking draft
receives no execution credit.

| Expanded | Qwen 4 ready | Qwen 4 verified | Qwen 3.6 ready | Qwen 3.6 verified |
| --- | --- | --- | --- | --- |
| sum-20 | 3/3 | 3/3 | 1/3 | 1/3 |
| sum-50 | 1/1 | 1/1 | 1/1 | 1/1 |
| sum-100 | 1/2 | 1/2 | 1/3 | 1/3 |
| sum-250 | 1/1 | 1/1 | 1/2 | 0/2 |
| sum-500 | 0/2 | 0/2 | 0/1 | 0/1 |

| Batch | Trials | Ready | Ran | Verified | Calls | Refusals | Repeats | Max admitted |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| baseline | 44 | 0 | 0 | 0 | 233 | 12 | 61 | 7,993 |
| a1 | 4 | 0 | 0 | 0 | 25 | 1 | 0 | 4,751 |
| a2 | 12 | 5 | 0 | 0 | 53 | 2 | 0 | 5,804 |
| a3 | 12 | 8 | 8 | 8 | 44 | 2 | 0 | 7,156 |
| a4 | 12 | 5 | 3 | 3 | 58 | 4 | 0 | 7,979 |
| a5 | 12 | 12 | 12 | 12 | 40 | 0 | 0 | 3,913 |
| a6 | 12 | 10 | 9 | 9 | 42 | 1 | 0 | 3,913 |
| a7 | 12 | 10 | 10 | 10 | 41 | 0 | 0 | 5,263 |
| a8 | 12 | 10 | 10 | 10 | 41 | 1 | 0 | 3,913 |
| a9 | 12 | 10 | 10 | 10 | 40 | 0 | 0 | 4,011 |
| a10 | 12 | 9 | 8 | 8 | 46 | 1 | 0 | 7,986 |
| a11 | 12 | 9 | 9 | 9 | 43 | 0 | 0 | 7,827 |
| a12 | 12 | 9 | 9 | 9 | 43 | 0 | 0 | 4,011 |
| c1 | 4 | 2 | 2 | 2 | 28 | 2 | 0 | 7,999 |
| c2 | 4 | 4 | 4 | 4 | 28 | 0 | 0 | 5,093 |
| c3 | 2 | 1 | 1 | 1 | 30 | 0 | 0 | 7,093 |
| c3b | 2 | 1 | 1 | 1 | 34 | 1 | 0 | 7,767 |
| c3c | 1 | 0 | 0 | 0 | 15 | 1 | 0 | 4,908 |
| c4 | 2 | 2 | 1 | 1 | 49 | 0 | 0 | 7,637 |
| c4b | 1 | 0 | 0 | 0 | 34 | 1 | 0 | 4,987 |
| c5 | 2 | 0 | 0 | 0 | 141 | 2 | 0 | 7,528 |
| c5b | 1 | 0 | 0 | 0 | 4 | 1 | 0 | 4,566 |
| d | 6 | 0 | 0 | 0 | 20 | 5 | 0 | 5,830 |
| e | 44 | 15 | 15 | 15 | 573 | 17 | 0 | 6,278 |
| d2 | 4 | 0 | 0 | 0 | 16 | 3 | 0 | 5,965 |
| f | 4 | 2 | 2 | 2 | 37 | 1 | 0 | 7,986 |

## Development attempts and failure analysis

These observations are cumulative. A later successful attempt does not
replace a failure. The [trial CSV](mac-incremental.csv) retains both.

* A1 tested source references on the smallest case. The verbatim copying
  requirement had made whitespace, punctuation and normalization errors
  decisive. Rejections in the old loop could regenerate an identical HTTP
  body because the next decision lacked a failed range. The new intent
  format binds the issued source and classifies an exact suffix. Correction
  feedback exposes the remaining range or clauses to remove. The guard
  compares request, decision basis and useful state, with pending recovery
  and evidence retrieval handled separately.
* A2 tested an early compact expression draft. It predates the complete
  approval harness. One recorder crossed a harness upgrade and rejected
  duplicate result fields. Its original task, result and physical receipts
  reconstructed that one row without dispatch. The RSS and swap observations
  for it are unavailable. A3 and A4 exercised distinct runtime checkpoints
  and narrower caller interfaces. The independent check rejected artifacts
  that a favorable review had missed.
* A5–A8 used a model-declared operation count and ordered contributions.
  A5 passed 12/12. The next 36 trials included incorrect initial values,
  a rejected correct public binding, a mistaken claim that a literal could
  not stand for a fixed position, excessive repair context and a navigation
  response that exhausted its output allocation. In A9 a duplicated
  penultimate endpoint exposed an impossible suggested range. The final
  correction now asks for deletion of the redundant prefix and retains
  the required suffix. A9–A10 precede that wording change. A11–A12 and
  the ordinary comparison use the corrected diagnostic.
* At 100 tasks Qwen 4 exhausted 2,048 output tokens during a single
  business review. Qwen 3.6 verified the same size in 15 calls. Linked
  spans with absolute positions let Qwen 4 verify it in a later attempt.
  Qwen 3.6 then mistook a partial page for missing work. The host now
  shows the real caller result producer and distinguishes intermediate
  span review from final composition.
* At 250 tasks Qwen 4 reached independently verified execution. Qwen 3.6
  first omitted the explicit count and returned a literal with zero tasks.
  It passed model review and failed the independent check before approval.
  With revised guidance it drafted all 250 operations, then rejected a
  correct partial span and exceeded admission during repair.
* On the first expanded 500-task attempts both models issued 63 fragments.
  Each stopped with 496 accepted tasks and four still tentative. Qwen 4
  requested additional evidence, ultimately proposing 8,561 estimated
  tokens including 5,722 for evidence. Qwen 3.6 reported missing actions
  that were present at positions 65–96. The resulting 16,752-token repair
  was refused. The new rendering compacts eligible retained evidence only
  after exact round-trip comparison. A 30-row regression more than halves
  its serialized size while keeping nonmatching dependencies intact.
  Qwen 4's fresh C5b instead selected independent results, invented a second
  public return and hit a generic 8,680-token draft. This run cannot
  establish a live improvement in late review.
* D exercised the three frozen business requests on both models. Amazon
  exposed incomplete grouping and a 9,150-token generic draft. DeckCraft
  stopped on implementation admission. The SlimFaas cases reached a
  discovery limit after invalid evidence or a draft refusal. The metadata
  filter and all permission checks stayed in place.

## Engineering changes and remaining work

The model chooses semantic grouping and interfaces. The host retains exact
text, identities and bindings. The action union prevents independent nullable
choices from expressing conflicting actions. Narrow numeric contributions
replace the full task grammar where they can express the request. The model
still supplies every operator and literal. Ordinary implementation choices
remain available. Separate result records prevent terminal fusion from
collapsing an explicitly ordered chain. The existing coordinator, review
receipts, compiler and approval mechanism are shared across providers.

The production diff from `e67ff880` adds 727 lines and removes 41 across
28 source files. This is a net increase. The simpler decisions cost host
code for normalization, compatibility and checked review projections.
`construction_wire=1` is a captured format identifier for new model-bound
sessions. The optional block count and the recorded-step marker are persisted
data. There is no additional planner, user-facing production switch,
estimator change, retry increase or provider-specific default. New command
flags are confined to the qualification tools.

The next priorities are to keep business drafts within their applicable
limits by offering the smallest complete grammar for the chosen operation
or control, reduce retained evidence and repair context without losing
authority, and test span-boundary misunderstandings with deliberate wrong
producers and omitted steps. Keep the final composition review and independent
oracle in place. A real DeckCraft installation and separately authorized
business delivery tests remain necessary.

## Targeted follow-up after the ordinary comparison

The strict schema check rejected four E drafts before dispatch. A regression
test reproduced a depth error with arrays. Counting slashes in JSON Pointers
underestimated nesting because object and array edges have different path
lengths. The action wrapper now counts schema levels, factors deep payloads
and companions into local definitions, and preserves companion nullability.
The strict validator is unchanged. The retained codes alone cannot attribute
every live rejection to this particular bug.

D2 repeated only Amazon.fr with both cold and warm starts. Both Qwen 4
attempts reached the discovery limit. Qwen 3.6 exceeded the implementation
allowance once and requested an uninformative clarification once. None
reached the same draft decision. These attempts leave the on-device impact
of the depth fix unresolved.

F repeated only 50 tasks at ordinary capacity after separating the assigned
rows from supporting producers in the wire presentation. Reconstruction
checks the combined row count and every position against the issued page.
The first Qwen 3.6 verdict alleged that the public result read task 49.
Both the actual scope binding and caller binding read task 50. The model
requested more evidence and exceeded the input limit during repair. Its
warm attempt navigated to the full grammar and proposed an incomplete
fragment. The next reply exhausted its output allowance. Qwen 4 verified
both cold and warm runs in ten calls each, up from 0/2 in E. Both reached
composition with the actual public return. This is 2/4 across both models.
The sample is too small to attribute the change solely to presentation.
Neither the 44-trial matrix nor the expanded 500-task tests were repeated
after the two targeted changes.

## Offline validation

The [previous offline report](mac-offline.md) records 9,413 passes on an
earlier build. This run measured the same 104 scale cases before and after
the main refactor. The 75 resource rows reached final review and verified
execution under scripted providers. The other 29 tests include projections
and regressions. None of these 104 tests used Ollama.

| Matched suite | Before | After |
| --- | ---: | ---: |
| Passed | 104 | 104 |
| Scripted planning calls | 2,202 | 2,202 |
| Admitted input estimate, p95 / max | 7,387 / 7,997 | 7,387 / 7,997 |
| Estimated input, total | 12,946,954 | 12,947,170 |
| Complete request bytes | 37,146,982 | 37,147,630 |
| Response schema bytes | 12,655,685 | 12,655,685 |
| Estimated output, total | 1,104,369 | 1,104,369 |
| CPU on 75 execution cases, ms | 178,748 | 171,744 |
| Allocated bytes on 75 execution cases | 241,583,217,280 | 221,603,566,424 |
| Maximum RSS of timed scale command | unavailable | 771,407,872 bytes |

The deterministic scenarios include older unbound and captured contracts.
They exercise recovery and behavior at scale. Their call and schema counts
cannot measure provider adoption of the newly captured wire protocol.

| Captured default tasks | CPU ms before | CPU ms after | Allocated MB before | Allocated MB after |
| ---: | ---: | ---: | ---: | ---: |
| 20 | 73 | 72 | 82 | 80 |
| 50 | 167 | 143 | 202 | 191 |
| 100 | 645 | 585 | 474 | 441 |
| 250 | 1,497 | 1,211 | 2,051 | 1,832 |
| 500 | 5,241 | 4,730 | 6,990 | 6,144 |

The table uses decimal MB rounded down. Streaming canonical hashes and
projecting the progress values directly removed repeated DOM copies.
Allocations fell by 8.3% overall and by about 12% on the 500-task default
case. CPU fell by 3.9% overall on `96d8ceda`. The paired matrix build
measured 174,979 ms and 220,969,200,320 allocated bytes. A prior build measured 167,690 ms
and 221,633,556,384 allocated bytes. A separate concurrent run measured 181,784 ms (+1.7%) and
221,096,040,424 allocated bytes. These are single-run process counters on
a shared machine. Full snapshots and repeated dependency walks remain.
`Process.PeakWorkingSet64` returned zero on macOS, so there is no matched
peak-memory comparison. The timed command's RSS is a separate measurement
from the operating system. Allocation reduction does not prove lower peak RSS.

Eighteen of the 75 executions use 500 tasks. They include one operation,
500 distinct operations, two linked blocks, 50 independent blocks, and
repairs at positions 0, 250 and 499 individually and successively. Nested
controls with 100 groups and 500 tasks are a projection measurement
(maximum 4,522). All-span probes with 50 original obligations, 50 caller
returns and 50 global restrictions peaked at 7,283, 6,144 and 7,220
respectively. They provide no execution evidence. Receipt invalidation,
stale or absent coverage, the 7,998/7,999/8,000/8,001 boundary cases,
financial admission, replay and portable structured output have separate
regression coverage.

The six original campaign logs were absent. This run could not regenerate
the 264 historical request identities or independently reproduce the
6,564,822 estimated tokens, 19,491,434 serialized bytes and 10,250-token
retained-result example. No historical campaign was reopened.

## Validation and reproduction

Release builds used a single MSBuild worker and treated warnings as errors.
The following suite counts cover this change series. Shared tests can run
in more than one project. Targeted reruns and scale tests overlap with
these counts.

| Local validation | Passed | Skipped |
| --- | ---: | ---: |
| Flow.Planning | 4,092 | 0 |
| Agent.Server with browser tests | 3,111 | 2 |
| AI.Core | 425 | 0 |
| Flow.Integrations | 134 | 1 |
| Flow.Persistence | 44 | 0 |
| Flow | 1,586 | 0 |
| Files.Server | 12 | 0 |
| KeyVault.Core | 25 | 0 |
| Browser.Mcp structured-output tests | 16 | 0 |
| Python planner qualification | 16 | 0 |
| Python local relay, admission and reporting | 14 | 0 |

The suites covered by the earlier offline report now total 9,461 passes,
up from 9,413. Including the 14 local relay and reporting tests gives 9,475
passes, three skips and zero outstanding local failures. The 104 scale
cases and targeted reruns are excluded from this sum.

Early host tests used stale scripted decisions and failed to reach the
financial, output-limit or browser transition under test. The changed
fixtures exercise the new envelope while retaining the business assertions.
The two SDK-dependent retry tests and one DeckCraft integration test did
not run. The optional GitHub partition wrapper requires a newer Python
than the Mac's 3.9 for `hashlib.file_digest`. The unpartitioned Release
test command covered the server suite. The [macOS helper](../../../scripts/test-planner-host-macos.sh)
built the local client. Subsequent host runs reused that build with a
physical temporary directory and the packaged Playwright module.

The benchmark Release build, self-contained Native AOT publish and native
smoke test on osx-arm64 passed. AI.Core, Files.Core, Flow.Core, Flow.Planning,
Flow.Integrations and Flow.Persistence produced independent Release packages.
The final review presentation change was covered again by the planning
suite, native publish, smoke, planning package, benchmark and 204 targeted
server tests. The two SDK skips in that subset overlap the full suite.

Run the following offline checks in the existing checkout. Preserve the
first TRX before measuring the candidate. Keep both output directories
outside source control and use fresh paths.

```sh
python3 scripts/test-planner-qualification.py
artifacts/mac/ollama/venv/bin/python scripts/test-local-ollama.py
dotnet build tests/GnOuGo.Agent.Planning.Benchmark -c Release -m:1 -warnaserror
dotnet test tests/GnOuGo.Flow.Planning.Tests -c Release -m:1 -warnaserror
scripts/test-planner-host-macos.sh
python3 scripts/measure-incremental-planner.py scale --baseline "$before/scale.trx" --directory "$after"
```

For new authorized live experiments, follow the [local runbook](../../local-ollama-qualification.md)
for the isolated server, native controls, manifest, verification and scoring.
To reproduce the comparisons from the original private receipt directories,
run the following export to a fresh destination. The historical inputs are
the tracked original CSVs. The private live receipts are excluded from Git.

```sh
python3 scripts/report-local-ollama.py "$runs" a1 a2 a3 a4 a5 a6 a7 a8 a9 a10 a11 a12 \
  c1 c2 c3 c3b c3c c4 c4b c5 c5b d e d2 f --output "$out/mac-incremental.csv"
```
