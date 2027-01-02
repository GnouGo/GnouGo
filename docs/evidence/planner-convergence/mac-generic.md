# Generic contributions on Apple Silicon

The [ordinary and expanded trials](mac-generic.csv) share a [request ledger](mac-generic-calls.csv).
Filter on `batch` before comparing trials. The [frozen holdouts](mac-generic-holdouts.csv) and
[their requests](mac-generic-holdouts-calls.csv) use a separate manifest. The
[summary](mac-generic.json) includes the previous [matched reference](mac-decisions.md),
per-model outcomes, phase distributions and correction counters. Request rows include the
complete serialized estimate, phase limit, schema size and the component breakdown.
The four join keys are batch, case, model and start. All failures remain in the denominator.

## What changed

The baseline checkout was `fd1a03282850cca1826a77440fef1c7fb43f7f1f`.
The historical local comparison uses `26082846e0a1d51270b48b94d51f08d71d9979be`.
The two historical matrices below use the new production build
`1131fa6a78afd8c61fbc277d48aecdcac6ac0c65`. The additional manifest ran
on `2a07a18183fc46077f70bdfd8a58380619f4a88e` with a benchmark-only host
lookup correction and an identical production tree. A targeted follow-up used
`f2053d24b1c2b83a65fc5f12f06801da5864e81e` to test explicit delivery of
an accepted read. The two full matrices were not rerun at that revision.

* `NumericContribution` became a typed decision for explicitly recorded local
  binary arithmetic or string concatenation. The decision supplies the initial
  literal, operations and operands, and authorizes the ordered dependency.
  The host assigns task IDs, references and the return. A compatible type or
  nearby task cannot authorize this connection. The extended review encoding
  tags string literals so they cannot impersonate an alias.
* A count remains a semantic declaration. The host offers standalone numbers
  and a null choice. Data volumes, dates, prices and iterations have no automatic
  task-count semantics. When an external source is already visible at
  intent and no integer is offered, the short form constrains the count to null.
  Discovery can happen later. Detailed indexing remains available. A model
  can still misclassify a quantity, omit a return or choose the wrong grammar.
* Discovery, binding and delivery have distinct decisions. An unambiguous
  selection can use a typed argument form even when a later public return
  is named. The form does not close the block. The grammar uses the issued
  source names, operation IDs, available producers and bounded field vocabulary.
  The compiler still checks the exact port, path, guard and lexical scope.
  Larger field sets retain the general syntax. A missing prerequisite can
  still require a new selection, suspension and resumption.
* The last revision offers an explicit return when the current root can close
  and a small flat read-only plan has one outstanding scalar obligation.
  The model picks a visible producer and port, or navigates for more work.
  Contract versions, permissions, accepted declarations and the current
  offer are checked again before staging closure. Global review is mandatory.
  Choosing an existing result adds no second invocation.
* A long description can move behind its exact continuation during discovery
  of an unbound operation. A selected operation keeps the full constraints and
  description. Omitted flat input metadata must agree with the schema. Original
  requirement sharing requires equal text and provenance. The evidence map
  restores versions and originals before canonical replay. Repeated repair input
  metadata can share a contract hash and identical ancestor constraints.
* Assigned spans now appear on paged global reviews beyond recorded chains.
  Context rows do not count as extra assigned actions. The final composition
  still needs compatible receipts, original obligations, public results,
  cross-scope edges and the complete validated artifact. Scoped repairs use
  dependency edges and declaration order even for opaque IDs. A patch still
  needs the issued slot authority. A changed dependency invalidates obsolete
  evidence. Planner repair has no execution or side-effect replay path.
* One coordinator still stages TaskPlan candidates and invokes the same
  validation, checkpoint, review, compilation, approval and execution services.
  The smaller forms are transient. JSON and object construction, collections,
  agents, file I/O, control, multiple returns and effectful fragments retain
  their typed operation or full extension grammar where compression cannot
  preserve all choices. Arithmetic operators, string semantics and exact
  contract adapters remain type-specific. The engine has no fixture dispatch.

Production changed by 322 additions and 69 deletions in 17 files. In the
planning project the 129 C# files grew from 34,433 to 34,686 lines. A textual
count of `if`, `switch`, `for`, `foreach`, `while` and `catch` rose from 6,764
to 6,813 including comments and strings. This rough indicator cannot measure
cyclomatic complexity. The recorded expression path has less duplication.
Presentation and replay rules grew. Overall simplification remains open.

## Method

The installed Ollama 0.40.26 served only loopback with cloud disabled, one
loaded model, concurrency one, thinking off and 32,768 effective context.
The pinned digests for
`qwen4:35b-a3b-nvfp4` and `qwen3.6:35b` passed the native off-only probes, 15 records per model.
No model downloads, remote inference, retries of uncertain deliveries or external
LLM charges occurred. The observed external inference cost was **€0**.
Builds used clean Release output and warnings as errors. Each batch retained
its full commit and the benchmark and planner DLL checksums were verified.
No large local .NET suite ran during inference. Cold runs evicted the prior
model. Warm runs required the same loaded digest. No user or system settings
were changed.

Only exact isolated integer trials used the existing test-only approval
review. Verification requires the entire ordered trace and exact public total.
All business trials stopped in planning. No live shopping, checkout, publication,
external business operation or delivery occurred. The DeckCraft CLI and override
were absent. These trials cannot demonstrate presentation delivery. The
expanded preset is limited to the authorized arithmetic harness. Production
financial, call, tenant, workspace, approval and permission limits are unchanged.

## Matched comparisons

| Metric | Prior matched | Ordinary | Prior expanded | Expanded |
| --- | ---: | ---: | ---: | ---: |
| Independently verified | 27/44 | 24/44 | 9/12 | 11/12 |
| Verified operations | 1,644 | 1,609 | 2,550 | 3,150 |
| Calls | 409 | 413 | 484 | 521 |
| Model tokens including failures | 450,732 | 476,219 | 448,260 | 503,225 |
| Calls per verified operation | 0.24878 | 0.25668 | 0.18980 | 0.16540 |
| Tokens per verified operation | 274.17 | 295.97 | 175.79 | 159.75 |
| Planning seconds | 2,680.788 | 1,196.068 | 1,060.928 | 1,039.583 |
| Execution seconds | 22.729 | 7.099 | 4.512 | 5.636 |
| Input refusals | 5 | 9 | 0 | 0 |
| Strict schema refusals | 0 | 0 | 0 | 0 |
| Truncations | 3 | 3 | 2 | 1 |
| Admitted input p50 / p95 / max | 1,140 / 6,642 / 7,957 | 1,140 / 6,074 / 7,998 | 1,139 / 4,316 / 6,216 | 1,139 / 4,318 / 6,097 |

Ordinary verification fell by three trials and 35 operations. P95 fell by
568 estimated tokens, but total model tokens rose 5.7% and tokens per verified
operation rose 8.0%. The planning clock was 55.4% shorter. Differences in
runtime conditions, generation lengths and early exits preclude attributing
that change to the planner. In expanded runs, total tokens rose 12.3% with 600
additional verified operations. Tokens per verified operation fell 9.1%.
Samples are two starts per model and case. This is a paired description,
without a statistical reliability guarantee.

| Profile and model | Verified | Steps | Calls | Tokens | Planning ms | Execution ms | Input refusals | Truncated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Ordinary Qwen 4 | 12/22 | 762 | 206 | 237,501 | 622,278 | 3,553 | 4 | 1 |
| Ordinary Qwen 3.6 | 12/22 | 847 | 207 | 238,718 | 573,790 | 3,546 | 5 | 2 |
| Expanded Qwen 4 | 5/6 | 1,450 | 243 | 239,505 | 593,047 | 2,557 | 0 | 1 |
| Expanded Qwen 3.6 | 6/6 | 1,700 | 278 | 263,720 | 446,536 | 3,079 | 0 | 0 |

## Failure analysis

* No ordinary business plan reached final review. Amazon progressed through
  discovery but encountered repeated selections, an unavailable dependency,
  invalid input or contract selection, and rejected draft, repair or implementation
  requests. The best partial attempt accepted two actions. DeckCraft produced
  two truncated responses, one clarification and one oversized repair. SlimFaas
  accepted one action in each Qwen 3.6 run. A subsequent contract could still
  exceed admission. A clarification is a safe outcome but fails readiness.
* Four arithmetic failures below 500 came from different decisions. At five,
  the judge disputed the initial value and the correction made no progress.
  At ten, an omitted public result was followed by output exhaustion. At
  twenty, the model navigated away after eight operations, proposed invalid
  bindings and reached a 12,140-token repair. At 100, a detailed decomposition
  eventually produced an invalid response. Each is retained.
* All four ordinary 500 trials accepted eight operations then stopped after
  two calls because the remaining budget could not cover construction plus
  final review. No execution or partial result earns credit. The only expanded
  failure was Qwen 4 warm at 250 with output exhaustion.
* The ordinary ledger shows 14 correction attempts, one accepted intent
  correction and zero accepted patches. Thirteen had no effective correction
  signal. The accepted correction did not rescue its trial. Expanded had no
  corrections. These signals track journal progress separately from success.
  No refused input was sent.

## Expanded 500 operations

| Model and start | Calls | Review pages | Largest estimate | Model tokens | Planning ms | Execution ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 cold | 80 | 16 | 4,319 | 76,303 | 165,519 | 829 |
| Qwen 4 warm | 80 | 16 | 4,319 | 76,602 | 164,001 | 703 |
| Qwen 3.6 cold | 80 | 16 | 4,316 | 76,526 | 135,244 | 872 |
| Qwen 3.6 warm | 80 | 16 | 4,316 | 77,216 | 132,574 | 693 |

Every one of these four runs reached approval, compiled and executed 500
distinct operations. Every intermediate result matched its independent
triangular number and each public return was 125,250. The previous expanded
comparison verified three of the four. The ordinary ceilings still apply
to normal use.

## Complete local matrix

V denotes a reviewed, approved, executed and independently verified trace.
P denotes a compiled plan that passed the independent holdout checker.
C marks a clarification and F a failed attempt. A dot marks an unscheduled
start. The CSV files include the terminal status, diagnostics, accepted
actions, calls and counters for each trial. The order here groups like
cases and preserves separate batches.

| Batch | Case | 4 cold | 4 warm | 3.6 cold | 3.6 warm |
| --- | --- | ---: | ---: | ---: | ---: |
| business-cold | amazon | F | · | F | · |
| business-cold | deckcraft | F | · | F | · |
| business-cold | code-local | C | · | F | · |
| binding | amazon | F | · | F | · |
| binding | deckcraft | F | · | F | · |
| binding | code-local | F | · | F | · |
| ordinary | amazon | F | F | F | F |
| ordinary | deckcraft | C | F | F | F |
| ordinary | code-local | C | F | F | F |
| ordinary | sum-1 | V | V | V | V |
| ordinary | sum-5 | V | V | V | F |
| ordinary | sum-10 | F | V | V | V |
| ordinary | sum-20 | V | V | V | F |
| ordinary | sum-50 | V | V | V | V |
| ordinary | sum-100 | V | F | V | V |
| ordinary | sum-250 | V | V | V | V |
| ordinary | sum-500 | F | F | F | F |
| expanded | sum-100 | V | V | V | V |
| expanded | sum-250 | V | F | V | V |
| expanded | sum-500 | V | V | V | V |
| holdouts-final | text-copper | P | F | P | P |
| holdouts-final | text-indigo | F | P | P | P |
| holdouts-final | source-mica | F | F | F | F |
| holdouts-final | source-ochre | F | F | F | F |
| return-mcp | source-mica | C | P | F | F |
| return-mcp | source-ochre | P | P | F | F |
| return-cold | amazon | F | · | F | · |
| return-cold | code-local | C | · | F | · |

## Frozen checks and iterations

The fixtures and seed list were committed at
`cd29d9bed4242e165dd0d12febf5fce65ec3d018` before the engine changes.
The [manifest](../../../tests/GnOuGo.Agent.Planning.Benchmark/LocalGeneralization.json)
has SHA-256 `334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2`.
Both files still match that commit. The benchmark checks the digest,
exact TaskPlan shape, original literals, dependencies, selected operation,
public binding, artifact integrity and compiled workflow shape. Tool cases
use in-memory metadata with a same-type distractor. Any invocation would
fail the fixture. The checker grants no execution approval.

* `business-cold` improved the size of focused argument requests. Three of
  six sessions reached a draft. After tying binding choices to the visible
  vocabulary and sharing evidence, `binding` reached five of six. Each batch
  accepted one action. Discovery, larger drafts and repair still failed.
  Paging long unbound descriptions and sharing identical input constraints
  preceded the ordinary run. Eleven of twelve business sessions reached a
  draft, up from ten in the reference. Draft calls fell from 20 to 16,
  accepted actions from six to five. Overall business calls rose from 72 to
  78 and tokens from 152,089 to 161,738. Eight sessions hit input ceilings.
* The first supplementary launch stopped at host initialization before
  creating a session or making any model call. Name lookup in the benchmark
  had inadvertently hidden the host check. Two isolated bootstrap probes
  confirmed the fix against a local rejecting endpoint. The original failed
  attempt was retained separately. No delivered trial was replaced.
* `holdouts-final` passed **6/16** independent plan checks. Both Qwens
  handled unseen text transformations. Qwen 3.6 passed 4/4 and Qwen 4
  passed 2/4. The English case requires five concatenations, the French
  case one. Qwen 4 failed one through invalid choices and one at review.
  Both models passed 0/4 of their tool cases. They often obtained a read
  but selected more work, duplicated a producer or disconnected the result.
  The patch accepted on one attempt did not deliver the requested plan.
* `return-mcp` reuses the same two tool cases after explicit return support.
  It is a targeted retest of known failures. Qwen 4 passed **3/4**, including
  both French starts. A clarification stopped its cold English trial.
  Qwen 3.6 passed **0/4**. In English, an invented caller input and navigation
  led to a review dispute or a disconnected result. In French the model
  treated an identifier as a count of 73 tasks on both starts. One proposal
  still supplied the right tool argument. Typed validation cannot establish
  its meaning. This defect remains open.
* `return-cold` then tried Amazon and SlimFaas with both models. Neither
  workflow was ready. The additional choice cannot solve missing upstream
  dependencies, repeated argument errors, or a request that does not fit.
  The four attempts include one clarification and two pre-dispatch refusals
  on a single trial. No retest was counted in the original matrix.

The first live holdout run measures unseen cases. The targeted result of
3/8 is evidence for one narrow delivery pattern. It cannot establish
generalization to another tool, multi-tool workflow or real business effect.
The models tie on ordinary verification. Qwen 3.6 did better on expanded
arithmetic and text, Qwen 4 on the follow-up tool cases.

## Resource ledger

The first two batches and the last batch below are cold business probes.
The commit column identifies each measured build. The CSV files preserve
the full SHA. Corrections count attempted changes. Progress counts accepted
patches and accepted intent corrections. Unproductive changes are the
difference. Neither accepted change recovered its trial.

| Batch | Commit | Trials | Calls | Tokens | Plan ms | Run ms | Input refused | Truncated | Corrections | Progress |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| business-cold | `2eff2568` | 6 | 31 | 65,105 | 178,921 | 0 | 2 | 1 | 6 | 0 |
| binding | `1e9abd70` | 6 | 31 | 56,857 | 139,660 | 0 | 5 | 0 | 1 | 0 |
| ordinary | `1131fa6a` | 44 | 413 | 476,219 | 1,196,068 | 7,099 | 9 | 3 | 14 | 1 |
| expanded | `1131fa6a` | 12 | 521 | 503,225 | 1,039,583 | 5,636 | 0 | 1 | 0 | 0 |
| holdouts-final | `2a07a181` | 16 | 84 | 138,780 | 364,012 | 0 | 6 | 3 | 3 | 1 |
| return-mcp | `f2053d24` | 8 | 57 | 81,802 | 124,060 | 0 | 2 | 0 | 6 | 0 |
| return-cold | `f2053d24` | 4 | 32 | 62,342 | 104,560 | 0 | 2 | 0 | 4 | 0 |

CPU is summed benchmark process time. Peak Ollama RSS is sampled across
local model processes and excludes other uses of unified memory. Swap is
system-wide and includes existing usage. The host peak field is unavailable
where the runtime reports zero. Allocation counters below come from the
isolated deterministic tests. The live harness does not measure total
allocator traffic or GPU time.

| Batch | Host CPU ms | Ollama peak GiB | Host peak GiB | Min initial swap GiB | Peak swap GiB | Max reported input |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| business-cold | 37,464 | 23.353 | – | 2.044 | 2.044 | 2,627 |
| binding | 36,369 | 23.429 | – | 2.037 | 2.037 | 2,491 |
| ordinary | 280,972 | 23.924 | – | 2.029 | 3.07 | 3,090 |
| expanded | 240,621 | 25.657 | – | 3.054 | 6.325 | 3,105 |
| holdouts-final | 77,300 | 23.701 | – | 3.404 | 3.467 | 2,934 |
| return-mcp | 45,733 | 23.528 | – | 2.157 | 2.165 | 2,827 |
| return-cold | 27,422 | 23.094 | – | 2.165 | 2.25 | 2,511 |

## Request admission

Each triplet gives median, nearest-rank p95 and maximum for admitted requests.
Input includes instructions, required history, contracts, diagnostics, schema
and provider envelope. Schema figures use the same estimator. The last column
lists unsent estimates against the effective phase ceiling. The request
ledgers also retain schema bytes, per-component sizes, actual usage and
prepared alternatives. The latter are neither dispatches nor failures.
Evidence reads use their requesting phase. Corrections appear as replan.
Composition is part of the last global review. There were no separate local
judgment calls or strict schema refusals in these live batches.

| Batch | Phase | Calls | Input tokens | Schema tokens | Max schema bytes | Denied / ceiling |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| business-cold | discovery | 8 | 5,780.5 / 5,967 / 5,967 | 1,620 / 1,942 / 1,942 | 5,825 | 6026/6000 |
| business-cold | draft | 4 | 7,447 / 7,847 / 7,847 | 4,481.5 / 5,593 / 5,593 | 16,779 | – |
| business-cold | implementation | 12 | 4,707 / 5,821 / 5,821 | 1,596 / 2,066 / 2,066 | 6,198 | – |
| business-cold | intent | 6 | 1,926 / 2,149 / 2,149 | 569 / 569 / 569 | 1,706 | – |
| business-cold | replan | 1 | 7,678 / 7,678 / 7,678 | 4,558 / 4,558 / 4,558 | 13,674 | 8352/7999 |
| binding | discovery | 11 | 5,312 / 5,898 / 5,898 | 1,657 / 1,942 / 1,942 | 5,825 | 6171/6000 |
| binding | draft | 6 | 7,410.5 / 7,987 / 7,987 | 4,186 / 5,602 / 5,602 | 16,804 | 8045/7999 |
| binding | implementation | 8 | 4,510 / 4,890 / 4,890 | 1,526.5 / 1,647 / 1,647 | 4,941 | 6104/6000 |
| binding | intent | 6 | 1,926 / 2,149 / 2,149 | 569 / 569 / 569 | 1,706 | – |
| binding | replan | 0 | – | – | – | 8167/7999, 13484/7999 |
| ordinary | discovery | 17 | 5,351 / 5,911 / 5,911 | 1,706 / 2,138 / 2,138 | 6,413 | – |
| ordinary | draft | 242 | 1,138 / 6,454 / 7,998 | 268 / 2,863 / 5,640 | 16,919 | 9959/7999, 8165/7999, 11860/7999, 8445/7999 |
| ordinary | global judge | 66 | 4,277 / 4,353 / 4,355 | 647 / 704 / 704 | 2,110 | – |
| ordinary | implementation | 35 | 4,708 / 5,970 / 5,972 | 1,542 / 2,187 / 2,190 | 6,569 | 6361/6000, 6385/6000 |
| ordinary | intent | 46 | 1,641 / 2,149 / 3,566 | 563 / 569 / 1,613 | 4,837 | – |
| ordinary | select | 1 | 2,703 / 2,703 / 2,703 | 970 / 970 / 970 | 2,910 | – |
| ordinary | replan | 6 | 7,681 / 7,964 / 7,964 | 4,366 / 5,083 / 5,083 | 15,248 | 8801/7999, 12099/7999, 12140/7999 |
| expanded | discovery | 1 | 3,495 / 3,495 / 3,495 | 835 / 835 / 835 | 2,503 | – |
| expanded | draft | 401 | 1,138 / 1,141 / 6,097 | 268 / 268 / 4,088 | 12,263 | – |
| expanded | global judge | 104 | 4,316 / 4,319 / 4,355 | 647 / 648 / 704 | 2,110 | – |
| expanded | implementation | 1 | 3,866 / 3,866 / 3,866 | 1,280 / 1,280 / 1,280 | 3,839 | – |
| expanded | intent | 13 | 1,642 / 3,410 / 3,410 | 563 / 1,613 / 1,613 | 4,837 | – |
| expanded | select | 1 | 2,916 / 2,916 / 2,916 | 995 / 995 / 995 | 2,984 | – |
| holdouts-final | discovery | 12 | 4,425.5 / 5,684 / 5,684 | 1,561 / 1,672 / 1,672 | 5,015 | – |
| holdouts-final | draft | 25 | 4,621 / 7,961 / 7,964 | 2,129 / 3,755 / 4,171 | 12,511 | 8241/7999, 8127/7999, 8724/7999 |
| holdouts-final | global judge | 7 | 2,581 / 2,908 / 2,908 | 421 / 459 / 459 | 1,376 | – |
| holdouts-final | implementation | 18 | 4,544 / 5,997 / 5,997 | 1,753 / 2,011 / 2,011 | 6,033 | – |
| holdouts-final | intent | 16 | 1,624.5 / 1,667 / 1,667 | 562 / 569 / 569 | 1,706 | – |
| holdouts-final | replan | 6 | 7,402 / 7,521 / 7,521 | 2,694.5 / 3,186 / 3,186 | 9,558 | 8193/7999, 8262/7999, 11759/7999 |
| return-mcp | discovery | 11 | 4,427 / 4,840 / 4,840 | 1,561 / 1,667 / 1,667 | 5,001 | – |
| return-mcp | draft | 18 | 4,615 / 7,989 / 7,989 | 2,127 / 3,669 / 3,669 | 11,005 | – |
| return-mcp | global judge | 4 | 3,455 / 3,518 / 3,518 | 431.5 / 437 / 437 | 1,309 | – |
| return-mcp | implementation | 10 | 3,872.5 / 5,984 / 5,984 | 1,515 / 2,003 / 2,003 | 6,009 | – |
| return-mcp | intent | 8 | 1,641.5 / 1,667 / 1,667 | 565.5 / 569 / 569 | 1,706 | – |
| return-mcp | replan | 6 | 7,451.5 / 7,652 / 7,652 | 3,297 / 3,412 / 3,412 | 10,236 | 8701/7999, 10888/7999 |
| return-cold | discovery | 11 | 5,660 / 5,868 / 5,868 | 1,681 / 1,942 / 1,942 | 5,825 | – |
| return-cold | draft | 3 | 6,078 / 6,483 / 6,483 | 2,415 / 2,864 / 2,864 | 8,590 | – |
| return-cold | implementation | 14 | 5,462 / 5,988 / 5,988 | 1,648 / 2,187 / 2,187 | 6,560 | 6080/6000, 6212/6000 |
| return-cold | intent | 4 | 1,898.5 / 1,927 / 1,927 | 569 / 569 / 569 | 1,706 | – |

The 96 sessions have 1,169 dispatches, 27 prepared alternatives and 26
input refusals. These are accounting totals across distinct builds. All
dispatches met the 7,999 ceiling and every lower phase ceiling. The highest
estimate was 7,998. The ordinary median met the 3,000 target. Its p95
missed the 5,000 target. The expanded series met both. The largest global
review across the two matrices was 4,355. The current ceiling still
prevents some workflows from completing.

The deterministic admission suite reconstructs five rejected wire sizes
with synthetic contents at the original serialized and schema byte counts.
These are boundary tests, without a replay of private request contents.
Discovery at 6,177 and implementation at 6,080 exceed 6,000. The two
drafts at 8,426 and 8,199 after evidence and the repair at 12,720 exceed
7,999. Reducing the payload must preserve the whole contract on selection.

Separate structural fixtures measured a bound draft with a nominated
public name at 7,939 before and 6,095 after. With evidence it fell from
7,969 to 6,419. A small discovery request went from 4,033 to 4,023.
A long unbound description took 6,733 before paging and 2,910 after.
The full descriptor remains retrievable. In the live runs, prerequisite
selection, nested contracts, diagnostics and the wider repair grammar can
still overflow. The last two tool refusals occurred on repair.

## Deterministic evidence

The [scale comparison](mac-generic-scale.json) covers the checkout at
`fd1a0328` and the final planner at `f2053d24`. Both runs passed 104/104
historical tests. Of these, 75 report resource counters, final review and
execution. Broader fixture budgets remain visible in the file. The
historical suite includes advisory and capacity probes outside the live
strict protocol. Its calls are simulated.

| Measure | Before | After |
| --- | ---: | ---: |
| Measured fixture CPU ms | 141,542.67 | 144,960.95 |
| Allocated bytes | 221,001,215,432 | 221,147,950,024 |
| Scale command wall s | 143.12 | 146.71 |
| macOS time peak RSS bytes | 827,342,848 | 818,905,088 |
| Requests across all historical tests | 2,202 | 2,202 |
| Input estimate | 12,947,170 | 12,947,170 |
| Input p50 / p95 / max | 5,959.5 / 7,387 / 7,997 | 5,959.5 / 7,387 / 7,997 |
| Schema bytes | 12,655,685 | 12,655,685 |

CPU grew 2.4% and cumulative allocations 0.07% in a single paired run.
Peak RSS fell 1.0%. The historical request totals are unchanged. Repeated
validation, snapshots and hashing can still traverse an expanding plan.
With fixed-size pages this can produce quadratic work over a whole session.
The compact forms bound transmitted context in specific cases. They do
not remove the underlying cost of rebuilding an artifact. The repair view
uses the dependency index to find consumers. The same index must never be
reused across an unverified revision.

The [scripted measurements](mac-generic-scripted.json) record 1, 5, 10, 20,
50, 100, 250 and 500 tasks per family. The recorded series was captured
on the source committed as `1131fa6a` and rerun in the full suite.
The original strings, trace lengths, operation names, operands, source
IDs, return and restored session are checked independently of model output.

| Family | Verified actions | Scripted calls | Max estimate | Calls at 500 | Max at 500 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Alternating addition and subtraction | 936 | 164 | 3,983 | 80 | 3,953 |
| Concatenation starting with an alias-shaped literal | 936 | 164 | 4,349 | 80 | 4,349 |
| Shuffled readers, seed 37813 | 936 | 220 | 7,879 | 113 | 7,879 |
| Shuffled readers, seed 79379 | 936 | 220 | 7,879 | 113 | 7,879 |

The two recorded chains each used 16 review pages at 500. The shuffled
catalogs begin with resolved metadata, up to ten methods, random argument
and port names and an in-memory server. Every observed target and method
multiplicity is checked, together with the final value. Fresh discovery
is covered separately by historical reader tests and the local tool
cases. Success on resolved catalogs cannot prove fresh selection.

### Same test binary on both planner builds

The current 16 reader cases also passed with the previous Release planning
assembly from the local NuGet package stamped `fd1a0328`. A first baseline
launch had no xUnit app host and ran zero tests. Supplying the same test
executable as the current run fixed that setup. The comparison uses only
test binaries. Each side ran alone, with identical frozen expectations.
The old build already handled the resolved reader sweep. Both sides used
440 requests with a 7,879 maximum.

| Sum of 16 fixtures | Prior planner | Current planner |
| --- | ---: | ---: |
| Planning wall ms | 20,159.305 | 19,799.229 |
| Process CPU ms during planning | 25,030.782 | 24,784.373 |
| Allocated bytes during planning | 24,530,274,192 | 24,512,835,616 |
| Parse and compile ms after approval | 51.144 | 29.590 |
| Isolated execution ms | 88.663 | 73.517 |

The final two rows time the workflow parser and compiler, then the runtime.
The main planning timer already includes TaskPlan validation and lowering.
These small samples are sensitive to first-use and test order. In the two
500-task cases, compile times went from 3.91 and 3.97 ms to 3.87 and 5.69 ms.
Planning times went from 4,836 and 5,094 ms to 4,863 and 5,473 ms. A reliable
speedup at 500 cannot be inferred from the aggregate.

### Scoped repair and composition

A 500-action fixture measured one authorized replacement at each position.
The test verifies the exact neighbor set, original unchanged candidate,
restored artifact hash after reversing the single change, and denial of a
second slot. Each strict schema was 2,601 bytes.

| Position | 1 | 100 | 250 | 499 |
| --- | ---: | ---: | ---: | ---: |
| Estimated input | 3,173 | 3,402 | 3,404 | 3,404 |

These are separate patch applications. In the 100-task integration case
the judge challenged an incorrect operand at 31. The 4,482-token repair
led to a reviewed and verified execution in 20 calls. Eight successive
review evidence reads on a 500-action artifact stayed within 4,194.
The historical tests also cover 500-task changes, checkpoint reuse,
unrelated branches and replacing a type-compatible but incorrect producer.
These controlled outcomes do not show that either Qwen can repair a failed
business plan.

| Coverage | Source and limits |
| --- | --- |
| Types, counts, authority and lossless replay | Unit tests check explicit count choices, literals matching IDs, omitted and duplicate actions, wrong port, return and predecessor, unauthorized slots and stale declarations. |
| Composed data and controls | Existing tests cover nested JSON, object and collection paths, typed MCP arguments, calculations on observations, conditional exports, iteration, groups, guarded reads, independent consumers, joins and cleanup. |
| Failure and recovery | Tests check wrong inputs, conditions, rejected edits, required clarification, restored sessions, cross-scope visibility, effect restrictions and tool call counts. They retain ordinary permission, approval and financial checks. |
| Execution | Scripted traces run through the compiler and isolated runtime. The live text and tool holdouts stop after plan checking. Only the live arithmetic matrix includes independently verified executions. |

The large new sweeps cover recorded expressions and readers. General
multi-input graphs, arbitrary JSON, control flow, multiple public results
and effectful actions still rely on the wider grammar and the existing
mixed-size tests. Neither a full cross-product of those families at every
length nor universal repair of those shapes has been demonstrated.

## Local validation

At `f2053d24` the Release benchmark built with zero warnings and errors.
The macOS host helper rebuilt the client and ran the server tests. The
nine .NET suites passed **9,774 tests** with one remaining skip. The two
opt-in SDK cases initially skipped by the host were run separately in a
temporary home with external connections denied. The 104 scale tests and
16 catalog cases are subsets of the planning suite and counted once.

| Suite | Passed | Remaining skips |
| --- | ---: | ---: |
| Flow.Planning | 4,191 | 0 |
| Agent.Server including two isolated local SDK cases | 3,113 | 0 |
| AI.Core | 425 | 0 |
| Flow.Integrations | 134 | 1 |
| Flow.Persistence | 44 | 0 |
| Flow | 1,586 | 0 |
| Files.Server | 12 | 0 |
| KeyVault.Core | 25 | 0 |
| Browser.Mcp | 244 | 0 |
| Python planner qualification | 16 | 0 |
| Python local Ollama | 19 | 0 |

The skip is the headless DeckCraft creation, edit, reopen and render
test. No test was disabled. Browser tests used fixtures. The rerun covered
historical sessions, interruption, replay, tenant boundaries, budget and
permission enforcement. Passing these suites provides regression coverage
within their fixtures.

AI.Core, Flow.Core, Flow.Planning, Flow.Integrations, Flow.Persistence and
Files.Core packed independently. The self-contained macOS ARM64 Native AOT
planning smoke executable ran successfully and planning packed again
after publish.

## Next experiments

1. Distinguish references, data quantities and explicit step counts in
   the existing intent decision. Require support in the original text
   before locking a count. Keep ambiguous choices open to clarification.
   Test on new bilingual cases with multiple numbers and no numeric literals.
2. Expose the next missing prerequisite and a small set of authorized
   producer paths in the current selection. Require an explicit semantic
   choice even for a unique type match. Test several unfamiliar tools
   with nested results, incompatible scopes and plausible distractors.
3. Reproduce the full shape of a rejected multi-input correction with
   synthetic contracts. Keep the failed slot, required constraints and
   current binding together. Page alternatives and unrelated evidence.
   Verify that selecting a replacement never widens authority or repeats
   an effect. Track rescues through final review as well as accepted patches.
4. Profile repeated artifact traversal and checkpoint serialization with
   the existing scale fixtures. Reuse only version-bound indexes. Rerun
   the affected business cases first, then the unchanged matrix after
   targeted improvements. Keep ordinary ceilings and draft status.
