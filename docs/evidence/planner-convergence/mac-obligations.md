# Local read composition and obligation tracking

Against the reference, the final build verified **9/10 ordinary
arithmetic traces** and **3/40 two-read plans**, up from 5/10 and 1/40.
Three main-batch plans reaching final review failed independent checks.
On the first-use catalogs only 1/10 passed, with one more false
acceptance. No business case compiled. The new decisions reduce some
work, but the results do not support unattended use.

See the [outcome tables](#outcome-tables), [first-use results](#first-use-set-c),
[scale measurements](#matched-scale-measurements) and [reproduction steps](#reproduction-and-interpretation).

## Scope and separation

The reference executable came from `9e50f2aa`. Commit `106f340f` froze
the additional cases and checker before the production edits. Its entire
`src` tree is identical to the reference
(`21a0e31279583b0f99a2e60486073f9be603a4af`). New fixtures and reasoning
profiles require that harness. The CSVs retain the actual launch commit
for each batch. No historical run contributes to an improvement estimate.

* A covers the existing text, single read, relay, arithmetic and business
  cases. B adds seven two-read development cases. Each relay and B case
  uses a cold and warm session per model on each revision. Pairing is by
  case, start, model digest, profile and capacity. These are 20 matched
  trials per model from ten requests. Warm sessions share a resident
  deployment but start with new planning state.
* C reserves five further requests, with shuffled catalogs of 2, 5, 20,
  100 and 500 operations, for the frozen candidate only. These are
  planning-only checks. The benchmark excludes fixture expectations
  from model input. The metadata-only tools fail on invocation.
* The catalog seeds govern the shuffle. The planner adapter does not
  set an inference seed and the relay preserves the request. Cache state,
  model sampling, test activity and thermal effects can affect timings and
  outcomes. The JSON uses descriptive 95% Wilson intervals per batch and
  reports paired gains and losses. Repeated starts are correlated.
* Ordinary trials retain 64 calls and 300 nodes. Only the isolated
  100, 250 and 500 arithmetic controls use 512 calls and 5,000 nodes.
  Verification requires the original count, each predecessor, operand and
  independently checked integer trace. Final review alone establishes
  neither execution nor independent success. Business scenarios stay
  in planning. A business comparison counts compilation only.

The local server ran on loopback with cloud access disabled, one loaded
model, one parallel request and a 32,768-token effective context. Both
native controls reported MLX with the full model in accelerated memory.
The runner checked the model digest for each dispatch. The first-token
timer includes visible or thinking tokens. CPU, allocation and peak host
figures describe the benchmark process. The model process and swap samples
are separate. The original executable omitted allocation bytes. Blank
fields mean unavailable. Private messages, responses, raw logs, session
IDs and authentication data stay outside the report.

## Historical cross-check

Recomputing the [provenance trials](mac-provenance.csv) and
[controls](mac-provenance-controls.csv) gives these results.

| Production | Batch | Outcome |
| --- | --- | --- |
| `96d1e98b` | passages | 5/8 traces verified |
| `96d1e98b` | expanded | 1/4 at 500 verified |
| `96d1e98b` | direct | 1/4 two-read plans verified |
| `f1bea7ef` | business | 0/6 compiled |

Across the three `96d1e98b` batches, 233 dispatched requests had median
1,141, p95 6,206 and maximum 7,928 estimated input tokens. Global review
peaked at 4,319. A rejected repair cost 10,432 estimated tokens including
7,488 for its schema. Five truncated responses accounted for 28,672 of
52,359 output tokens (54.8%). Across the six historical provenance builds,
2 of 23 corrections registered an effective change. Neither reached
compilation. The trials include failures before an editable candidate
existed, unsuccessful reselections, admission refusals and incomplete
outputs. A changed candidate is a local milestone. It cannot certify
delivery or imply that a later success was caused by the patch.

## Estimation audit

The nine historical call ledgers in `scripts/analyze-local-ollama.py`
contain 6,304 dispatches, 256 prepared rows and 175 refusals. One dispatch
lacks paired usage. The following ratios divide the unchanged complete
request estimate by the native input count. Quantiles use nearest ranks
and the median averages both central observations for even samples.

| Ollama deployment | Calls | P5 | Median | P95 | P99 | Max |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 | 3,210 | 1.507 | 3.435 | 4.127 | 6.154 | 9.989 |
| Qwen 3.6 | 3,093 | 1.556 | 3.545 | 4.122 | 7.151 | 9.598 |
| Pooled calibration only | 6,303 | 1.513 | 3.462 | 4.122 | 6.703 | 9.989 |

Maximum absolute overestimate was 7,052 tokens. The 27.68% schema share
uses every measured request in the denominator, even the 201 with unknown
schema cost. On 6,102 complete pairs the share is 29.07%. Component
telemetry covers 4,546 pairs. Prompt bytes sum the measured components
outside the response schema and request envelope. The envelope is the
measured serialization overhead. The native counter does not attribute
individual tokens to contracts, diagnostics, schema or HTTP framing.

A shadow calculation removes only the separately measured schema estimate
for native structured output. On the 6,102 historical complete pairs the
median ratio changes from 3.458 to 2.614, p95 from 3.905 to 2.809 and
maximum absolute error from 7,052 to 3,286 tokens. No observed pair was
underestimated. This result is conditional on prior admission. The native
counter cannot prove that a schema consumes zero context, and blocked
requests have no counterfactual usage. No production estimate, unknown
provider fallback, phase ceiling, financial hold or retry policy changed.

## Production size

From `9e50f2aa` to `fca9973c`, 19 production files gained 417 lines
and lost 101. Flow.Planning rose from 35,101 to 35,386 lines and
Flow.Core/Planning from 2,155 to 2,186. Using the earlier textual count of
`if`, `switch`, `while`, `for`, `foreach`, `catch`, `&&` and `||`, the two
counts rose from 13,759 to 13,863 and 210 to 218. This includes comments
and strings. The engine grew. The new draft shares the coordinator,
TaskPlan, compiler, checkpoints and approval path. Ordered operands
replace the fresh affix grammar. The old pair remains decodable.
A single index now describes actual bindings on local, global and
paginated read reviews. Optional links drop out if the whole request
would exceed capacity.

## Focused regressions and paired fragment sizes

The reference repeated the same consumer four times in both Qwen 3.6
relay-cedar starts. Before the fix, the exact-repeat and reordered-names
tests both awarded progress. The two signals now differ. A checkpoint
still records an accepted invocation. A repeated individual read of the
same source alone no longer resets the useful-state counter. A first
implementation also stopped 11 legitimate independent-read tests.
The repair preserved multiplicity within co-authored batches and all
11 passed again. The comparison deliberately stops across effects and
control boundaries and does not infer a freshness policy from prose.
Independent reads with no structured indication of distinct samples
remain ambiguous. An explanation for an additional read is recorded
without granting permission or establishing completion.

In `FreshReadsComposeThroughOneExplicitRuntimeTransformation`, both
variants used the same five-operation catalog including a write and
historical decoys. The four matched pairs cover an unchanged reference,
preceding text, following text and surrounding text. Each run restored a
checkpoint, completed review and checked the two calls and return in the
in-memory test fixture. No inference provider participated in these tests.

| Fragment | Verified | Calls | Total estimated input | Largest request | Corrections | Total test clock |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Individual | 4/4 | 36 | 125,203 | 6,939 | 0 | 711 ms |
| Linked | 4/4 | 24 | 67,893 | 3,865 | 0 | 195 ms |

These times include scripted decisions, assertions and in-memory execution.
They are sensitive to test order and concurrent work. The estimates fell
45.8%. No provider output tokens were measured here. Neither automatic
delivery nor automatic business approval accounts for the two decisions
saved in discovery and drafting plus the intermediate continuation.
A separate linked integer case also passed in six calls with a peak
of 3,759 and 16,871 estimated tokens in total. It has no matched
individual run.

A single consumer argument with the wrong observation order previously
required 12,179 estimated tokens and a 7,804-byte schema. The same
fixture now requires 4,071 estimated tokens and 2,893 schema bytes.
The two visible sources remain selectable. A later source, revoked
contract, changed fixed sibling or literal-only replacement cannot
acquire repair authority. A separate evidence request can reopen the
general expression grammar.

Six single-property perturbations of a cloned review changed visible
evidence for the supplied literal, operand order, missing observation,
guard, premature return or extra read. Changing only an operation
objective left the evidence unchanged. Other checks substitute a
same-typed producer, change permissions, replay the previous wire
format and preserve repeated uses inside a nested scope. These tests
measure evidence sensitivity. They cannot establish a model's false
negative rate on rejected plans.

The 500-task scripted recorded sequences took 80 calls each including
16 reviews. Peak input was 3,953 for numbers and 4,349 for text.
The two unfamiliar 500-task catalogs (seeds 79379 and 37813) each
needed 113 decisions and peaked at 7,898. These are deterministic
compiler and recovery exercises with simulated runtime inputs.

## Matched scale measurements

All 104 [matched tests](mac-obligations-scale.json) passed with zero
refusals on each side. Each used 2,202 measured decisions. P95 rose from
7,387 to 7,406, maximum stayed at 7,997 and summed estimates rose from
12,947,170 to 12,979,023. Schema bytes stayed at 12,655,685. The extra
progress and review facts cost input here. The 5,000-token goal is open.

On the 75 cases with resource counters, managed allocations rose from
221.01 GB on the reference to 238.79 GB on the first implementation
(`f9ff5130`). Limiting the comparison to observations preceding an
individual decision brought them back to 221.45 GB on `b451e86b`.
The [intermediate measurement](mac-obligations-initial-scale.json) used
221.37 GB on `48b911bb` and the final one used 221.52 GB on `fca9973c`.
All five use the same test set. CPU totals were 183.99, 184.93, 190.59,
169.39 and 185.60 seconds respectively,
with other tests and inference running.
Array sizes and the number of serialized plans matter in addition to
model request size.

| Maximum estimated input at 500 tasks | Reference | Candidate |
| --- | ---: | ---: |
| Intent | 3,324 | 3,324 |
| Selection | 3,369 | 3,389 |
| Implementation | 3,958 | 3,958 |
| Discovery | 3,913 | 3,913 |
| Construction | 7,863 | 7,863 |
| Scoped correction | 7,306 | 7,306 |
| Forced-recovery cases, all phases | 7,757 | 7,776 |
| Local review | 7,050 | 7,050 |
| Global review | 7,997 | 7,997 |
| Separate final composition probes | 7,171 | 7,171 |

These are phase maxima across 18 scale rows at 500 tasks plus the
last-span probes. Seven of the 18 cases force recovery. Recovery restores
issued work and is not a new inference phase. The maxima include the full
calls in these cases. No prompt is charged for restoring a receipt.

## Interrupted pilot

The [pilot ledger](mac-obligations-pilot.json) on `b451e86b` records 11
starts and 52 confirmed HTTP completions, 59,073 input tokens and 16,494
output tokens. Three responses reached the generation limit. Of nine
terminal results, two reached final review and only one passed the
independent check. The other accepted plan failed the checker. The two
remaining starts both count as failures. Qwen 3.6 stopped advancing
before dispatch three on the warm cedar case and before dispatch five
on the cold amber case. The warm amber case was never started on that
build. All earlier dispatched requests in those sessions had matched
completion receipts. No pending delivery was retried.

The journal recomputed a different token reservation after a repeated
operation list had moved into a shared schema definition. The mismatch
prevented dispatch. A regression test failed before the fix. An offline
replay with the two completed receipts reached the third request on
`48b911bb`. The replay used a local stub for that request and did not
count as an inference trial. The fixed build also uses the existing
source index to offer integer literals from the request on the first
argument of an eligible linked draft. A new complete comparison uses
fresh sessions on the fixed executable.

## Reproduction and interpretation

Follow the [local protocol](../../local-ollama-qualification.md) with a
private directory under ignored artifacts. Native checks on Ollama
0.40.26 returned the expected simple, nested, recursive and nonstreaming
results. The intentional one-token negative controls stopped for length.
Both named low and high and the separate Boolean true setting returned
the expected result on their respective deployments. The exported trial
rows include both model digests. The SHA-256 digests of the frozen files
in `tests/GnOuGo.Agent.Planning.Benchmark` are listed below. The JSON files
contain the golden cases, contracts and expected values. The last file
implements the separate structural and compiled artifact check.

| File | SHA-256 |
| --- | --- |
| LocalGeneralization.json | `334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2` |
| LocalComposition.json | `d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259` |
| LocalTransfer.json | `b43f822743fc43433c750040e34d638d17dcd7f412f0d34eeba5981f9a77f28f` |
| LocalGeneralization.cs | `dda68b9c504bc776a7fadfacc300413321b98db7ca828e5c0a4c946349ea518f` |

For each batch use the Release executable at the recorded commit, a fresh
directory and `scripts/run-local-ollama.py "$q/$batch" --inspect` with
the following options and `--cases` values. The runner follows manifest
order. This experiment retained the built output directories and selected
the corresponding executable as the driver's `PROGRAM` for each revision.
No source checkout was copied. The `baseline-` batches use `9e50f2aa` and
the `frozen-` batches use `106f340f`. The intermediate `candidate-` batches use
`48b911bb` and the final `grounded-` batches use `fca9973c`. The latter
was frozen before C. The replication uses fresh starts in its own batch.

| Batch suffix | Options | Cases |
| --- | --- | --- |
| relay | `--generic` | relay-amber relay-cedar relay-slate |
| single | `--generic --cold-only` | text-copper text-indigo source-mica source-ochre |
| ordinary | `--verify --cold-only` | sum-1 sum-5 sum-10 sum-20 sum-50 |
| business | `--cold-only` | amazon deckcraft code-local |
| capacity | `--verify --expanded --cold-only` | sum-100 sum-250 sum-500 |
| replication | `--verify --expanded` | sum-500 |
| dev | `--generic` | dev-tin dev-ash dev-larch dev-violet dev-birch dev-flint dev-sage |
| phased | `--verify --phased --cold-only` | sum-5 |
| thinking | `--verify --thinking --cold-only` | sum-5 |
| blind | `--generic --cold-only` | blind-poppy blind-elm blind-orbit blind-teal blind-moss |

Run the scoring command for each batch, using `--generic` only for
planning fixtures. Keep separate measured exports for [plans](mac-obligations-plans.csv),
[controls](mac-obligations-controls.csv), [phased](mac-obligations-phased.csv)
and [always-on](mac-obligations-thinking.csv) with `--inspection-counts`.
Use the appropriate profile switch and keep each calls CSV beside its trial
CSV. From the repository root, recompute the [analysis](mac-obligations.json)
offline with the following command.

```sh
p=docs/evidence/planner-convergence/mac-obligations
python3 scripts/analyze-local-ollama.py "$p-plans.csv" "$p-controls.csv" \
    "$p-phased.csv" "$p-thinking.csv" > "$p.json"
```

`planGenerated` and `finalReview` require a final review state with an
artifact hash. `compiled` additionally checks for emitted YAML. These
are correlated endpoint measures. They omit intermediate compiler
successes with unresolved review findings. `repeatedBoundOperations`
counts every selection of an already selected operation ID in a
schema-valid, complete binding response within the trial. A reselection
with different arguments can contribute. `equivalentReadCheckpoints`
counts accepted checkpoints containing only equivalent reads under the
new stricter comparison. The reference lacks that signal. A zero there
on the old build carries no evidence of absence. `linkedDrafts` counts
proposed binding objects before the compiler and final review.

## Technical validation

The Release solution build with warnings as errors produced zero
warnings and zero errors. These are final local results for `fca9973c`.

| Suite | Passed | Skipped |
| --- | ---: | ---: |
| Flow.Planning | 4,248 | 0 |
| Agent.Server | 3,111 | 2 |
| AI.Core | 425 | 0 |
| Flow | 1,586 | 0 |
| Flow.Integrations | 134 | 1 |
| Flow.Persistence | 44 | 0 |
| Flow.Copilot | 13 | 0 |

The skipped tests were the two live local Copilot SDK variants and the
headless DeckCraft end-to-end case. No external actions were enabled.
The 105 detailed projection, composition and trace tests and the scale
checks overlap with the planner suite. A local `osx-arm64` Native AOT
publish and run of `GnOuGo.Flow.Planning.Smoke` passed, including receipt
recovery. Release packages built for Flow.Core, Planning, Integrations,
Copilot and Persistence. The Python checks passed for qualification (18),
local controls and reporting (23), and Server partitioning (5). A source
diff scan found no identifiers from these models, businesses or named
fixtures in the added production code.

## Secondary observer interruption

One additional [cold start](mac-obligations-interrupted.json) on
`48b911bb` must be included when counting failures. On the first attempt
at Qwen 4 amber, the host journal recorded nine completed calls and a
tenth reservation. The relay had forwarded nine calls. HTTP 200 was
observed for call nine. The separate Python schema check was still busy
after the server unloaded the model. The isolated trial was stopped.
Eight fully written observer rows contain 10,142 native input tokens
and 691 output tokens. Call nine lacks a complete observer measurement.
No tenth dispatch was made. No request was resumed or replayed.

Commit `cd2c5a25` writes the native completion to disk before running
that check and bounds recursive reference and alternative visits. An
exhausted observer reports unknown. The application still performs
strict validation on every response. Rechecking 859 earlier completed
observations offline yielded identical classifications, including one
unknown. The observer update applies from the candidate ordinary batch
onward and to subsequent reasoning and transfer trials. It leaves the
request bytes and production executable unchanged. The trial CSV SHA
identifies the executable. `581a7296` adds optional offline selection and
whitespace counts.

The paired intermediate ledger uses the eight completed cedar and slate
rows, the two separate Qwen 3.6 amber rows and a fresh Qwen 4 amber
cold/warm pair after the observer change. Both additional starts failed.
Including the interrupted cold start gives 5/41 independent two-read
passes on the intermediate build versus 5/40 in its complete pairs.
No outcome was inferred from the missing response body.

## Why the last revision changed

On `48b911bb`, the 40 two-read trials dropped from 391 calls to 270.
Repeated bound operation IDs fell from 21 to zero. Four of the nine
plans reaching final review failed the independent check. One reversed
the order of two operands despite using the requested literal. Two
used the wrong first input. In one of those, the supplied text was
absent from the entire original. Type checking had allowed it.
The new negative tests on four transformed inputs all reproduced this
gap. The final linked offer binds the first text argument to the exact
original and directs computed keys to ordinary drafting. Review asks
for the requested arguments and order before comparing the actual
ones. A different literal that also occurs in the request can still
be wrong.

The first capacity trials also showed a regression. The reference
completed both 500-task controls. On `48b911bb`, Qwen 4 stopped in
global review after 75 calls with 496 tasks, 1,536 generated tokens
and only 475 visible characters in the last response. Qwen 3.6 selected
more detailed indexing at intent and stopped during a general draft
after five calls. The final response had 200,422 characters including
189,301 whitespace characters. The latter used the full 8,192 allowance.
At 250 tasks, Qwen 3.6 stopped for length with 1,280 output tokens,
252 visible characters, no whitespace and an unclosed object. The first
ten drafts there used only 84 to 207 tokens each.

This is evidence of several failure modes. Some counts are dominated
by formatting or repeated structures. Others reach the native cap with
little visible text and no reported thinking. The counters alone cannot
establish an internal decoding cause. A compact response can still have
a costly review explanation. The final revision removed the experimental
1,536 decision cap on new reviews and kept their configured reservation.
An old issued review replays its own limit. The earlier capture test
reproduced the lower reservation. The normal admission ceiling and all
input limits stayed unchanged. Additional cold and warm replications
test variability separately from the original controls.

## Replication and missing usage

The extra capacity comparison has three matching starts per build.
Qwen 4 ran cold and warm. Qwen 3.6 ran cold only. In the additional
Qwen 3.6 reference start the relay lost its client during the eighth
response. It blocked the next incoming request without forwarding it.
The host returned a failed result. That row has eight physical attempts
and seven reported usage records. The eighth is `no_retained_completion`
with unknown native counts. The observer's one blocked forwarding
attempt is separate from application admission refusals. The batch
stopped without a warm start. The corresponding runs on the other
builds used the same three conditions in new sessions. No attempt was
reissued from the interrupted session. Replication totals of native
usage for the reference are lower bounds.

## Business cases

Every business condition stayed in ordinary planning, with no business
execution or provider fallback. None of the three versions reached
final compilation in the six attempts. A clarification leaves the
request unfinished. The table shows the last observed cause for each
condition on the reference and final build.

| Case | Model | Reference | Final |
| --- | --- | --- | --- |
| Amazon | 4 | Capability gap | Clarification requested |
| Amazon | 3.6 | Correction allowance exhausted | Invalid step input and ineffective repair |
| DeckCraft | 4 | Draft evidence at 8,273 | Clarification with invalid response |
| DeckCraft | 3.6 | Truncated draft | Unsafe automatic guard correction refused |
| SlimFaas / code-local | 4 | Draft evidence at 8,337 | Implementation at 6,172 |
| SlimFaas / code-local | 3.6 | Draft contract at 10,829 | Implementation at 6,646 |

The numbers in this table are **rejected** estimates. Implementation
navigation has a 6,000-token input ceiling in these trials. Those requests
never reached inference. Only the arithmetic controls have an approved
execution path. No assumption of business success follows from a
reduction in calls or from a terminal diagnosis.

## Ordinary arithmetic

The independent successes in increasing order of length were as follows.

| Build | Qwen 4 | Qwen 3.6 |
| --- | --- | --- |
| Reference | 5, 10, 50 | 5, 10 |
| Intermediate | 5, 10, 20, 50 | 1, 5, 10, 20 |
| Final | 1, 5, 10, 20, 50 | 1, 5, 10, 50 |

The final 20-operation Qwen 3.6 trial encountered a count mismatch and
an 8,962-token repair refusal. Across these ten cold controls the final
9/10 is below the 95% target. The text and single-read group also
remains below target. Its 4/8 reference passes became 3/8 on each
subsequent build. Qwen 4 passed only text-copper on the final build.
Qwen 3.6 passed text-copper and source-ochre. The Qwen 4 source-mica
plan reached final review but failed independent verification.

## Main comparison

These totals use only the 70 starts per build in the six main batches.
They exclude the interrupted starts, separate replications, reasoning
experiments and blind cases. The reference executables have identical
production trees. The disaggregated CSVs and JSON retain their exact
launch commits.

* Final independent passes rose from 15 to 20 in 64 checkable trials.
  Nine pairs gained a pass and four lost one. Qwen 4 fell from 9/32
  to 8/32. Qwen 3.6 rose from 6/32 to 12/32. The 11 pairs verified on
  both builds used the **same total call count** and 652 fewer native
  input and 655 fewer output tokens. An early failure can also shorten
  a run. Total calls falling from 782 to 662 does not establish a
  reduction for equivalent successful work.
* Qwen 4 lost the one reference two-read success. Qwen 3.6 gained three.
  The combined 3/40 is far below 90%. The second build had more two-read
  passes (5/40), but also four false accepts in this group versus two on
  the final build. In the 40 paired two-read trials, calls fell from 391
  to 274 and repeated operation selections fell from 21 to zero. Total
  output increased from 99,788 to 108,160. One accepted checkpoint
  across the full final matrix carried the equivalent-read signal.
  No repeated wire bodies were observed in the main batches.
* The final checker rejected three of 23 compiled artifacts. They were
  Qwen 3.6 slate and flint and Qwen 4 mica. The slate judge accepted the
  right first value and the wrong ordering of the second argument.
  None of these artifacts received permission to execute. The original
  checker is deliberately strict about task count and structure. Its
  result cannot establish equivalence for arbitrary alternative plans.
* Review responses on the reference, intermediate and final builds
  respectively contained 59, 47 and 60 `ok` decisions, 3, 11 and 3
  `needs_change` decisions, and zero explicit `needs_context` decisions.
  An `ok` on a span only covers that span. Each build ended four times
  in clarification. Failed construction, refused inputs and incomplete
  reviews cannot establish a semantic false negative. There is no
  independent verdict on rejected intermediate artifacts. That rate
  remains unmeasured.
* The three effective changes on each of the reference and intermediate
  builds comprised two accepted intent changes and one patch. The two
  final changes were both intent changes, in violet and Amazon. No
  verified scenario followed an effective change. The counters for
  attempts and accepted intent changes come from different stages.
  Treating every recorded attempt as an editable compiler defect would
  exaggerate the patch opportunity.
* Truncations rose from 15 to 16. Their output share fell from 58.9%
  to 51.0%. The final responses stopped for length contained 659,074
  whitespace characters out of 682,343 visible characters. This is a
  character ratio. One native token can represent several characters.
  No truncated response was used as success evidence.
* The number of input refusals fell from 25 to 20. The schema share
  fell from 35.1% to 34.3%. Total schema bytes fell 29.9% but their p95
  increased. The general expression and correction grammars remain
  expensive. The estimated p95 stayed above 5,000 on both models.

| Per dispatched request | Build | Median | P95 | P99 | Max |
| --- | --- | ---: | ---: | ---: | ---: |
| Estimated input | Reference | 3,567 | 7,387 | 7,971 | 7,999 |
| Estimated input | Final | 2,574 | 7,347 | 7,859 | 7,980 |
| Native input | Reference | 1,198 | 2,903 | 3,121 | 3,412 |
| Native input | Final | 847 | 2,912 | 3,168 | 3,801 |
| Schema bytes | Reference | 1,910 | 12,131 | 15,092 | 16,793 |
| Schema bytes | Final | 1,686 | 13,019 | 14,703 | 16,997 |
| Time to first token, ms | Reference | 549.5 | 3,244 | 4,831 | 9,447 |
| Time to first token, ms | Final | 463.5 | 3,222 | 4,020 | 7,650 |

Maximum global review input was 4,353 on the reference and 4,355 on
the final build. Admitted repairs peaked at 7,854 and 7,824 respectively.
Host CPU summed to 579.5 and 473.1 seconds. Recorded execution time
summed to 4,036 and 4,751 ms across different successful traces. Total
planning time fell from 2,948 to 2,422 seconds. Managed allocations
on the final build were 78.32 GB. The original executable omitted that
counter, so there is no matched total. The host peak counter returned
zero on this platform and is unavailable. Peak model memory samples
were 26.27 and 29.21 GB. Machine-wide swap peaks were 6.26 and 5.11 GB
and include other applications.

## Reasoning

The ordinary sum-5 control supplies the off condition. The other
profiles each use a separate cold trial on the same input. Phased
reasoning on Qwen 4 used off for navigation, low for drafts and high
for global review. No Qwen 4 replan occurred, so the repair
setting was not exercised. Qwen 3.6 received only Boolean values. Always-on here means
low throughout on Qwen 4 and true throughout on Qwen 3.6.

| Final build | Profile | Trace | Calls | Native input | Output | Planning s | Length stops |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| 4 | Off | Pass | 3 | 1,952 | 132 | 7.0 | 0 |
| 4 | Phased | Fail | 3 | 1,950 | 2,232 | 32.7 | 1 |
| 4 | On | Pass | 3 | 1,949 | 567 | 12.7 | 0 |
| 3.6 | Off | Pass | 3 | 1,919 | 300 | 7.4 | 0 |
| 3.6 | Phased | Fail | 7 | 7,501 | 18,063 | 159.3 | 1 |
| 3.6 | On | Fail | 3 | 1,934 | 10,684 | 98.0 | 1 |

The reference passed the same off controls. Qwen 4 passed its
reference phased and on trials with 1,904 and 602 output tokens.
Qwen 3.6 failed with 8,253 and 14,632 respectively. These small
controls provide no basis to change the default. The native output
count includes reasoning. The public ledgers contain character counts
only for the reasoning stream.

## Expanded arithmetic

The primary 100, 250 and 500 controls delivered 5/6 verified traces
both before and after the change. The 100 controls passed on all
builds. At 250 the reference lost Qwen 4, the intermediate build lost
Qwen 3.6 and the final one passed both. Capacity remained confined to
the isolated arithmetic harness.

| 500 operations | Qwen | Start | Reference outcome | Final outcome | Calls R → F | Max input R → F |
| --- | --- | --- | --- | --- | ---: | ---: |
| Main | 4 | Cold | Verified | Draft length limit at 488 tasks | 80 → 63 | 4,319 → 1,647 |
| Main | 3.6 | Cold | Verified | Verified | 80 → 80 | 4,316 → 4,316 |
| Additional | 4 | Cold | Verified | Verified | 80 → 80 | 4,319 → 4,319 |
| Additional | 4 | Warm | Refused input | Verified | 7 → 80 | 7,974 → 4,319 |
| Additional | 3.6 | Cold | Incomplete stream | Clarification | 8 → 3 | 7,736 → 3,408 |

Counting every start gives 3/5 on the reference and 3/5 on the final
build, with one gain and one loss. The descriptive Wilson interval
for each is 23.1–88.2%. Each model kept its original count of passes
(2/3 and 1/2). Repeated starts test stability on the same arithmetic
request. There is no evidence of 90% reliability. The intermediate build had 2/5 verified starts, both on Qwen 4.
The two additional final
Qwen 4 passes used 9,575 and 9,710 output tokens. Qwen 3.6 used 9,962
on its main pass. Execution of those three traces took 840, 770 and
913 ms respectively. The 488-task stop came before full review, so
the smaller maximum there says nothing about final review size.

## First-use set C

The production and test trees were checked against the frozen commits
before the first trial. No code change followed the blind runs.
Catalog size counts advertised operations, whereas chain length counts
the required dependent reads.

| Case | Catalog | Chain | Qwen 4 outcome (calls) | Qwen 3.6 outcome (calls) |
| --- | ---: | ---: | --- | --- |
| poppy | 2 | 2 | Contract limit (13) | Repair without progress (11) |
| elm | 5 | 2 | Truncated (4) | Verified plan (9) |
| orbit | 20 | 3 | Repair without progress (14) | Input limit (7) |
| teal | 100 | 4 | Truncated (2) | False acceptance with only one task (7) |
| moss | 500 | 5 | Input limit (11) | Input limit (5) |

Only 1/10 passed the independent plan check, with a descriptive Wilson
interval of 1.8–40.4%. Two plans compiled. Neither was executed. There
was only one linked draft proposal, on the unsuccessful five-read case.
The successful two-read case used individual decisions. The sample
does not establish generalization to large mixed catalogs.

These 83 requests had 130,184 native input tokens and 26,614 output
tokens. The input estimate peaked at 7,987 and p95 was 7,676. The
measured schema share was 38.8%. On this independent sample the
unchanged estimate had median ratio 2.982 and p95 4.447. The offline
shadow estimate yielded 1.812 and 2.578. The maximum absolute error
fell from 6,320 to 2,372 tokens. Neither estimate undercounted any of
these dispatched calls. Four refused requests lack native usage.
This test cannot validate an admission change outside the observed
range or on other providers.

## Accounting and remaining work

The four trial ledgers cover 241 terminal records and 2,623 admitted
requests across all profiles and revisions. The call ledgers also
retain prepared and refused proposals. All 2,623 respected both the
captured phase maximum and the strict ceiling. One call has missing
native usage. The interrupted trial and pilot are itemized separately
and excluded from those totals. Complete input measurements for their
unfinished sessions are unavailable. The 87 final-build trials alone
account for 924 admitted requests. Their combined p95 and maximum were
7,304 and 7,987. The corresponding peak native input was 3,801.
The highest deterministic measurement was 7,997. These different
populations must remain separate.

Every inference batch used a pinned local model and the isolated
loopback relay. Cloud service was disabled, no fallback was configured
and there were no execution-time inference calls. The measured external
LLM provider fee was **€0**. This excludes hardware, electricity and CI.

The strongest next steps are the following, in priority order.

1. Check expected argument roles, read multiplicity and final provenance
   independently of the generated binding. Retain a reviewable snapshot
   of rejected candidates for offline false-negative measurement. The
   first-use false acceptance makes this a higher priority than latency.
2. Narrow general repair and discovery projections further. Keep a single
   editable grant and page the dependent evidence needed to validate it.
   A compact edit has little value if the repair cannot be admitted.
3. Isolate length stops with small native grammar probes and compare
   complete usage receipts with visible characters. Preserve the refusal
   of partial output and the prohibition on uncertain replay.
4. Repeat on new held-out contracts and independent model samples.
   Promote no estimator or reasoning default on the strength of the
   current small, admission-conditioned sample.

## Outcome tables

R denotes the reference, I the intermediate build and F the final build. Each row uses the same cases for all three builds. For each cell the numerator is the independent pass count. Business counts final compilation. Three cold starts per model cover capacity. Replication is reported separately.

| Condition | Qwen | R | I | F |
| --- | ---: | ---: | ---: | ---: |
| relay | 4 | 1/6 | 1/6 | 0/6 |
| relay | 3.6 | 0/6 | 0/6 | 1/6 |
| dev | 4 | 0/14 | 2/14 | 0/14 |
| dev | 3.6 | 0/14 | 2/14 | 2/14 |
| single | 4 | 3/4 | 3/4 | 1/4 |
| single | 3.6 | 1/4 | 0/4 | 2/4 |
| ordinary | 4 | 3/5 | 4/5 | 5/5 |
| ordinary | 3.6 | 2/5 | 4/5 | 4/5 |
| business | 4 | 0/3 | 0/3 | 0/3 |
| business | 3.6 | 0/3 | 0/3 | 0/3 |
| capacity | 4 | 2/3 | 2/3 | 2/3 |
| capacity | 3.6 | 3/3 | 1/3 | 3/3 |
| replication | 4 | 1/2 | 2/2 | 2/2 |
| replication | 3.6 | 0/1 | 0/1 | 0/1 |
| phased | 4 | 1/1 | 1/1 | 0/1 |
| phased | 3.6 | 0/1 | 0/1 | 0/1 |
| thinking | 4 | 1/1 | 1/1 | 1/1 |
| thinking | 3.6 | 0/1 | 0/1 | 0/1 |

## Matched two-read outcomes

Relay and development use 20 paired starts per model. The two sets remain separate above. The interval is a descriptive 95% Wilson interval. A binding repetition is measured within a trial. A linked proposal still needs delivery and review.

| Qwen | Build | Verified | 95% interval | Compiled | False accepts | Linked proposals | Repeated IDs | Calls | Native in | Native out | Planning s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 4 | R | 1/20 | 0.9%–23.6% | 1 | 0 | 0 | 1 | 183 | 278759 | 33463 | 664.7 |
| 4 | I | 3/20 | 5.2%–36.0% | 4 | 1 | 8 | 0 | 145 | 195784 | 34299 | 556.9 |
| 4 | F | 0/20 | 0.0%–16.1% | 0 | 0 | 4 | 0 | 167 | 254799 | 40977 | 699.6 |
| 3.6 | R | 0/20 | 0.0%–16.1% | 0 | 0 | 0 | 20 | 208 | 329906 | 66325 | 745.4 |
| 3.6 | I | 2/20 | 2.8%–30.1% | 5 | 3 | 7 | 0 | 125 | 162200 | 50167 | 551.9 |
| 3.6 | F | 3/20 | 5.2%–36.0% | 5 | 2 | 11 | 0 | 107 | 132722 | 67183 | 664.3 |

## Matched main batches

The six original off-profile batches contain 35 trials per model per build, including the three planning-only business attempts. Independent success excludes business. A refusal has no native input count. Schema share is the fraction of total estimated input charged to the schema on observed requests. Planning time sums whole trials.

| Qwen | Build | Independent | Compiled | False accepts | Logical | HTTP | Est. in | Native in | Native out | Schema kB | Share % | P95 in | Max in | Refused | Length | Planning s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 4 | R | 9/32 | 9 | 0 | 373 | 373 | 1383363 | 468077 | 79628 | 1611.9 | 38.8 | 7519 | 7986 | 9 | 5 | 1503.5 |
| 4 | I | 12/32 | 13 | 1 | 348 | 348 | 1021154 | 374804 | 59416 | 1006.0 | 32.8 | 7268 | 7906 | 13 | 5 | 1097.3 |
| 4 | F | 8/32 | 9 | 1 | 351 | 351 | 1127563 | 388048 | 73231 | 1265.4 | 37.4 | 7623 | 7980 | 12 | 6 | 1240.8 |
| 3.6 | R | 6/32 | 6 | 0 | 409 | 409 | 1374525 | 519069 | 128848 | 1288.2 | 31.2 | 7263 | 7999 | 16 | 10 | 1444.7 |
| 3.6 | I | 7/32 | 10 | 3 | 221 | 221 | 745247 | 251779 | 104818 | 768.9 | 34.4 | 6738 | 7993 | 12 | 11 | 1091.7 |
| 3.6 | F | 12/32 | 14 | 2 | 311 | 311 | 848227 | 319173 | 108060 | 768.5 | 30.2 | 5966 | 7840 | 8 | 10 | 1181.5 |
| Both | R | 15/64 | 15 | 0 | 782 | 782 | 2757888 | 987146 | 208476 | 2900.1 | 35.1 | 7387 | 7999 | 25 | 15 | 2948.2 |
| Both | I | 19/64 | 23 | 4 | 569 | 569 | 1766401 | 626583 | 164234 | 1774.9 | 33.5 | 7156 | 7993 | 25 | 16 | 2189.1 |
| Both | F | 20/64 | 23 | 3 | 662 | 662 | 1975790 | 707221 | 181291 | 2033.8 | 34.3 | 7347 | 7980 | 20 | 16 | 2422.4 |

## Paired changes relative to R

Changes use successes gained and lost on the same case, model, digest, start, reasoning and capacity. The last three columns only compare trials verified on both builds. A dash means no common pass.

| Qwen | Build | Pairs | Gain | Loss | Both pass | Call change | Native in change | Native out change |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 4 | I | 32 | 6 | 3 | 6 | 1 | 1426 | -9 |
| 4 | F | 32 | 3 | 4 | 5 | 0 | -832 | -410 |
| 3.6 | I | 32 | 4 | 3 | 3 | 0 | -319 | -243 |
| 3.6 | F | 32 | 6 | 0 | 6 | 0 | 180 | -245 |

## Diagnostic counts

| Build | Corrections | Effective | Verified after change | Input refusals | Schema refusals | Other refusals | Length stops | Output at length | All output | Visible chars at length | Whitespace |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| R | 42 | 3 | 0 | 25 | 0 | 0 | 15 | 122880 | 208476 | 667866 | 587570 |
| I | 28 | 3 | 0 | 25 | 0 | 0 | 16 | 98048 | 164234 | 428768 | 367964 |
| F | 44 | 2 | 0 | 20 | 0 | 0 | 16 | 92416 | 181291 | 682343 | 659074 |
