# Selecting source occurrences and reviewing read dependencies

**The latest build verified 5/8 ordinary arithmetic trials and 1/4
expanded 500-operation trials. One of four direct two-tool plans passed
the independent check. None of the six cold business controls on the
earlier build compiled. The PR remains a draft.**

This targeted regression study follows the [two-tool measurements](mac-composition.md).
All measurements used the existing Apple Silicon checkout on 30 December
2026. Each batch started from a committed Release build. The trial ledgers
identify the full source commit and model digest. No previous trial was
replaced.

## Method

The installed `qwen4:35b-a3b-nvfp4` and `qwen3.6:35b` models ran one at a time on loopback with cloud
disabled, thinking off and an effective context of 32,768 tokens. Both
passed the 15 native checks. External inference cost was **€0**.
Model selection, phase ceilings, execution policy, isolation and review
authority stayed unchanged. The additional synthetic capacity applies only
to the expanded arithmetic measurements. Only isolated arithmetic fixtures
can receive test approval after artifact inspection. All other real-model
trials end at planning. They cannot establish successful runtime delivery.

The [composition fixture](../../../tests/GnOuGo.Agent.Planning.Benchmark/LocalComposition.json)
uses two required read services and a historical alternative with a compatible
type. The checker reconstructs the required ordered expressions, validates
the public binding and checks compiled invocation counts. The previously
frozen requests, digests and oracles are unchanged. These are retests of
known fixtures, so the results address repeatability. First-use transfer
requires fresh cases.

## Source selection

The prior adjacent quotation format rejected a Qwen 3.6 response combining
separate passages with an ellipsis. That rejection protected the source
but the task count never reached the planner. The revised short form
offers a choice among exact occurrences of standalone positive integers.
A number alone never imposes a task count. The model can choose null,
request detailed indexing or make an explicit declaration. The original
remains authoritative throughout review.

* `4740a1c3` used numbered fragments for every short request with numeric
  candidates. Three five-operation trials omitted the count and one picked
  the starting position. None passed. One request exceeded admission and
  one response hit the output limit. The `counts` batch records all four.
* `6d915faa` restored continuous prose whenever each numeric choice
  identifies one occurrence. Repeated numbers retain distinct `count@row`
  addresses in the issued ordered page. There is no transcription step.
  The host checks page identity, version and original text and resolves
  repeated anchors against the issued fragments. Historical citation
  formats are still checked, including rejection of missing or altered text.
* On the original five-operation control, `natural` verified 4/4 traces,
  up from 3/4 in [the previous scalar batch](mac-composition-controls.csv).
  Both used 12 calls. Reported tokens fell from 17,383 to 8,682. Aggregate
  planning time fell from 82.086 to 23.196 seconds, mainly because the
  earlier Qwen 3.6 truncation disappeared. This does not imply a comparable
  speedup on successful calls. Each verified operation cost 0.6 planning
  calls and 434.1 reported tokens in the new batch. The repeated-number
  choice is covered by scripted tests. The live five- and 500-operation
  requests used unique count literals.

## Expanded capacity

All four trials selected 500. The same `6d915faa` binaries as `natural`
produced the following results. The [earlier cold pair](mac-composition-controls.csv)
at `cdbcc17f` verified only Qwen 4. The new pair verified both models.

| Model | Start | Accepted | Executed and verified | Global review calls | Largest admitted estimate | Planning ms | Execution ms |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Qwen 4 | Cold | 500 | 500 | 16 | 4,319 | 169,433 | 763 |
| Qwen 4 | Warm | 500 | 500 | 16 | 4,319 | 164,609 | 769 |
| Qwen 3.6 | Cold | 500 | 500 | 16 | 4,316 | 127,718 | 684 |
| Qwen 3.6 | Warm | 496 | 0 | 0 | 1,695 | 142,556 | — |

The 48 global review calls included linked composition. Each successful
trial required 80 calls. The earlier cold Qwen 4 run took 166,536 ms,
so the cold observation on `6d915faa` was 1.7% slower. Including the failed trial,
304 calls and 267,239 tokens yielded 1,500 verified operations, or 0.203
calls and 178.2 tokens per verified operation. Combining the two arithmetic
batches on this commit gives 1,520 verified operations.

The warm Qwen 3.6 run reached the last draft for positions 497–500.
The provider reported `length` after 8,192 generated tokens and the
response did not validate. The estimated input was 1,142. The host
discarded the incomplete proposal, left 496 tasks accepted and never
approved or executed it. No retry or response salvage was attempted.
The following production change concerned read operations only. The
500-operation runs remain attributed to the measured arithmetic commit.
The [ordinary capacity evidence](mac-generic.md) is historical. The
64-call ceiling was unchanged and a fresh ordinary 500 run was omitted.

## Read dependencies

The earlier final reviewer accepted a renamed intermediate observation.
A task objective could describe future work, even though its actual
arguments performed only one read. The following changes were measured at `6509eee0`.

* The short read menu retains actual task arguments, guards and contract
  evidence. Operation objectives stay in TaskPlan and no longer stand
  beside the accepted calls as descriptions of completed work.
* For a selected string observation, expansion checks both issued
  operations against their allowed contracts. It validates the original
  producer port and uses the existing ID, version and hash on the
  interface. A stale producer or a revoked permission stops expansion.
* `readFlow` lists actual port uses in consumer arguments and caller
  outputs. A single traversal of each expression preserves repeated uses.
  It adds no inferred edges between adjacent tasks. Ordered operands and
  controls stay in the original task view. The optional index enters an
  unpaged flat read review only when the full prepared request fits.
  Alias translation covers producer and consumer identities. The final
  judge compares returned meaning and required work before giving a verdict.
  The host keeps the original schema domains, evidence checks, scope limits
  and review fingerprints. This is a review aid, never proof of meaning.
* Scripted tests exercise an incorrect historical source, a same-type
  intermediate return, a repeated consumer, changed permissions, altered
  contracts, altered link counts and historical return recovery. In-memory
  service tests restore the first checkpoint and verify actual argument
  order and delivery for direct, prefix and suffix cases. These controlled
  executions provide no automatic approval for model-generated tools.

## Multi-tool and text retests

On `6509eee0`, `transfer` passed the four text controls but only one
of twelve two-tool trials. Qwen 3.6 passed the warm direct transfer.
The Qwen 4 cold French plan omitted the prefix. Its judge traced the
input and rejected the proposal. Another Qwen 4 proposal tried to return
the intermediate shelf code. Review rejected it too. Both repairs exceeded
input admission. Across the batch, nine proposals were too large to
dispatch and two responses were truncated. These checks caught real
defects while failing to deliver the requested plans.

Two early failures exposed another issue. The first Qwen 4 suffix trial
and first Qwen 3.6 prefix trial interpreted fixed identifiers as exact
task counts. Both had only one eligible integer. In other trials the
planner tried to read an already consulted service again, sometimes after
constructing the correct producer and consumer.

`f1bea7ef` asks for the semantic role when only one numeric occurrence
is available. A role of `distinct_recorded_tasks` explicitly selects
the original numeral. Quantities, limits, values, identifiers, positions
and iterations remain data. A number with leading zeros keeps its
original spelling. Multiple-number menus retain occurrence selection.
A new `plannedReads` list connects visible contracts to their actual
invocations. The host checks it again at selection. Repeated reads stay
available for legitimate uses. None of these facts determines business
suitability or forces a particular output.

The `roles` batch classified both identifiers correctly in all eight
numeric two-tool trials. It passed all four text checks and **none of
the twelve two-tool checks**. Two Qwen 4 plans compiled and passed their
own final reviews. The independent checker rejected both. One put the
required suffix before the observed value. The other returned the
intermediate sector without consulting the second service. The explicit
role fixed a specific intent error in this sample but did not solve
composition. The batch consumed 246,878 tokens across 145 calls, up
from 202,600 tokens across 131 calls in `transfer`.

The same build was used for the six cold business controls. No plan
compiled. The two Amazon trials stopped at contract or input admission.
Both SlimFaas trials reached the contract limit. Qwen 4 requested
clarification for DeckCraft and Qwen 3.6 exhausted generation. The local
DeckCraft CLI was absent. No shopping site, repository publication,
business service or presentation delivery was attempted.

`d92669cd` addresses the operand inversion for the single-observation
string binding. In the compact offer the model can specify a prefix and
a suffix independently. The host inserts the exact selected output
between them, leaving both null for an unchanged reference. General
ordered concatenation remains available. The final review independently
reads actual operands from TaskPlan and identifies the text before and
after the referenced result. Tests now also exercise both affixes
together, historical references and a repeated observation. They check
that an invented literal, empty affix or foreign source is rejected.

The `ordered` batch on that commit produced no checked two-tool plans.
Eight requests exceeded admission and four responses reached their
output limit. Qwen 3.6 used the general concat alternative even when a
direct reference was requested. In one case it joined a shelf code to
itself. The `ordinary` batch on the same commit verified 1/4 single
operations and 2/4 five-operation trials. The one correct single-operation
trace selected the starting index instead of the total. Both values were
one. The other three trials omitted the count. The execution oracle
cannot distinguish those two interpretations of the same numeral.

The final production commit `96d1e98b` groups the exact passages
between repeated numeric anchors and keeps every candidate separately
addressable. The first simple text binding now uses the selected
observation once. The existing schema evidence action reopens general
expressions. A regression test verifies that a repeated observation is
accepted there. The targeted recheck covers the direct binding and
arithmetic. The two transformed read fixtures were not repeated after
several unsuccessful attempts. Their most recent results remain failures.

In `direct`, Qwen 4 warm produced a two-read plan that passed the
independent artifact check in nine calls and 13,578 tokens. It passed
the first output unchanged into the second service, then returned the
room. The maximum admitted estimate for that trial was 6,853. Qwen 4
cold made no progress. Qwen 3.6 selected the same consumer four times
in each run. Its cold run requested the unchanged binding correctly
on every attempt but did not stop to return the result. Both Qwen 3.6
trials eventually exceeded admission. The tally improved from 0/4 on the
immediately previous direct subset to 1/4, matching the first build with
a different successful model. There is no reproducible multi-tool win.

The final ordinary subset `passages` improved to 5/8 traces with 17
verified operations, 26 calls and 31,083 tokens. The preceding
`ordinary` subset had 3/8 with 11 verified operations, 35 calls and
58,502 tokens. Five-operation verification changed from 2/4 to 3/4.
Single-operation verification changed from 1/4 to 2/4. Only Qwen 4 warm
selected the correct occurrence of one in the new request. Qwen 3.6
cold selected the index, Qwen 4 cold omitted the count and Qwen 3.6
warm proposed an unnecessary caller parameter. This remaining weakness
is visible only by inspecting the decisions. Correct numeric output
alone does not establish correct source selection.

## Final capacity retest

The final `expanded` result regressed to **1/4**. Qwen 4 cold reached
16 linked global reviews, verified all 500 operations in 80 calls and
consumed 76,293 tokens. Planning took 165.350 seconds and execution
0.848 seconds. Qwen 4 warm reached the second review page. Generation
ended at 2,048 tokens with 496 tasks accepted. The plan was never approved. Qwen 3.6 cold
chose detailed indexing and the warm trial introduced a caller parameter
for a supplied constant. Both stopped at the 8,192-token output limit.

Each initial request had the same complete request digest, prompt and
response grammar as the corresponding earlier `capacity` trial. The two
models did verify 500 operations on that earlier build. This retest did
not reproduce that outcome. These small samples cannot establish a
cause for the variability or a universal ranking. The most consistent
observed result was Qwen 4 on the cold expanded control.

| Latest build, cold and warm | Qwen 4 | Qwen 3.6 |
| --- | --- | --- |
| 1 operation, verified | 1/2 | 1/2 |
| 5 operations, verified | 1/2 | 2/2 |
| 500 operations, expanded, verified | 1/2 | 0/2 |
| Two reads with unchanged input, plan checked | 1/2 | 0/2 |
| Operations executed and verified | 506 | 11 |
| Planning calls | 178 | 55 |
| Reported tokens | 152,984 | 102,235 |

The last three batches on `96d1e98b` consumed 255,219 model tokens
over 233 calls. Planning took 655.425 seconds and verified execution
2.050 seconds. The 517 verified operations exclude every unexecuted
declaration. Across the two arithmetic batches on this commit, 183
calls used 170,539 tokens, or 0.354 calls and 329.9 tokens per verified
operation including failures. The largest estimated input was 7,928.
The median was 1,141, p95 was 6,206 and peak reported model input was
3,345. The p95 goal of 5,000 remains open. Global review peaked at 4,319.
Two implementation requests hit the lower phase limit and one repair
estimated at 10,432 was blocked. Five responses were truncated. None
of the three corrections registered an effective change.

Across the entire experiment, the ledgers account for 86 trials on six
builds. The following totals describe the work performed across all runs.
The qualification results remain separate by build.
1,022 calls consumed 1,347,281 tokens. All admitted estimates stayed
within their phase limits and at or below 7,994. There were 33 input
refusals before dispatch, including 17 during implementation selection,
eight during drafting and eight during replanning. There were no strict
schema refusals. Eighteen responses reached generation limits. Two of
23 corrections registered a change and neither rescued its trial.

## Measured ledgers

The [ordinary and expanded trials](mac-provenance-controls.csv) and
[their individual call records](mac-provenance-controls-calls.csv) use the
historical checkers. The [generic trials](mac-provenance.csv) and
[generic call records](mac-provenance-calls.csv) report plan checks.
The [aggregate data](mac-provenance.json) separates models, builds,
phases, accepted declarations and verified executions.

| Batch | Build | Trials | Compiled | Plan checks | Trace checks | Calls | Tokens | Input p50 | p95 | Max | Size refusals | Truncated |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| transfer | 6509eee0 | 16 | 5 | 5 | – | 131 | 202,600 | 3,394 | 7,168 | 7,991 | 9 | 2 |
| roles | f1bea7ef | 16 | 6 | 4 | – | 145 | 246,878 | 3,822 | 7,408 | 7,981 | 8 | 1 |
| ordered | d92669cd | 12 | 0 | 0 | – | 103 | 197,160 | 3,725 | 7,540 | 7,994 | 8 | 4 |
| direct | 96d1e98b | 4 | 1 | 1 | – | 50 | 84,680 | 3,590 | 7,639 | 7,928 | 2 | 0 |
| counts | 4740a1c3 | 4 | 0 | – | 0 | 19 | 26,725 | 3,120 | 6,665 | 6,665 | 1 | 1 |
| natural | 6d915faa | 4 | 4 | – | 4 | 12 | 8,682 | 1,695.5 | 2,870 | 2,870 | 0 | 0 |
| capacity | 6d915faa | 4 | 3 | – | 3 | 304 | 267,239 | 1,140 | 4,319 | 4,319 | 0 | 1 |
| business | f1bea7ef | 6 | 0 | – | – | 40 | 84,276 | 5,133 | 7,151 | 7,540 | 4 | 1 |
| ordinary | d92669cd | 8 | 3 | – | 3 | 35 | 58,502 | 3,111 | 6,145 | 7,702 | 0 | 3 |
| passages | 96d1e98b | 8 | 5 | – | 5 | 26 | 31,083 | 1,730 | 7,182 | 7,607 | 1 | 2 |
| expanded | 96d1e98b | 4 | 1 | – | 1 | 157 | 139,456 | 1,141 | 4,319 | 6,206 | 0 | 3 |

Each batch above uses one immutable build. The initial count experiment and its
replacement include the same five-operation request. Counts include failed trials. A plan
check compares a compiled planning-only artifact with its fixture. A trace
check requires execution. A dash indicates a check outside that batch.

### Trial outcomes

The final column shows the last diagnostic or the strongest check reached.
The two ledgers retain intermediate findings, timings and admission decisions.

| Batch | Case | Qwen | Start | Tasks accepted | Calls | Tokens | Outcome |
| --- | --- | --- | --- | --- | --- | --- | --- |
| transfer | text-copper | 4 | cold | 5 | 3 | 2,243 | Plan checked |
| transfer | text-copper | 4 | warm | 5 | 3 | 2,164 | Plan checked |
| transfer | text-copper | 3.6 | cold | 5 | 3 | 2,128 | Plan checked |
| transfer | text-copper | 3.6 | warm | 5 | 3 | 2,278 | Plan checked |
| transfer | relay-cedar | 4 | cold | 1 | 8 | 11,653 | MODEL_INPUT_LIMIT |
| transfer | relay-cedar | 4 | warm | 1 | 6 | 8,459 | CONSTRUCTION_CONTRACT_LIMIT |
| transfer | relay-cedar | 3.6 | cold | 5 | 16 | 28,290 | MODEL_INPUT_LIMIT |
| transfer | relay-cedar | 3.6 | warm | 3 | 11 | 18,271 | MODEL_INPUT_LIMIT |
| transfer | relay-slate | 3.6 | cold | 2 | 8 | 11,780 | MODEL_INPUT_LIMIT |
| transfer | relay-slate | 3.6 | warm | 5 | 16 | 29,037 | MODEL_INPUT_LIMIT |
| transfer | relay-slate | 4 | cold | 2 | 9 | 13,702 | MODEL_INPUT_LIMIT |
| transfer | relay-slate | 4 | warm | 1 | 7 | 9,392 | CONSTRUCTION_CONTRACT_LIMIT |
| transfer | relay-amber | 4 | cold | 2 | 15 | 27,777 | MODEL_INPUT_LIMIT |
| transfer | relay-amber | 4 | warm | 1 | 7 | 10,801 | CONSTRUCTION_REVIEW_INCONCLUSIVE |
| transfer | relay-amber | 3.6 | cold | 0 | 7 | 11,246 | CONSTRUCTION_REVIEW_INCONCLUSIVE |
| transfer | relay-amber | 3.6 | warm | 2 | 9 | 13,379 | Plan checked |
| roles | text-copper | 4 | cold | 5 | 3 | 2,162 | Plan checked |
| roles | text-copper | 4 | warm | 5 | 3 | 2,099 | Plan checked |
| roles | text-copper | 3.6 | cold | 5 | 3 | 2,324 | Plan checked |
| roles | text-copper | 3.6 | warm | 5 | 3 | 2,219 | Plan checked |
| roles | relay-cedar | 4 | cold | 2 | 9 | 13,779 | Compiled, check failed |
| roles | relay-cedar | 4 | warm | 1 | 9 | 20,971 | MODEL_OUTPUT_LIMIT |
| roles | relay-cedar | 3.6 | cold | 0 | 8 | 18,631 | CONTRACT_UNSATISFIED |
| roles | relay-cedar | 3.6 | warm | 5 | 16 | 28,660 | MODEL_INPUT_LIMIT |
| roles | relay-slate | 3.6 | cold | 5 | 16 | 28,806 | MODEL_INPUT_LIMIT |
| roles | relay-slate | 3.6 | warm | 4 | 16 | 28,407 | CONSTRUCTION_CONTRACT_LIMIT |
| roles | relay-slate | 4 | cold | 1 | 9 | 14,598 | Compiled, check failed |
| roles | relay-slate | 4 | warm | 1 | 7 | 9,251 | MODEL_INPUT_LIMIT |
| roles | relay-amber | 4 | cold | 0 | 7 | 9,512 | CONSTRUCTION_CONTRACT_LIMIT |
| roles | relay-amber | 4 | warm | 2 | 13 | 23,073 | CONSTRUCTION_EVIDENCE_LIMIT |
| roles | relay-amber | 3.6 | cold | 3 | 13 | 22,707 | MODEL_INPUT_LIMIT |
| roles | relay-amber | 3.6 | warm | 3 | 10 | 19,679 | MODEL_INPUT_LIMIT |
| ordered | relay-cedar | 4 | cold | 0 | 1 | 8,653 | MODEL_OUTPUT_LIMIT |
| ordered | relay-cedar | 4 | warm | 0 | 5 | 13,957 | MODEL_OUTPUT_LIMIT |
| ordered | relay-cedar | 3.6 | cold | 0 | 2 | 9,826 | MODEL_OUTPUT_LIMIT |
| ordered | relay-cedar | 3.6 | warm | 1 | 7 | 10,252 | MODEL_INPUT_LIMIT |
| ordered | relay-slate | 3.6 | cold | 5 | 16 | 29,002 | MODEL_INPUT_LIMIT |
| ordered | relay-slate | 3.6 | warm | 5 | 16 | 29,099 | MODEL_INPUT_LIMIT |
| ordered | relay-slate | 4 | cold | 1 | 9 | 15,320 | CONSTRUCTION_CONTRACT_LIMIT |
| ordered | relay-slate | 4 | warm | 0 | 4 | 12,567 | MODEL_OUTPUT_LIMIT |
| ordered | relay-amber | 4 | cold | 1 | 7 | 8,923 | MODEL_INPUT_LIMIT |
| ordered | relay-amber | 4 | warm | 1 | 7 | 9,042 | MODEL_INPUT_LIMIT |
| ordered | relay-amber | 3.6 | cold | 5 | 16 | 28,382 | MODEL_INPUT_LIMIT |
| ordered | relay-amber | 3.6 | warm | 3 | 13 | 22,137 | MODEL_INPUT_LIMIT |
| direct | relay-amber | 4 | cold | 0 | 9 | 12,950 | REPLAN_NO_PROGRESS |
| direct | relay-amber | 4 | warm | 2 | 9 | 13,578 | Plan checked |
| direct | relay-amber | 3.6 | cold | 5 | 16 | 29,120 | MODEL_INPUT_LIMIT |
| direct | relay-amber | 3.6 | warm | 5 | 16 | 29,032 | MODEL_INPUT_LIMIT |
| counts | sum-5 | 4 | cold | 0 | 5 | 5,297 | MODEL_INPUT_LIMIT |
| counts | sum-5 | 4 | warm | 0 | 4 | 2,844 | REPLAN_NO_PROGRESS |
| counts | sum-5 | 3.6 | cold | 0 | 3 | 10,879 | MODEL_OUTPUT_LIMIT |
| counts | sum-5 | 3.6 | warm | 0 | 7 | 7,705 | REPLAN_NO_PROGRESS |
| natural | sum-5 | 4 | cold | 5 | 3 | 2,162 | Trace verified |
| natural | sum-5 | 4 | warm | 5 | 3 | 2,241 | Trace verified |
| natural | sum-5 | 3.6 | cold | 5 | 3 | 2,158 | Trace verified |
| natural | sum-5 | 3.6 | warm | 5 | 3 | 2,121 | Trace verified |
| capacity | sum-500 | 4 | cold | 500 | 80 | 76,813 | Trace verified |
| capacity | sum-500 | 4 | warm | 500 | 80 | 76,362 | Trace verified |
| capacity | sum-500 | 3.6 | cold | 500 | 80 | 77,223 | Trace verified |
| capacity | sum-500 | 3.6 | warm | 496 | 64 | 36,841 | MODEL_OUTPUT_LIMIT |
| business | amazon | 4 | cold | 0 | 10 | 18,373 | CONSTRUCTION_CONTRACT_LIMIT |
| business | amazon | 3.6 | cold | 2 | 8 | 15,265 | MODEL_INPUT_LIMIT |
| business | deckcraft | 3.6 | cold | 0 | 3 | 12,058 | MODEL_OUTPUT_LIMIT |
| business | deckcraft | 4 | cold | 0 | 3 | 5,604 | clarification |
| business | code-local | 4 | cold | 1 | 10 | 21,798 | CONSTRUCTION_CONTRACT_LIMIT |
| business | code-local | 3.6 | cold | 1 | 6 | 11,178 | CONSTRUCTION_CONTRACT_LIMIT |
| ordinary | sum-1 | 3.6 | cold | 0 | 4 | 3,821 | REPLAN_NO_PROGRESS |
| ordinary | sum-1 | 3.6 | warm | 0 | 4 | 12,027 | MODEL_OUTPUT_LIMIT |
| ordinary | sum-1 | 4 | cold | 1 | 4 | 3,523 | Trace verified |
| ordinary | sum-1 | 4 | warm | 0 | 4 | 11,989 | MODEL_OUTPUT_LIMIT |
| ordinary | sum-5 | 4 | cold | 0 | 9 | 10,769 | REPLAN_NO_PROGRESS |
| ordinary | sum-5 | 4 | warm | 5 | 3 | 2,179 | Trace verified |
| ordinary | sum-5 | 3.6 | cold | 0 | 4 | 12,005 | MODEL_OUTPUT_LIMIT |
| ordinary | sum-5 | 3.6 | warm | 5 | 3 | 2,189 | Trace verified |
| passages | sum-1 | 3.6 | cold | 1 | 3 | 1,859 | Trace verified |
| passages | sum-1 | 3.6 | warm | 0 | 3 | 10,700 | MODEL_OUTPUT_LIMIT |
| passages | sum-1 | 4 | cold | 0 | 5 | 5,903 | MODEL_INPUT_LIMIT |
| passages | sum-1 | 4 | warm | 1 | 3 | 1,965 | Trace verified |
| passages | sum-5 | 4 | cold | 0 | 3 | 4,093 | CONSTRUCTION_REVIEW_INCONCLUSIVE |
| passages | sum-5 | 4 | warm | 5 | 3 | 2,129 | Trace verified |
| passages | sum-5 | 3.6 | cold | 5 | 3 | 2,186 | Trace verified |
| passages | sum-5 | 3.6 | warm | 5 | 3 | 2,248 | Trace verified |
| expanded | sum-500 | 4 | cold | 500 | 80 | 76,293 | Trace verified |
| expanded | sum-500 | 4 | warm | 496 | 66 | 36,073 | CONSTRUCTION_REVIEW_INCONCLUSIVE |
| expanded | sum-500 | 3.6 | cold | 0 | 6 | 14,081 | MODEL_OUTPUT_LIMIT |
| expanded | sum-500 | 3.6 | warm | 0 | 5 | 13,009 | MODEL_OUTPUT_LIMIT |

### Resource use

CPU is host process time. Sampled peak Ollama RSS and system swap are
maxima across trials in MiB. Swap includes unrelated activity. The two
time columns sum planner and execution wall time in milliseconds.
Schema sizes are maxima in bytes. Corrections and effective changes are
reported separately. An accepted edit need not rescue a trial.

| Batch | Planning ms | Execution ms | CPU ms | Ollama peak MiB | Swap MiB | Schema bytes | Corrections | Effective | Repeats | Schema refusals |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| transfer | 268,520 | 0 | 88,179 | 24,328.6 | 4,104.1 | 13,042 | 2 | 0 | 0 | 0 |
| roles | 432,034 | 0 | 106,685 | 24,230.2 | 3,992.1 | 13,953 | 7 | 0 | 0 | 0 |
| ordered | 488,594 | 0 | 73,576 | 24,206 | 3,936.1 | 9,128 | 2 | 0 | 0 | 0 |
| direct | 82,289 | 0 | 28,540 | 24,272.9 | 3,920.1 | 7,452 | 0 | 0 | 0 | 0 |
| counts | 102,106 | 0 | 22,477 | 23,884.7 | 3,433.9 | 15,191 | 4 | 0 | 0 | 0 |
| natural | 23,196 | 981 | 13,204 | 23,753.5 | 3,433.9 | 1,686 | 0 | 0 | 0 | 0 |
| capacity | 604,316 | 2,216 | 141,584 | 26,234 | 4,218.6 | 1,942 | 0 | 0 | 0 | 0 |
| business | 184,371 | 0 | 39,632 | 24,052.9 | 3,960.1 | 12,974 | 2 | 1 | 0 | 0 |
| ordinary | 276,341 | 732 | 46,866 | 24,012 | 3,928.1 | 13,040 | 3 | 1 | 0 | 0 |
| passages | 147,540 | 1,202 | 34,595 | 23,942.8 | 3,920.1 | 16,735 | 1 | 0 | 0 | 0 |
| expanded | 425,596 | 848 | 86,742 | 24,996.5 | 5,300.3 | 13,169 | 2 | 0 | 0 | 0 |

### Admission by phase

The following phases cover the latest targeted retests. Estimates include the response
grammar and are distinct from the model's actual tokenizer counts.
Percentiles use admitted requests only. Refused estimates remain separate.
The JSON summary breaks these measurements down by batch and model.

| Phase | Admitted | Input p50 | p95 | Max | Schema p50 | p95 | Max | Refused | Refused max |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| construction_discovery | 17 | 2,837 | 5,477 | 5,477 | 228 | 1,653 | 1,653 | 0 | – |
| construction_draft | 158 | 1,140 | 6,853 | 7,928 | 268 | 2,466 | 5,579 | 0 | – |
| construction_global_judge | 25 | 4,283 | 4,319 | 4,319 | 647 | 647 | 648 | 0 | – |
| construction_implementation | 11 | 3,600 | 4,232 | 4,232 | 1,327 | 1,522 | 1,522 | 2 | 7,081 |
| construction_intent | 18 | 1,697 | 3,408 | 3,408 | 567 | 1,613 | 1,613 | 0 | – |
| construction_local_judge | 1 | 3,163 | 3,163 | 3,163 | 426 | 426 | 426 | 0 | – |
| construction_select | 2 | 2,642.5 | 2,652 | 2,652 | 966 | 966 | 966 | 0 | – |
| replan | 1 | 7,607 | 7,607 | 7,607 | 5,575 | 5,575 | 5,575 | 1 | 10,432 |

## Implementation cost and scope

Relative to `785392a7`, `96d1e98b` changed 12 production files in
Flow.Planning with 280 additions and 83 deletions. The C# source total
rose from 34,904 to 35,101 lines. A textual count of control-flow keywords
(`if`, `switch`, `while`, `for`, `foreach`, `catch`) and short-circuit
operators rose from 13,694 to 13,759. It includes prose and measures textual
size. Cyclomatic complexity was not measured. Three test files
gained 277 lines and lost 46. The engine is larger. Most of the new code
protects issued choices, translates the compact form or tests recovery.

There is still one incremental coordinator, TaskPlan, compiler, approval
path and runtime. The number menu examines at most 33 eligible anchors
in a bounded page. The invocation lookup uses a small existing directory.
The read projection walks actual bindings and adds one link per output
use. Its work and extra space grow linearly with the bounded expressions
and their references. An oversized optional review index falls back to
the ordinary request. The smaller recorded arithmetic and string forms
remain limited to equivalent typed operations with checked predecessor
and delivery links. No operation name, benchmark answer or language
lookup controls the planner.

## Deterministic validation

The [matched scale and catalog data](mac-provenance-scale.json) compare
the previous measured code `cdbcc17f` with `96d1e98b`. The intervening
`785392a7` commit changed only documentation and evidence. All 104
historical scale tests passed with the same aggregate request metrics
and zero admission refusals. The 2,202 measured decisions had a median
estimate of 5,959.5 tokens, p95 of 7,387 and maximum of 7,997.

Across the 75 instrumented fixtures, CPU time changed from 148,686 to
148,393 ms (−0.2%) and cumulative allocations from 221,039,364,048 to
219,555,717,280 bytes (−0.7%). Per-trial allocations are unavailable for
the live model runs. The 16 scripted catalog fixtures passed with seeds
37,813 and 79,379 at lengths 1, 5, 10, 20, 50, 100, 250 and 500.
They covered 1,872 read tasks and peaked at 7,879 estimated input tokens.
Aggregate planning time changed from 20,216.7 to 20,199.2 ms, compilation
from 56.1 to 34.3 ms and execution from 66.7 to 74.2 ms. These are single
paired samples, so small differences should be interpreted cautiously.

The Release benchmark build passed with warnings as errors, along with
35 Python checks. The scale and seeded tests overlap the planning suite.
See [PR #123](https://github.com/GnouGo/GnouGo/pull/123) for the full
host, package, native smoke and CI results.

## Next work

1. Reproduce the decision to repeat a completed consumer with a new
   fixture where a second invocation really is necessary in one variant.
   Compare the exact existing request arguments and returned port with
   the proposed purpose before another read. Preserve legitimate fan-out
   and repeated reads with different inputs.
2. Test the final judge independently on paired valid and invalid plans.
   Hold the request and types constant and change only the source port,
   operand order or missing consumer. Record false acceptance separately
   from input refusal and lack of context.
3. Investigate provider generation ending at a length limit with short
   visible responses, including early stops in review. Preserve raw local
   receipts and the prohibition on accepting incomplete responses. Keep
   the ordinary budgets, the frozen oracles and external approvals intact.
