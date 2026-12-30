# Compact typed decisions on Apple Silicon

The matched ordinary campaign verified **27 of 44** workflows, up from 15 of 44 in E. All 27 were arithmetic. Ten of 12 business trials reached model drafting. **No business plan reached semantic review or compilation.** Keep the PR in draft.

Under explicitly expanded synthetic capacity, both models completed 500 operations on the same production build. Three of the four trials passed independent execution checks. The ordinary limit stopped all four at eight accepted operations.

## Ordinary comparison with E

`matched` is a fresh 44-session matrix on `26082846e0a1d51270b48b94d51f08d71d9979be`. E measured `a253796159adf17afb369ed1109977c8910e7499` before subsequent changes. Both used the same frozen cases, starts, deployments, ordinary capacities and thinking off. A cell counts cold and warm runs with independently verified execution. Each run required a ready plan, completed semantic review, compilation, approval and execution. Every business cell had zero ready plans and zero executions.

| Case | E Qwen 4 | E Qwen 3.6 | Matched Qwen 4 | Matched Qwen 3.6 |
| --- | ---: | ---: | ---: | ---: |
| Amazon.fr workbook | 0/2 | 0/2 | 0/2 | 0/2 |
| DeckCraft presentation | 0/2 | 0/2 | 0/2 | 0/2 |
| Local SlimFaas review | 0/2 | 0/2 | 0/2 | 0/2 |
| 1 | 0/2 | 2/2 | 2/2 | 2/2 |
| 5 | 2/2 | 1/2 | 2/2 | 2/2 |
| 10 | 2/2 | 2/2 | 2/2 | 2/2 |
| 20 | 1/2 | 1/2 | 2/2 | 2/2 |
| 50 | 0/2 | 0/2 | 2/2 | 2/2 |
| 100 | 2/2 | 0/2 | 1/2 | 2/2 |
| 250 | 2/2 | 0/2 | 2/2 | 2/2 |
| 500 | 0/2 | 0/2 | 0/2 | 0/2 |
| **Verified trials** | **9/22** | **6/22** | **13/22** | **14/22** |
| **Verified operations** | **750** | **47** | **772** | **872** |

| Whole matrix | E | Matched |
| --- | ---: | ---: |
| Verified trials | 15/44 | 27/44 |
| Arithmetic trials | 15/32 | 27/32 |
| Accepted tasks / verified operations | 3,293 / 797 | 1,682 / 1,644 |
| HTTP calls / calls per verified operation including failures | 573 / 0.719 | 409 / 0.249 |
| Reported input / output / total tokens | 389,327 / 96,133 / 485,460 | 380,883 / 69,849 / 450,732 |
| Estimated request p95 / max | 4,565 / 6,278 | 6,642 / 7,957 |
| Estimated schema p95 / max | 1,308 / 2,638 | 3,033 / 5,666 |
| Global review p95 / max | 5,883 / 6,278 | 4,330 / 4,423 |
| First token p50 / p95 in ms | 186 / 1,314 | 475 / 4,738 |
| Planning / execution in ms, summed | 1,379,084 / 5,063 | 2,680,788 / 22,729 |
| Input / strict schema refusals | 13 / 4 | 5 / 0 |
| Output truncations / invalid output schemas | 3 / 3 | 3 / 3 |
| Consecutive repeated HTTP bodies | 0 | 0 |
| Evidence consultations / corrections | 1 / 10 | 14 / 8 |

The main reason for fewer accepted tasks was the four ordinary 500-step trials. Each stopped with `CONSTRUCTION_REVIEW_ALLOWANCE` after two calls and eight accepted tasks, previously 51 calls and 400 tasks. The warm Qwen 4 run at 100 introduced an unrequested input, left the compact representation and stopped with `REPLAN_NO_PROGRESS`. There were no repeated bodies anywhere within a matched session, no interrupted reissues and no rollbacks. The two models made 205 and 204 calls and generated 29,583 and 40,266 tokens respectively. All 70 global reviews were for arithmetic.

The matched run contains seven prospective measurements still marked `prepared`. They remain in the call file without a dispatch or refusal. Every `rejected_before_dispatch` event remains in the totals. A correction attempt counts as productive only on an effective patch or an accepted correction of the same intent. There were no such recorded transitions in the matched set. Five successful intent recoveries observed in E predate the new signal. Its historical zero cannot measure that outcome. Rows predating the signal have the same limitation.

## Business results and remaining failures

E had no actual business draft calls. In the matched matrix 10 of 12 business sessions dispatched 20 drafts, 14 for Qwen 4 and six for Qwen 3.6. Six tasks were accepted across the 12 trials. The 72 business calls yielded no local or global business review, compilation, approval or delivery. The full request median for business drafts was 7,522, p95 was 7,857 and the maximum was 7,957. The schema alone reached 5,593. The more expensive request mix explains why the overall request tail rose even as review size fell.

| Scenario | Qwen 4 cold / warm | Qwen 3.6 cold / warm |
| --- | --- | --- |
| Amazon | Discovery above limit / one task then an unhelpful clarification | Count taken from unrelated source data and premature public output, draft refused / one task then invalid selection and output limit |
| DeckCraft | Three tasks, guard correction rejected as unsafe / evidence follow-up too large | Correction made no progress / output limit |
| SlimFaas | Output limit / invalid clarification | One task then invalid implementation step and input limit / changed outputs, unsatisfied contract and excessive repair |

| Rejected request | Estimate / ceiling | Largest contributors in estimated tokens |
| --- | ---: | --- |
| Amazon discovery, Qwen 4 cold | 6,177 / 6,000 | Evidence 1,928, schema 1,711, descriptors 798 |
| Amazon draft, Qwen 3.6 cold | 8,426 / 7,999 | Schema 3,911, operation contracts 2,406, construction context 653 |
| DeckCraft draft after evidence, Qwen 4 warm | 8,199 / 7,999 | Schema 4,553, evidence 1,449, requirements 755 |
| SlimFaas implementation, Qwen 3.6 cold | 6,080 / 6,000 | Schema 2,116, context 1,128, requirements 843, interfaces 735 |
| SlimFaas replan, Qwen 3.6 warm | 12,720 / 7,999 | Schema 5,947, context 2,977, operation contracts 1,296 |

The matched intent maximum of 2,163 meets the target. No separate selection calls were dispatched. Implementation reached 5,966 and discovery 5,998. Four admitted replans had a median of 7,364 and a maximum of 7,855. The argument and correction grammar for a multi-part tool decision still exceeds the desired size. A source number is a possible count, never proof that it is an operation count. The model still sometimes promotes identifiers, invents inputs, misidentifies a producer or proposes a binding outside the issued interface. Preserving refusal and guard behavior prevents credit for these outcomes.

## Expanded comparison

`expanded` is separate from the 44 ordinary trials. It used the same production commit with thinking off, 512 calls and 5,000 nodes. Nine of 12 plans reached independent execution, totaling 2,550 verified operations. Qwen 4 verified 2/2 at 100, 2/2 at 250 and 1/2 at 500. Qwen 3.6 verified 1/2 at 100, 1/2 at 250 and 2/2 at 500. None was refused for input or strict schema size. No HTTP bodies repeated within a trial.

| 500 operations | Accepted / executed | Calls / reviews | Model input / output | Planning / execution ms | Max estimate | Public result |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Qwen 4 cold | 336 / 0 | 44 / 0 | 14,674 / 12,790 | 192,399 / none | 1,655 | Output limit |
| Qwen 4 warm | 500 / 500 | 80 / 16 | 66,360 / 8,711 | 170,098 / 767 | 4,319 | 125,250 |
| Qwen 3.6 cold | 500 / 500 | 80 / 16 | 66,801 / 10,004 | 153,998 / 745 | 4,316 | 125,250 |
| Qwen 3.6 warm | 500 / 500 | 80 / 16 | 65,638 / 9,718 | 143,206 / 690 | 4,316 | 125,250 |

Each successful run required 0.16 calls per verified step. The cold Qwen 4 response for positions 337 through 344 ended without a complete object after 8,192 generated tokens. Qwen 3.6 cold at 100 rejected the format of a valid producer ID during the last review and made no progress proposing the same work. At 250 it chose navigation and exhausted its output allowance in a nested sequence. None was retried as a replacement.

## Repeatability at ordinary capacity

The preselected ten sessions per model and size consist of the two matched starts followed by four additional cold and warm pairs in `r2`, `r3`, `r4` and `r5`. The two matched starts are counted only once. There were 58 verified executions in 60 trials. Both models completed the ten consecutive cases spanning 1 through 50 in the ordinary matrix, but neither was perfect across all repeated sizes.

| Model | 1 | 5 | 10 | Failure |
| --- | ---: | ---: | ---: | --- |
| Qwen 4 | 10/10 | 10/10 | 9/10 | Ninth run at 10 reached the output limit after eight tasks |
| Qwen 3.6 | 9/10 | 10/10 | 10/10 | Fifth run at 1 rejected the correct operand order in the review of zero plus one, then proposed the same work |

The one-step case illustrates two independent problems. Early builds invited extra caller inputs and implausible counts. The remaining error in this series came after the correct operation had already been produced. Treating a semantic reviewer as an infallible oracle would lose valid workflows.

## Reasoning and memory

The distinct [reasoning trials](mac-decisions-reason.csv), [call measurements](mac-decisions-reason-calls.csv) and [summary](mac-decisions-reason.json) use the same production commit. Compare only the four cold Qwen 4 sessions for Amazon, SlimFaas, 1 and 10 operations. Navigation stayed off. Seven draft calls used low effort, one repair and two global reviews used high effort. No local review was reached. Qwen 3.6 remained on its supported Boolean off setting. Named levels were never mapped to it.

| Qwen 4 cold | Verified | Calls | Input / generated tokens | Planning ms | Effective corrections / attempts | Input refusals |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Matched off subset | 2/4 | 17 | 20,156 / 9,842 | 356,014 | 0/0 | 1 |
| Phased | 2/4 | 22 | 32,422 / 12,974 | 208,085 | 1/1 | 2 |

Both verified the two arithmetic cases. Amazon reached three drafts with phased effort but a repair after identity and input conflicts required 11,914 estimated tokens, including 5,863 for schema and 2,379 for contracts. A successful intermediate SlimFaas patch was recorded even though a later draft required 10,807 including 3,807 for schema. Both exceeded 7,999 and were blocked. No strict schema refusals occurred. This experiment provides no reason to change default effort. The off subset includes a particularly slow truncated response. Single pairs under different system loads cannot support a speed claim.

Across the 211 sessions the measured Ollama RSS peak was 25.84 GiB. Sampling includes all local Ollama processes. Swap is system-wide. It started near 2.00 GiB, peaked at 3.33 GiB in the matched set and reached 5.42 GiB during the expanded warm Qwen 4 run at 500. The matched Ollama RSS peaks were 23.82 GiB for Qwen 4 and 22.02 GiB for Qwen 3.6. Eight sessions recorded pressure levels 1 and 2, the other 203 recorded only 1. The measurements include periods of variable background load and sampling gaps. No concurrent full .NET validation ran during these measurements. Per-session CPU is benchmark process CPU, excluding inference server CPU. The matched medians were 17,312.5 ms overall versus 5,580.5 ms in E. As with elapsed time, the mixes of work differ.

The 207 thinking-off rows include 103 targeted trials, 44 ordinary comparisons, 12 expanded comparisons and 48 additional small trials. The four phased runs are separate. Across all reports, 211 distinct sessions were checked against their receipts. For every verified arithmetic session a second pass recomputed the entire expected trace and compared every element and the actual public return. Only content-free fields are published.

## Deterministic current protocol

`CapturedDecisionExecutionTests` uses normal model-bound capture with `construction_wire=1`, the issued schema, scripted decisions and a restored session. The eight successful synthetic runs start at three and alternate addition and subtraction. Together they check 936 runtime values. They are separate from live inference and from the legacy scale suite.

| Recorded tasks | 1 | 5 | 10 | 20 | 50 | 100 | 250 | 500 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Calls | 3 | 3 | 4 | 5 | 10 | 18 | 41 | 80 |
| Global reviews | 1 | 1 | 1 | 1 | 2 | 4 | 8 | 16 |
| Max input estimate | 2,155 | 2,453 | 2,669 | 3,108 | 3,788 | 3,914 | 3,958 | 3,953 |

A separate 100-task run injected the wrong operand at 31. The reviewer challenged it, the authorized correction used 4,482 estimated tokens and execution verified the repaired chain in 20 planning calls. A 500-task correction fixture at task 499 used 3,404 estimated tokens with 2,601 schema bytes. It checked the affected neighbors, the unchanged original and rejection of an unauthorized second edit. Eight linked evidence reads peaked at 4,194. These are bounded regressions in the respective paths. Live general tool repairs can still be too large.

Projection tests at 1, 2, 31, 32, 33, 63, 64, 65, 100, 250 and 500 check missing and duplicated actions, wrong sources and public returns, and replacement by a literal. Initial and operand mutations must remain visible for semantic review. These tests construct projections directly and confer no execution credit. Isolated tool tests cover an external count, date, typed loop, conditional unit conversion and multiple results. They exercise compilation and runtime separately from the captured arithmetic session.

## Legacy scale and reproducibility

The [scale measurements](mac-decisions-scale.json) compare a fresh run on `6f7583108e4a6934041884d2af5d711350d6408b` with the production source of `26082846` at reporting commit `908b88ce`. The two sets contain the same 104 tests, including 75 timed instances with final review and execution. Both passed 104/104. The aggregate includes projection and diagnostic tests. Do not treat 104 as a count of verified executions or current model-bound sessions.

| Comparable measurement | Before | After |
| --- | ---: | ---: |
| Process CPU in 75 measured cases, ms | 146,961.722 | 148,589.968 |
| Cumulative allocations, bytes | 221,067,383,280 | 221,108,423,104 |
| Maximum estimated request in scale suite | 7,997 | 7,997 |
| Full scale command, seconds | 165.41 | 164.39 |
| Command peak resident bytes from macOS time | 812,138,496 | 777,502,720 |

CPU increased 1.11% and allocations increased 0.019%. This single comparison does not establish a performance improvement. The macOS process peak field from the test runtime was zero, so the table reports the separate command measurement. The Release benchmark built with warnings as errors, zero warnings and zero errors. All 16 planner qualification tests and 18 local Ollama Python tests passed. The [PR](https://github.com/GnouGo/GnouGo/pull/123) tracks full host, package, native smoke and CI results.

Use the [local qualification procedure](../../local-ollama-qualification.md) with a fresh private directory per batch and immutable production SHA sidecars. For the matched matrix use `--verify` without case filters. For expanded capacity use `--verify --expanded --cases sum-100 sum-250 sum-500`. The additional four pairs per model use `--verify --cases sum-1 sum-5 sum-10`. The reasoning set uses `--phased --models qwen4:35b-a3b-nvfp4 --verify --cases amazon code-local sum-1 sum-10 --cold-only` after separate native controls. Export it with `--measured --phased`. Keep historical, targeted and repeated sessions in their own batches.

## Protocol and evidence boundary

All trials used the same checkout and incremental coordinator. Only the two preinstalled deployments were admitted through a loopback Ollama 0.40.26 server with cloud disabled, one loaded model, one concurrent request and a measured context of 32,768. Native controls checked identity, cold and warm starts, strict nesting, nonstream output and truncation. No download, paid inference, historical campaign reservation or financial policy change was involved. The model digests are recorded in every trial row.

* `qwen4:35b-a3b-nvfp4` used `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0`.
* `qwen3.6:35b` used `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba`.

The [trial CSV](mac-decisions.csv) and [call CSV](mac-decisions-calls.csv) use the frozen prompts and distinct sessions. Join them on batch, case, model and start. Each trial carries its build SHA, context, reasoning profile, capacity, outcomes, timings, usage and diagnostic codes. The call rows include rejected decisions, full estimates, limits, component bytes and estimates, schema size, time to first token, transport outcome and recorded transitions. The [JSON summary](mac-decisions.json) separates models, cases, phases and builds. Percentiles use nearest rank. Token counts reported by Ollama and conservative request estimates answer different questions. Estimates include the complete serialized request and envelope. No request may exceed 7,999 estimated input tokens or the lower captured phase limit. A refusal is a failed qualification outcome.

A plan is ready only after semantic review and compilation. Only the frozen, pure arithmetic cases qualify for isolated artifact-bound test approval. The independent reviewer compares the complete typed task declarations with the requested initial zero, distinct additions, every operand and immediately preceding producer. It checks the graph and compiled step identities, verifies the approval hash and runs only the set executor. The trace must contain the expected intermediate value at every step and the actual final public integer. No oracle values enter a planning request. For 500 steps the required final return is 125,250. Accepted tasks alone confer no credit for execution.

Business trials were planning only. Discovery used the existing fixture metadata. There was no business approval, execution, browser session on Amazon, repository checkout, publication, message or external effect. No DeckCraft executable was on PATH, no CLI override was configured and the fixture exposed no DeckCraft CLI. This limits the available capabilities. It does not excuse a malformed proposal or a refusal during planning.

## Engineering findings

The common unit is a constrained decision about a contribution to an existing scope. The model identifies the business responsibility, concrete operations, bindings and unresolved choices. The host checks the issued interface against retained state, expands it into ordinary typed tasks, compiles, checks semantics and owns progress, permissions and recovery. Public returns, controls, groups, cross-scope bindings, predicates, transformations, failure handling and cleanup keep their shared TaskPlan contracts. A focused argument page is useful for a single tool. Inseparable actions, prerequisites and nested behavior retain the ordinary composition and navigation paths. Larger controls can still require the recursive grammar.

A numeric result by itself cannot select the compact binary sequence when an external source is advertised or no operation count was declared. Caller variables and fixed values have distinct admission choices. A bounded literal domain helps with invented counts. An explicit navigation action remains available. These guards do not prove that a model has understood the origin of a requested fact or that a chosen literal is legitimate. A syntactically valid tool binding still needs business review.

Earlier failures were inspected separately from the fresh runs. In D2 the Amazon discovery request measured 13,074 against 6,000 with 7,156 attributable to evidence. In C5 an evidence follow-up reached 8,561 including 5,722 for evidence. A correction reached 16,752 including 7,265 for construction context, 2,294 for evidence, 2,173 for requirements and 2,729 for schema. E and F included oversized corrections and mistaken gap or public-return findings. [The earlier campaign](mac-incremental.md) remains unchanged.

The new presentation keeps the original requirement once when identities and text match, pages retained originals and tool interfaces, shares equal source and cursor choices, and constrains discovery to the next read. An issued group of reads still resolves atomically on a clone and is admitted against its complete prospective request. Scoped corrections keep authorized slots, the failed expression, exact producer and consumer, positions and immutable task links. Review presents one-based assigned actions separately from supporting rows with consistent aliases for actual caller returns. The coordinator checks declared counts, identities and links. Reviewers still decide meaning, coverage and unresolved concerns.

The eight-operation upper bound comes from the existing draft allowance. The last contribution uses its exact remaining size. A larger adaptive fragment cannot exceed the captured recursive task maximum. Smaller fragments remain possible through ordinary navigation but require more calls. For a declared sequence of 500 after eight accepted operations even the optimistic bound requires 62 more drafts and at least four reviews. The actual ordered review uses 16 pages. Ordinary capacity stays at 64 calls and 300 steps. Only explicit synthetic expanded runs use 512 calls and 5,000 steps. The early stop applies once that sequence is selected and the remaining work cannot fit.

## Targeted iterations

These batches locate regressions and establish feasibility. They are separate from matched comparisons. See the trial rows for the full commit hash, terminal status and diagnostics.

| Batch | Commit | Coverage | Verified executions | Observations |
| --- | --- | --- | ---: | --- |
| a | 3dcd8fea | 6 cold business | 0 | Five input refusals. An explicit discovery action alone was insufficient. |
| b | 4760059a | 6 cold business | 0 | First real business draft dispatched at 7,963. One identical HTTP body repeated after a completed response. Both physical attempts remain in the call data. |
| c | 301ebd89 | 6 cold business | 0 | Tool arguments could be bound separately. Four input refusals remained. |
| d | b6a25805 | 6 cold business | 0 | An empty optional argument list could be accepted. Structural acceptance did not establish meaning. |
| small | b6a25805 | 4 one-step trials | 0 | Stopped the series before step five after invented caller inputs. |
| pilot | eb81b348 | 2 cold one-step trials | 0 | Invented counts included 2,024,803,265. |
| business | eb81b348 | 6 cold business | 0 | A literal was substituted for a caller variable. Two discovery refusals remained at 6,523 and 6,333 against 6,000. |
| count | 1979009b | 4 cold trials at 1 and 5 | 3 | Source-grounded counts helped. One review misread the public binding. |
| regression | 53de81ce | 20 trials at 1 through 50 | 11 | 192 verified operations. Correct small plans were sometimes rejected over the starting literal, order or return alias. |
| scaling | 53de81ce | 6 expanded cold trials at 100, 250 and 500 | 4 | Qwen 4 verified all three. Qwen 3.6 verified 250. At 100 and 500 it inferred a gap from a partial review and correction reached 8,343 and 8,665. |
| tools | bcb081b2 | 6 cold business | 0 | The Amazon caller input was captured. A 7,783 prospective draft grew to 8,275 after journal updates. Both models took an identifier in a URI for a task count. |
| audit | bcb081b2 | 12 trials at 1, 5 and 10 | 11 | The final warm Qwen 4 trial invented a caller parameter. |
| long | bcb081b2 | 1 expanded cold trial at 500 | 1 | Qwen 3.6 verified all 500 operations after the review assignment was made explicit. |
| bound | 21117c6c | 6 cold business | 0 | Three input refusals. Both models parameterized the code review. Qwen 3.6 repeated a field selection recursively until its 8,192 output tokens ran out in Amazon. |
| r1 | 21117c6c | 12 trials at 1, 5 and 10 | 11 | Qwen 4 exhausted 2,048 output tokens on a one-step warm review without a verdict. |

The first cold verified 500-task executions each used 80 calls including 16 reviews. Qwen 4 on `53de81ce` took 165,744 ms for planning and 783 ms for execution, with a maximum admitted estimate of 4,116. Qwen 3.6 on `bcb081b2` took 130,183 and 693 ms respectively with a maximum estimate of 4,316. These are individual observations on different builds.

The later tool change excludes numeric fragments embedded in identifiers from the suggested count domain. It stages a binding after a contract inspection, exposes two producer ports plus exact continuation, requires a nonempty invocation objective and keeps auxiliary stall accounting in the journal so it cannot change the measured argument decision. No financial or permission controls changed.

## Next experiments

1. Reproduce the 6,177 discovery request and 8,426 multi-part draft with a local fixture containing a long operation description, a required caller input and a later public return. Measure each subdecision after the journal update. Split the argument decision from completing the public binding while retaining navigation for controls, prerequisites and cleanup.
2. Exercise the 12,720 correction shape with a real failed multi-operation consumer. Bind its rejected input and editable location to the existing repair slot. Preserve the authoritative contract and page the alternatives. Check guard, receipt invalidation, recovery and tenant confinement before another live business run.
3. Re-run only the affected cold business cases first. Require a reviewed, compiled plan for each eligible scenario. Provide authorized DeckCraft metadata before treating it as available. Do not approve business actions.
4. For ordered reviews, test stable position aliases against the false identifier and initial-operand objections. Keep adversarial wrong-value and missing-link cases. Measure output truncation separately. Keep ordinary ceilings and off as the comparison profile.
