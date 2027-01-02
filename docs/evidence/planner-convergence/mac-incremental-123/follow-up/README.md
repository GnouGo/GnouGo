# PR 123 · Second Mac qualification

**Qualification failed.** Both local deployments now pass every 500-step increasing sum with three physical calls. The planner still falls short on historical chains, explicit questions and complex workflows. Two sealed plans passed global review and compilation despite failing the independent oracle. Neither was approved or executed. Keep the PR in draft.

The main comparison is [before](before-summary.csv) against [delivery](delivery-summary.csv). Each file has 80 scenario/model rows with five trials each. The two superseded candidates [after](after-summary.csv) and [final](final-summary.csv) have their own complete ledgers. [Paired outcomes](paired.csv) cover the three comparisons with the same baseline. See the [method and exact revisions](method.md), [development controls and width simulations](development.md), [measured costs and calibration](costs.md) and [earlier campaign](../README.md).

## Qualification outcomes

| Endpoint | Trials per revision | Before | First candidate | Second candidate | Delivery | Gains / losses vs before |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 11 feasible field plans | 110 | 12 | 35 | 16 | **44** | 32 / 0 |
| Two field decisions | 20 | 16 | 11 | 11 | **10** | 4 / 10 |
| Historical plans | 90 | 61 | 56 | 22 | **45** | 14 / 30 |
| Business compilations | 30 | 0 | 0 | 0 | **0** | 0 / 0 |
| Five recorded sums | 10 | 10 | 10 | 10 | **10** | 0 / 0 |
| 500 recorded sums | 10 | 4 | 10 | 10 | **10** | 6 / 0 |
| Feasible vault plans | 30 | 0 | 0 | 0 | **0** | 0 / 0 |
| Vault decision | 10 | 3 | 5 | 9 | **4** | 4 / 3 |
| Three irregular lists | 30 | 0 | 20 | 24 | **25** | 25 / 0 |
| Feasible sealed plans | 40 | 0 | 0 | 0 | **0** | 0 / 0 |
| Sealed decisions | 20 | 18 | 9 | 14 | **11** | 2 / 9 |

The 270 feasible generic trials include field, historical, vault and sealed plans. Correct plans rose from 73 to 89 (27.0% to 33.0%). Excluding historical chains the result was 12/180 to 44/180. Field alone reached 40.0%, below the 80% target. The two types of failure must be tracked separately. Unnecessary questions on feasible generic trials fell from 52 to 35, but correct questions on the 50 decision controls fell from 37 to 25. One additional unnecessary question occurred on a baseline arithmetic trial. Business questions have no independent necessity oracle.

| Model | Generic plans / 135 | Correct questions / 25 | Verified arithmetic / 25 | Generic mismatches compiled | Matching generic structures blocked |
| --- | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 | 45 → 45 | 14 → 22 | 9 → 21 | 0 → 1 | 11 → 12 |
| Qwen 3.6 | 28 → 44 | 23 → 3 | 5 → 24 | 0 → 1 | 6 → 19 |

No business plan reached compilation and no business tool ran. Every approved arithmetic plan passed its independent execution check. Five baseline irregular arithmetic plans reached compilation with the wrong operation shape. All five were stopped before approval. Of 136 delivery compilations, 89 generic plans matched and 45 arithmetic plans were verified. The two remaining compilations are the sealed mismatches below.

## What changed

One coordinator still builds one TaskPlan. Typed contributions reuse the existing dependency search, suspension, checkpoint, validation, business review, compilation and execution paths. Short declarations preserve scalar arrays, distinguish identifiers from counts and route ambiguous names to detailed indexing. Multi-input reads can use required object fields and compatible earlier observations. A guarded or ordered per-item read can export results before a separate closure. A repeated observation needs a source quote and a dependency. These paths cover bounded fragments. They have not established general recursive decomposition of arbitrary structured workflows.

The independent reader sees the original and a bounded directory of permitted descriptions. It can ask for fresh port evidence before a question. Exact references, observation versions, provenance, ordered literal transformations and public returns are checked against the candidate. A reviewer can challenge a disputed interpretation once with an original quotation. Conflicts can still stop correct plans. The global review remains mandatory.

For exact recorded sequences the author selects the initial state and explicit mapping. The coordinator advances in validated chunks under the captured cap of eight tasks. Before compact review and again at approval it checks the source, complete ordered task sequence, contiguous checkpoint coverage, dependencies and final public binding. The presentation distinguishes full coverage from illustrations. A reviewer can inspect additional ranges. Edits outside a selected list require reselection. See the [planner contract](../../../../incremental-taskplan-construction.md).

## 500 distinct tasks

| Case and deployment | Passes | Calls before → delivery | Delivery calls by repetition | Calls per delivery success | Delivery planning / execution, seconds |
| --- | ---: | ---: | --- | ---: | ---: |
| Regular · Qwen 4 | 4 → 5 | 15 → 15 | 3, 3, 3, 3, 3 | 3 | 84.885 / 3.258 |
| Regular · Qwen 3.6 | 0 → 5 | 20 → 15 | 3, 3, 3, 3, 3 | 3 | 77.241 / 3.216 |
| Irregular · Qwen 4 | 0 → 5 | 34 → 15 | 3, 3, 3, 3, 3 | 3 | 103.951 / 3.218 |
| Irregular · Qwen 3.6 | 0 → 5 | 21 → 61 | 3, 18, 3, 3, 34 | 12.2 | 249.338 / 3.318 |

**Yes for each model on the regular sum.** Every delivery trial used one intent request, one rule selection and one global review. Each generated, compiled and executed 500 distinct tasks, verified every intermediate value and returned **125,250**. There were no execution model calls. The six baseline failures retained structurally matching sequences that did not pass review.

For the 500-item irregular list both models verified all 500 intermediates through **274**. Qwen 4 needed three calls in each trial. Qwen 3.6 needed 51 global reviews across five trials including additional pages, plus five intent and five construction calls. Overall calls for this size rose from 55 failed-baseline calls to 76 calls for ten successes. Baseline cost per success is undefined. Across all three list sizes, calls fell from 236 to 172. The 100-item case still failed four times on Qwen 4 and once on Qwen 3.6.

## Historical and generalization analysis

The field family had 32 new correct plans without a paired plan loss. The two readers still struggle with long chains and explicit parameters. On field-jade Qwen 3.6 retained five structurally correct plans and passed none. On field-coral a producer of an intermediate value could be mistaken for the final supplier. Neither model qualified the multi-input, branch, collection or repeated-observation field workflows.

Historical delivery reached 20/45 on Qwen 4 and 25/45 on Qwen 3.6. Targets were 39 and 38. The original published score was 77/90, the previous PR head scored 58/90 and its fresh production tree scored 61/90. Key-willow improved from 0/10 to 5/10 and key-flint from 1/10 to 4/10. Other losses outweighed these gains. The 30 paired losses first recorded 18 business-review diagnostics, four incorrect recorded counts, four invalid independent references, three inconclusive reviews and one non-progressing repair. For example, an independent reader selected an unchanged transfer where the author had included the required suffix. A subsequent repair could then damage a correct argument. On key-willow Qwen 3.6 retained five matching structures but passed none. This is a material regression.

The new sealed controls show **no demonstrated transfer to feasible workflows**. The four reference witnesses compile offline. Both campaigns scored 0/40. The two ambiguous cases fell from 18/20 to 11/20. The strict comparison counts both compiled mismatches as failures.

* On seal-pumice one Qwen 4 plan dropped required caller parameters and used the same incidental literal for distinct read inputs. Its serial return referenced the filter result. This is a substantive semantic failure.
* On seal-marble one Qwen 3.6 plan had the expected guard, concatenation, fallback and external result name. Its internal branch export and the consuming port used the service output name instead of the exact internal name required by the frozen oracle. The checker normalizes task identifiers and requires exact port names. The mismatch remains scored as a false acceptance. Semantic equivalence was not established by execution.

No implementation decision used these sealed results. They were opened only after the last series ended.

## Business cases

[First observable blockers](business-blockers.csv) cover all 120 business trials. The first required finding visible on a later call, a native length stop, a host refusal, a sampled diagnostic or a terminal suspension supplies the evidence. Transient availability checks are excluded from the blocker count. A sample can miss an earlier unrecorded defect.

* **Amazon** · Qwen 4 stopped for a question in five delivery trials. Qwen 3.6 accepted one task then encountered an invalid step input in all five. A local metadata catalog cannot verify live acquisition or a reopened workbook.
* **DeckCraft** · Qwen 4 had two questions and three evidence or input limit failures. Qwen 3.6 had scope, draft, presence, business-review and dependency failures. No qualified local DeckCraft CLI was available. These planning failures precede artifact creation and verification.
* **SlimFaaS** · Qwen 4 had four questions and one non-progressing repair. Qwen 3.6 accepted a first task then hit the contract limit five times. Supplied review material and metadata cannot establish external delivery. All three business cases were deliberately planning-only.

## All 40 conditions

Each cell gives the baseline and delivery pass counts out of five followed by matched gains and losses. The larger CSVs include distributions, phases, attempts, refused admissions, resource peaks and closure outcomes.

| Condition | Endpoint | Qwen 4 | Qwen 3.6 |
| --- | --- | ---: | ---: |
| field-birch | independentPlan | 5 → 5 (+0/−0) | 0 → 5 (+5/−0) |
| field-pine | independentPlan | 5 → 5 (+0/−0) | 0 → 5 (+5/−0) |
| field-oak | independentPlan | 1 → 5 (+4/−0) | 0 → 5 (+5/−0) |
| field-quartz | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-jade | independentPlan | 0 → 5 (+5/−0) | 0 → 0 (+0/−0) |
| field-coral | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-cove | independentPlan | 1 → 5 (+4/−0) | 0 → 4 (+4/−0) |
| field-topaz | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-plum | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-elm | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-indigo | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| field-lilac | clarification | 4 → 4 (+1/−1) | 5 → 0 (+0/−5) |
| field-umber | clarification | 2 → 5 (+3/−0) | 5 → 1 (+0/−4) |
| relay-cedar | independentPlan | 3 → 0 (+0/−3) | 5 → 3 (+0/−2) |
| relay-slate | independentPlan | 5 → 0 (+0/−5) | 4 → 0 (+0/−4) |
| relay-amber | independentPlan | 5 → 5 (+0/−0) | 0 → 3 (+3/−0) |
| chain-maple | independentPlan | 4 → 4 (+1/−1) | 5 → 4 (+0/−1) |
| chain-opal | independentPlan | 5 → 0 (+0/−5) | 5 → 1 (+0/−4) |
| chain-dune | independentPlan | 5 → 5 (+0/−0) | 5 → 5 (+0/−0) |
| key-willow | independentPlan | 0 → 5 (+5/−0) | 0 → 0 (+0/−0) |
| key-flint | independentPlan | 1 → 0 (+0/−1) | 0 → 4 (+4/−0) |
| key-fern | independentPlan | 5 → 1 (+0/−4) | 4 → 5 (+1/−0) |
| amazon | compilationOnly | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| deckcraft | compilationOnly | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| code-local | compilationOnly | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| sum-5 | verification | 5 → 5 (+0/−0) | 5 → 5 (+0/−0) |
| sum-500 | verification | 4 → 5 (+1/−0) | 0 → 5 (+5/−0) |
| vault-sand | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| vault-mist | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| vault-reed | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| vault-ice | clarification | 0 → 4 (+4/−0) | 3 → 0 (+0/−3) |
| irregular-20 | verification | 0 → 5 (+5/−0) | 0 → 5 (+5/−0) |
| irregular-100 | verification | 0 → 1 (+1/−0) | 0 → 4 (+4/−0) |
| irregular-500 | verification | 0 → 5 (+5/−0) | 0 → 5 (+5/−0) |
| seal-pumice | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| seal-marble | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| seal-shale | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| seal-granite | independentPlan | 0 → 0 (+0/−0) | 0 → 0 (+0/−0) |
| seal-chalk | clarification | 4 → 5 (+1/−0) | 5 → 0 (+0/−5) |
| seal-gneiss | clarification | 4 → 4 (+1/−1) | 5 → 2 (+0/−3) |

## Trial ledgers

| Family | Reference | First candidate | Second candidate | Delivered candidate |
| --- | --- | --- | --- | --- |
| field | [before](before-field.csv) · [calls](before-field-calls.csv) | [after](after-field.csv) · [calls](after-field-calls.csv) | [final](final-field.csv) · [calls](final-field-calls.csv) | [delivery](delivery-field.csv) · [calls](delivery-field-calls.csv) |
| regression | [before](before-regression.csv) · [calls](before-regression-calls.csv) | [after](after-regression.csv) · [calls](after-regression-calls.csv) | [final](final-regression.csv) · [calls](final-regression-calls.csv) | [delivery](delivery-regression.csv) · [calls](delivery-regression-calls.csv) |
| business | [before](before-business.csv) · [calls](before-business-calls.csv) | [after](after-business.csv) · [calls](after-business-calls.csv) | [final](final-business.csv) · [calls](final-business-calls.csv) | [delivery](delivery-business.csv) · [calls](delivery-business-calls.csv) |
| small | [before](before-small.csv) · [calls](before-small-calls.csv) | [after](after-small.csv) · [calls](after-small-calls.csv) | [final](final-small.csv) · [calls](final-small-calls.csv) | [delivery](delivery-small.csv) · [calls](delivery-small-calls.csv) |
| expanded | [before](before-expanded.csv) · [calls](before-expanded-calls.csv) | [after](after-expanded.csv) · [calls](after-expanded-calls.csv) | [final](final-expanded.csv) · [calls](final-expanded-calls.csv) | [delivery](delivery-expanded.csv) · [calls](delivery-expanded-calls.csv) |
| reserved | [before](before-reserved.csv) · [calls](before-reserved-calls.csv) | [after](after-reserved.csv) · [calls](after-reserved-calls.csv) | [final](final-reserved.csv) · [calls](final-reserved-calls.csv) | [delivery](delivery-reserved.csv) · [calls](delivery-reserved-calls.csv) |
| irregular | [before](before-irregular.csv) · [calls](before-irregular-calls.csv) | [after](after-irregular.csv) · [calls](after-irregular-calls.csv) | [final](final-irregular.csv) · [calls](final-irregular-calls.csv) | [delivery](delivery-irregular.csv) · [calls](delivery-irregular-calls.csv) |
| sealed | [before](before-sealed.csv) · [calls](before-sealed-calls.csv) | [after](after-sealed.csv) · [calls](after-sealed-calls.csv) | [final](final-sealed.csv) · [calls](final-sealed-calls.csv) | [delivery](delivery-sealed.csv) · [calls](delivery-sealed-calls.csv) |

## Priorities

1. Strengthen provenance from each caller parameter to every required consumer and from each output back to the intended observation. Use new independent structured controls for evaluation.
2. Keep the correct fragment when a second reader disagrees on the direction of an addition or the freshness of an observation. Verify the disputed evidence before proposing a narrowly scoped repair.
3. Reduce replan payloads and recover accurate user questions before expanding the range of structured fragments. Keep the admission ceiling, permissions, approvals and independent checks intact.
