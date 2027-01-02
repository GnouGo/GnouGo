# Frozen workflow qualification on Apple Silicon

**Neither deployment meets the qualification criteria.** The candidate
`a3fbfc41` produced 31 independently correct plans in 130 realizable
blind trials (23.8%). The preserved reference produced none. The target
was at least 104/130 and zero incorrect acceptances. Eighteen incorrect
candidate plans survived global review and compilation. Neither version
produced a qualifying clarification in 20 separate negative trials.
No external action was approved or executed.

The improvement on historical two-read plans and the reduction in the
cost of verified arithmetic did not transfer to longer or structured
workflows. Keep the existing approval boundary. An internal positive
verdict does not establish that the user's request has been met.

## Blind results

The freeze used one machine on 31 December 2026 and 1 January 2027
(Paris time). All development decisions preceded the first blind
inference. Production sources stayed fixed after unblinding. Each
binary saw 13 distinct prompts in 15 conditions. There were eleven
distinct realizable requests and two requests for clarification.
One realizable request was repeated under three catalog conditions.
The 130 realizable observations include all three conditions. They
are not 130 independent tasks. This is a fixed fixture study with
repeated local inference.

| Measure | Qwen 4 reference → candidate | Qwen 3.6 reference → candidate |
| --- | ---: | ---: |
| Realizable trials | 65 → 65 | 65 → 65 |
| Compiled | 16 → 24 | 0 → 25 |
| Independent passes | 0 → 9 | 0 → 22 |
| Incorrect compilations | 16 → 15 | 0 → 3 |
| Distinct prompts with a pass / 11 | 0 → 2 | 0 → 3 |
| Approved or executed | 0 → 0 | 0 → 0 |
| Asked a question on negative controls / 10 | 10 → 10 | 6 → 1 |
| Required clarification matched / 10 | 0 → 0 | 0 → 0 |

Four distinct realizable requests passed at least once on either
deployment. Native cost per candidate pass was 83,799 tokens on
Qwen 4 and 24,234 on Qwen 3.6. Across both, it was 41,527 tokens
and 74.7 planning seconds. Reference cost per success is undefined.
There is no measured blind saving per pass.

All reference pass counts were zero. Entries below are **candidate
passes / compiled** out of five sessions per deployment. Tool counts
include decoys and unused catalog entries.

| Condition | Tools | Test | Qwen 4 | Qwen 3.6 |
| --- | ---: | --- | ---: | ---: |
| pick-snow | 3 | Current versus historical reading | 5 / 5 | 2 / 5 |
| pick-river | 3 | Competing same-type observations | 4 / 4 | 0 / 0 |
| field-birch | 2 | Ordered pair | 0 / 5 | 5 / 5 |
| field-pine | 2 | Reverse only the catalog order | 0 / 5 | 5 / 5 |
| field-oak | 3 | Add only an unused two-argument producer | 0 / 5 | 5 / 5 |
| field-quartz | 5 | Three linked reads | 0 / 0 | 0 / 0 |
| field-jade | 20 | Four linked reads | 0 / 0 | 0 / 0 |
| field-coral | 100 | Five linked reads | 0 / 0 | 0 / 0 |
| field-cove | 500 | Two reads with a literal transformation | 0 / 0 | 5 / 5 |
| field-topaz | 2 | Multiple arguments, object and public results | 0 / 0 | 0 / 0 |
| field-plum | 2 | Guarded observation | 0 / 0 | 0 / 0 |
| field-elm | 2 | Iteration and aggregation | 0 / 0 | 0 / 0 |
| field-indigo | 2 | Fresh repeated read | 0 / 0 | 0 / 0 |

Qwen 3.6 retained all fifteen correct plans in the three one-change
conditions. Qwen 4 consistently selected the two intended services
but included the entity label in the key on all fifteen trials. Its
failures were stable under both changes. The other three erroneous
plans used the current observation in place of the requested historical
one. All eighteen used a general block without an explicit chain
expectation. A source substring alone cannot establish the boundary
of a key or the meaning of its producer. No three- to five-service or
structured trial reached compilation. No candidate satisfied the
predeclared question check on `field-lilac` or `field-umber`.
The check requires a suspended session and the specified missing
distinction. A generic question can fail it.

## Protocol and populations

This comparison uses the incremental coordinator on one Mac. Each session
starts cold, with seed 42, temperature zero, reasoning off and no reuse
of a prior request or accepted plan. The native runner uses Ollama 0.40.26
on loopback with cloud access disabled, one resident model and a verified
32,768-token context. Digests are recorded in the trial tables. Five
sessions per case per model measure repeatability. They are correlated
observations of the same request, not five new workflows.

The reference is the preserved Release build at `3a7273c3`. Its production
tree and that of the previously measured `2a3baac7` both resolve to
`da8f63fe89f9cdd21575e6df99b77c2d8d49f267`. The same benchmark assembly
from `2f3fbb76` runs on both sets of production libraries. The rest of
the frozen reference assemblies were compared byte for byte. Local
working files, journals and binaries stay outside the published evidence.

* Development includes the six historical chains, the business requests,
  arithmetic fixtures, prior transfer cases and all four controlled
  review sets. The [intermediate study](mac-read-keys.md) lists the earlier
  attempts separately.
* `13383bce` reserved two cases in `LocalReadAlternatives.json` with
  SHA-256 `c46c365f8ac10e292fe1686d31a72feb42dfe37fef402259dc1b02ca14e4f9c6`.
  `2f3fbb76` fixed a further thirteen cases in `LocalWorkflowTrials.json`
  with SHA-256 `fe119f66dc06983b4e16d1cd3e7f274aa21e30d586ae8a889658afda5477c5e1`.
  Three use one identical request. One reverses just the directory and
  one adds just an unrelated two-input read. Two other cases require a
  specific clarification. A stop or generic question earns no credit.
* The four structured checks compare canonical typed plans after
  normalizing task IDs and descriptive objectives. They validate multiple
  inputs and outputs, object data, conditional execution, bounded
  iteration, aggregation and repeated fresh observations. A different
  equivalent expression can fail this conservative structural comparison.
  Each expected plan was compiled in isolation. No business tool ran.
* The review experiment scripts five decisions and counts only native
  review and follow-up calls. Each positive control starts correct.
  A recovered negative requires an effective correction, another global
  review and an independent match. A raw positive verdict alone never
  earns credit. These controls don't measure intent extraction.
* Ordinary trials retain 64 calls and 300 nodes. Only isolated sums of
  100, 250 and 500 use the expanded 512-call, 5,000-node envelope. Only
  the reviewed arithmetic fixtures can reach test approval and execution.
  Intermediate step results, links, cardinality and the final total are
  checked independently.

### Accounting

The complete estimated input includes strict response schema, instructions,
context and envelope. Serialized request and schema sizes are in bytes.
An admitted call has a separate issued output allowance and native terminal
input and output counts. Refusals contribute no fabricated usage. The
limits remain 7,999 estimated tokens or the lower phase limit, including
6,000 for implementation. A length stop with a receipt contributes usage
and never supplies an accepted answer. Unknown delivery cannot be retried.

No exact local tokenizer was verified against both deployed chat formats.
The offline projection subtracts the estimated schema component and uses
the highest historical native-to-remaining ratio per model, digest and
effective context, rounded upward to the next whole percent. Outside the
historical range or without sufficient samples it uses the full estimate.
The fit uses only earlier campaigns in `analyze-local-ollama.py`. Neither
the projection nor post-dispatch usage changes admission.

Cost per success divides the cost of **all** attempts in a population by
the number independently correct. It is undefined when none succeed.
Planning time includes local model loading in these cold sessions.
Medians and nearest-rank P95 and maxima use admitted calls unless a row
refers to sessions. Use the [qualification procedure](../../local-ollama-qualification.md)
and the sibling trial and call ledgers to recompute each distribution.

## Matched regressions

Each cell gives a numerator for the same five cold starts per case
and deployment. A pass means an independent plan match for a chain,
an executed and checked result for a sum, or a compiled plan for a
business request. The business set has no independent success oracle.
The review controls measure retention and recovery separately.

| Population | Qwen 4 reference → candidate | Qwen 3.6 reference → candidate | Both |
| --- | ---: | ---: | ---: |
| Historical read chains | 19 → 27 / 30 | 16 → 22 / 30 | 35 → 49 / 60 |
| Business compilation | 0 → 0 / 15 | 0 → 0 / 15 | 0 → 0 / 30 |
| Ordinary arithmetic | 25 → 25 / 25 | 24 → 25 / 25 | 49 → 50 / 50 |
| Expanded arithmetic | 15 → 15 / 15 | 15 → 15 / 15 | 30 → 30 / 30 |
| Correct control retained | 23 → 21 / 25 | 22 → 23 / 25 | 45 → 44 / 50 |
| Wrong control recovered | 20 → 26 / 40 | 10 → 21 / 40 | 30 → 47 / 80 |
| Wrong control compiled | 0 → 2 / 40 | 6 → 2 / 40 | 6 → 4 / 80 |

### Read chains

The historical [read study](mac-read-chains.md) reported 30/60, including
10/10 on `chain-opal` and 0/10 on `chain-dune`. A fresh baseline
reproduced the second failure but reached 35/60 and 9/10 respectively.
The matched run gained 19 trials and lost five. Thirty passed both
versions. No compiled chain failed the oracle. Four candidate passes
followed an effective correction, up from one. None were approved or run.

| Case | Qwen 4 / 5 | Qwen 3.6 / 5 |
| --- | ---: | ---: |
| relay-amber | 5 → 5 | 0 → 3 |
| relay-cedar | 5 → 4 | 5 → 5 |
| relay-slate | 3 → 5 | 2 → 1 |
| chain-maple | 2 → 4 | 4 → 3 |
| chain-opal | 4 → 4 | 5 → 5 |
| chain-dune | 0 → 5 | 0 → 5 |

`chain-dune` exposed both an invented initial key and an omitted
observation. A supplied literal can now become an exact input choice.
Unconditional reads can carry proposed data roles and links from intent
before discovery. Candidate facts and source evidence are compared at
global review. Partial labels convey less information than exact quotes.
Some successful trials used ordinary single-block intent. The results
measure the combined changes and cannot isolate a single causal feature.

The backward search considers missing returns, declared commitments,
required producer ports, visible parameters and accepted observations.
It keeps competing services and navigation available. The implementation
is strongest for pure read dependencies. The general planner still has
to interpret mixed effects and control flow. Equal field types cannot
establish business equivalence. The tests cover cycles, irrelevant
multi-input services, ordering, historical versus current data, missing
observations, guards, incorrect keys and intermediate returns.

### Business refusals

The [historical call ledger](mac-read-controls-calls.csv) contains
12 business refusals, nine at implementation. Offline replay of each
serialized size using the original complete estimate
`ceil(bytes / 3) + 256` reproduced the refusals and empty native counts.
The fresh reference had seven refusals, six at implementation. These
are different samples.

| Phase | Historical | Fresh reference | Candidate |
| --- | ---: | ---: | ---: |
| Implementation | 9 | 6 | 0 |
| Draft and correction combined | 3 | 1 | 18 |
| All | 12 | 7 | 18 |

The candidate removes duplicated defaults and shares identical contract
evidence when an implementation menu overflows. It remeasures the
issued schema and context after paging. Later refusals rose to twelve
drafts (three each on `amazon` and `deckcraft`, six on `code-local`)
and six repairs on `deckcraft`. A required contract can still exceed
the budget even without optional evidence. Unsupported projections
from a producer and repeated selections also stopped progress. Some
sessions asked questions. No question is counted as a finished business
workflow. No plan reached compilation, approval or execution. There is
no finite cost per successful business workflow.

### Independent repair controls

The [earlier review experiment](mac-read-chains.md) reported 30/30
retained and 15/40 rescued with one error on A and B. The fresh A and B
reference retained 29/30, rescued 21/40 and incorrectly compiled two.
The candidate retained 30/30, rescued 31/40 and incorrectly compiled one.
On C and D, retention fell from 16 to 14 out of 20, recovery rose from
9 to 16 out of 40 and incorrect compilations fell from four to three.

Across A through D, raw first-round false agreements fell from 22/80
to 1/80. The candidate still compiled four incorrect results. One
reversed link survived the first verdict. Three incorrect repairs
(two omissions and one reversal as starting defects) survived a later
review. Six correct controls were blocked, up from five. None of these
controls received execution approval. The retained historical decisions
exercise the review and repair paths without the new intent evidence.
A successful compilation alone remains unsafe as a correctness metric.

### Isolated sums

All 50 ordinary plans compiled on both versions. One baseline Qwen 3.6
`sum-5` approval returned HTTP 409. It has no execution or independent
verification. All 50 candidate approvals led to checked executions.
All 30 expanded sessions on each version compiled, were approved,
executed and passed. Every eligible candidate sum used the rule. The
one- and five-step cases used ordinary contributions.

On `sum-500` the ten sessions on each side produced 5,000 checked
additions. Each candidate used one intent, one draft and eight linked
reviews, down from one, 63 and 16. The table totals all ten sessions.

| Phase | Calls | Complete estimated input | Native input | Native output |
| --- | ---: | ---: | ---: | ---: |
| Intent | 10 → 10 | 16,455 → 16,455 | 4,345 → 4,345 | 445 → 445 |
| Draft | 630 → 10 | 717,475 → 15,395 | 205,175 → 3,765 | 74,270 → 576 |
| Review | 160 → 80 | 686,080 → 397,273 | 463,556 → 295,687 | 19,368 → 13,034 |

Native draft usage fell 98.4% and review usage fell 36.1%.
Qwen 4 averaged 77,423 → 31,894 native tokens and 159.6 → 45.0
planning seconds per verified 500-step run. Qwen 3.6 averaged
76,009 → 31,677 tokens and 122.3 → 37.2 seconds. These results use
the expanded profile. Reaching ten calls does not make 500 nodes fit
the ordinary limit of 300.

## Demand and expenditure

Calls below are physical model requests with terminal usage. The
review populations exclude their five scripted setup decisions.
Refusals are counted at pre-dispatch admission. Prepared requests
have no native usage. Each pair reads reference → candidate.

| Population | Calls | Refusals | Truncated | Estimated input P95 | Native tokens per pass | Planning seconds per pass |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Blind plans | 916 → 876 | 97 → 54 | 3 → 3 | 7,645 → 7,478 | — → 41,527 | — → 74.7 |
| Blind questions | 129 → 104 | 1 → 9 | 0 → 0 | 6,931 → 5,957 | — | — |
| Historical read chains | 380 → 381 | 18 → 2 | 0 → 0 | 7,166 → 4,460 | 14,086 → 9,844 | 24.1 → 17.4 |
| Business | 181 → 215 | 7 → 18 | 8 → 0 | 7,285 → 7,536 | — | — |
| Ordinary arithmetic | 250 → 150 | 0 → 0 | 0 → 0 | 3,970 → 4,204 | 3,888 → 2,595 | 10.1 → 7.4 |
| Expanded arithmetic | 1,390 → 200 | 0 → 0 | 0 → 0 | 4,318 → 5,020 | 43,921 → 18,476 | 81.0 → 24.7 |
| Correct control | 50 → 50 | 0 → 0 | 0 → 2 | 4,229 → 4,361 | 2,279 → 2,499 | 8.0 → 9.0 |
| Wrong control | 185 → 295 | 14 → 3 | 2 → 5 | 7,853 → 7,576 | 15,695 → 17,019 | 31.8 → 26.9 |

The 5,000 P95 target is met on the combined historical chains,
ordinary arithmetic and correct controls. Qwen 4 alone still reaches
5,256 on historical chains. The wider review pages save total
tokens on expanded arithmetic but increase the upper tail. The
candidate spent more native tokens per salvaged control even as its
elapsed time per recovery improved.

### Business implementation calls

The following P95 values describe admitted requests only. The output
cap is a separate reservation. The strict input limit here was 6,000.

| Model | Calls | Complete estimate | Serialized bytes | Schema bytes | Native input | Output allowance |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 | 33 → 41 | 5,829 → 5,965 | 16,718 → 17,127 | 6,244 → 6,404 | 2,466 → 2,439 | 8,192 |
| Qwen 3.6 | 32 → 36 | 5,991 → 5,998 | 17,205 → 17,225 | 6,560 → 6,338 | 2,201 → 2,179 | 8,192 |

### Calibration and ceilings

The complete estimator never undercounted native input on the
3,481 reference or 2,271 candidate dispatches. The highest admitted
estimate was 7,999 on the reference and 7,994 on the candidate.
Each phase also respected its own lower ceiling.

The disjoint historical fit uses 3,104 observations at 88% of the
schema-excluded base for Qwen 4 (range 837–7,156) and 2,998 at
85% for Qwen 3.6 (834–6,127). It had zero underestimates on the
reference. On the candidate it had 41/1,190 and 46/1,081 respectively,
short by up to 319 and 434 tokens. All 87 came from global reviews
of expanded arithmetic. Thirteen other candidate calls fell back
to the complete estimate. A range check alone misses a change in
the density of packed evidence. Do not use this projection to
admit a request.

The native trials cost **zero external LLM fees**. The private
dispatch and completion audit matched 9,371 loopback requests to
9,371 terminal receipts across 1,520 distinct sessions in this study,
including development. They reported 12,476,430 input and 1,537,877
output tokens. The audit matched each session, local model digest,
effective context, generation controls, call and node budgets,
execution eligibility and observed usage. No external provider or
fallback was selected. This accounting excludes electricity, CI and
the separately published prior study.

## Development history

Development results never substitute for the matched candidate.
All completed batches are retained below. Stops between batches
cancelled only unstarted work on superseded versions. The temporary
scheduling wrappers were stopped after their active batch was complete
and its receipts had been checked. No in-flight inference was replayed.
A redundant earlier offline test invocation was interrupted to keep
measurement exclusive. The full final suite ran to completion.

| Production SHA | Batch stem | Result | Observation |
| --- | --- | --- | --- |
| `94d9b6e0` | releasechains | 17/60 | Rejecting paraphrased roles lost valid initial keys. |
| `770ab183` | recheckchains | 42/60 | Separate verified quotes from unknown roles. |
| `90098994` | checkedchains | 55/60 | Strong historical result with an overly broad read preference. |
| `90098994` | checkedbiz | 0/30 | The read alternative also attracted requests with effects. |
| `90098994` | checkednumbers | 24/50 | Qwen 3.6 lost all 25 ordinary arithmetic trials. |
| `cf2dba22` | guardednumbers | 50/50 | Require a permitted source. All eligible trials still selected lists. |
| `4e739592` | boundednumbers | 48/50 | A distinct first choice exposed the recurrence. Two reviews blocked completion. |
| `4e739592` | boundedexpanded | 30/30 | A 160-position page allowed 130 calls but raised estimated P95 to 7,654. |
| `b81b63e1` | compactnumbers | 49/50 | Remove inactive operand fields from review evidence. |
| `174f2edb` | spannedchains | 50/60 | Five Qwen 4 failures interpreted a lookup identifier as a count. |
| `174f2edb` | spannedbiz | 0/30 | One implementation refusal, fourteen draft refusals and three repair refusals. |
| `8721bd20` | nominalchains | 47/60 | Reordering instructions moved the numeric ambiguity to other requests. |
| `8721bd20` | nominalbiz | 0/30 | Seventeen refusals and three truncations. |

The retained candidate distinguishes the explicit numeric role choice
from the general read interpretation. No business branch selects a
model, fixture, service name or language. Static repetitions use an
explicit original passage and ordinary typed contributions. The
review still judges whether that passage actually entails the proposed
rule. A substring test alone cannot prove this.

## Offline controls and scale

The same scripted 500-step case started at three, added the next index
from one and checked every recorded output after isolated execution.
The same Release test assembly ran against the original production
libraries for the fixed-width list. All runs used the same budgets,
restored the state after the first accepted prefix and checked the
ordered producer links, caller return, preserved task IDs and checkpoint
membership. These are estimated inputs, excluding intent.

| Authoring | Draft calls | Draft input | Review calls | Review input | Checkpoints |
| --- | ---: | ---: | ---: | ---: | ---: |
| Fixed list, cap 8 | 63 | 67,451 | 16 | 62,031 | 63 |
| Adaptive list, cap 8 | 64 | 68,923 | 16 | 62,031 | 64 |
| Explicit rule, cap 8 | 1 | 1,472 | 8 | 36,354 | 63 |

The adaptive list starts with four, then six, then eight. It costs an
extra draft on this uniform case. Against the fixed list the rule cuts
estimated draft input by 97.8% and review input by 41.4%. A width-only
simulation at the experimental cap of 16 starts with eight, then twelve,
then sixteen. It takes 32 batches, the same count as the fixed cap of
16. No production cap changed.

The rule tests also exercised 35 steps from index seven and 17 text
concatenations. A changed occurrence breaks the comparison. A pending
dispatch, changed plan hash or reduced step allowance prevents automatic
continuation. Explicit alternating operations and a correction at
position 31 still use the ordinary list and scoped repair. The
implementation overflow test measured 3,392 estimated tokens before
and 3,126 after under an artificially lower ceiling of 3,342.

All 43 selected scale tests passed, including nine 500-task traces
with three replans. A 499-edge read chain required eight linked review
pages with one contract, or 46 with 500 contracts. Their respective
peaks were 7,717 and 7,720 and composition costs were 4,686 and 4,598.
A page with 20 contracts reached exactly 7,999. End-to-end scripted
traces used 72 calls for one repeated fresh read and 175 for 500
distinct readers. Neither fits the ordinary 64-call envelope. These
are offline capacity tests.

The full Release solution built with zero warnings and errors. Across
33 test assemblies, 11,433 passed and 15 were skipped. These include
4,293 planning, 3,115 server and 44 persistence passes. Skips comprised
seven Windows command cases, two local SDK cases, one DeckCraft CLI
case and five opt-in live tests. The two Python suites passed 33 and
23 tests. Packaging and the self-contained macOS arm64 Native AOT
smoke test passed without model inference.

The source measurement script counts 32,183 → 32,758 source lines,
1,410 → 1,430 methods and 16,338 → 16,656 counted syntax nodes for
planning. The compact subset grows from 11,596 to 12,036 lines, 495
to 511 methods and 5,570 to 5,825 nodes. The new implementation adds
three planning files. Review column restoration, optional extraction
and width selection increase the maintenance surface.

## Evidence and reproduction

The [aggregate CSV](mac-workflow-summary.csv) groups by production
SHA, batch, model, case and population. Use the rows for one level
at a time. `both` and `all` are totals. For controls with multiple
negative variants the unqualified total and each separate variant
are provided. Missing prices and missing oracle results are blank.
Each batch stem has a `mac-workflow-<stem>.csv` trial ledger and a
`mac-workflow-<stem>-calls.csv` request ledger. Join by batch, case,
model, repetition and, on review trials, split and variant. The
component map gives serialized bytes and estimated tokens for each
request part. It cannot attribute native usage to individual fields.

| Batch | Reference trials | Reference calls | Candidate trials | Candidate calls |
| --- | --- | --- | --- | --- |
| Blind | [Trials](mac-workflow-frozenblind.csv) | [Calls](mac-workflow-frozenblind-calls.csv) | [Trials](mac-workflow-matchedblind.csv) | [Calls](mac-workflow-matchedblind-calls.csv) |
| Chains | [Trials](mac-workflow-frozenchains.csv) | [Calls](mac-workflow-frozenchains-calls.csv) | [Trials](mac-workflow-matchedchains.csv) | [Calls](mac-workflow-matchedchains-calls.csv) |
| Business | [Trials](mac-workflow-frozenbiz.csv) | [Calls](mac-workflow-frozenbiz-calls.csv) | [Trials](mac-workflow-matchedbiz.csv) | [Calls](mac-workflow-matchedbiz-calls.csv) |
| Ordinary sums | [Trials](mac-workflow-frozennumbers.csv) | [Calls](mac-workflow-frozennumbers-calls.csv) | [Trials](mac-workflow-matchednumbers.csv) | [Calls](mac-workflow-matchednumbers-calls.csv) |
| Expanded sums | [Trials](mac-workflow-frozenexpanded.csv) | [Calls](mac-workflow-frozenexpanded-calls.csv) | [Trials](mac-workflow-matchedexpanded.csv) | [Calls](mac-workflow-matchedexpanded-calls.csv) |
| Controls | [Trials](mac-workflow-frozenreviews.csv) | [Calls](mac-workflow-frozenreviews-calls.csv) | [Trials](mac-workflow-matchedreviews.csv) | [Calls](mac-workflow-matchedreviews-calls.csv) |

Run the following from the repository root. This reads public
measurements only. It needs no provider or running server.

```sh
evidence=docs/evidence/planner-convergence
for group in blind chains biz numbers expanded reviews
do
  python3 scripts/analyze-local-ollama.py --matched \
    "$evidence/mac-workflow-frozen$group.csv" \
    "$evidence/mac-workflow-matched$group.csv"
done
```

The [local procedure](../../local-ollama-qualification.md) describes
the private runner, inspection exports and the separate follow-up
experiment. The [construction guide](../../incremental-taskplan-construction.md)
documents scope, checkpoint and review invariants.

## Next priorities

1. Preserve the exact entity identifier and the requested time or
   version of each observation through all intent forms. Challenge
   conflicting service semantics and verify them again after repair.
2. Decompose a missing structured result or effect into checked
   prerequisites. Page the required contract fields and tentative
   edits together. Measure end-to-end completion and downstream
   refusals, including on longer chains and runtime collections.
3. Require a specific, answerable question when evidence cannot
   choose a producer or supply an argument. Freeze fresh independent
   controls before evaluating any changes. These blind cases are
   now regression fixtures.
