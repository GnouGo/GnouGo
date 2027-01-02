# Physical calls, input calibration and cost

[Results](README.md) · [Conditions and definitions](method.md) · [Calibration replay](calibration.csv) · [Component ledger](components.csv)

## Receipt audit

All 1,600 trial identities were distinct. The four series account for **10,337 physical requests**, of which 10,335 have matched terminal native receipts. Each dispatch was checked against its retained hash, call order, deployment, options, host admission and loaded context. Completed receipts reconcile to the native counters. The server recorded 11,508 chat requests in total including 14 native probes, 60 development source readings and 1,097 pilot requests. No model request was needed to execute an approved plan. External LLM cost was **€0**. Local elapsed time, memory and electricity are separate from that figure.

Two delivery trials stopped after HTTP 200 without a terminal native receipt. The sixth call of vault-mist on Qwen 3.6 in repetition 2 hit an output stall and a broken pipe. The last call of seal-granite on Qwen 4 in repetition 5 had no retained completion. Neither trial compiled or passed. Both requests count as sent. Their native token and generation counters are blank. They are separate from known length stops. Two automated continuity checks verified the completed prefixes against the manifest, dispatch logs, host results, active library hashes and server count. The runner continued with the 29 and four wholly absent trials respectively. Neither interrupted call was repeated. Only transport integrity and counts were checked during sealed recovery.

Native delivery totals therefore cover **2,634 of 2,636 calls**. They are lower bounds. Percentiles use available observations. Every complete request estimate and physical call remains counted. `nativeReceipts` and `missingNative` identify incomplete groups in the [delivery summary](delivery-summary.csv).

| 400 trials each | Before | First candidate | Second candidate | Delivery |
| --- | ---: | ---: | ---: | ---: |
| Physical requests | 2,519 | 2,428 | 2,754 | 2,636 |
| Complete native counters | 2,519 | 2,428 | 2,754 | 2,634 |
| Host estimated input | 9,505,907 | 8,368,237 | 10,761,403 | 9,835,416 |
| Estimated P50 / P95 / max | 3,401 / 7,421 / 7,999 | 2,760 / 7,345 / 7,992 | 3,611 / 7,145 / 7,998 | 2,960.5 / 7,608 / 7,993 |
| Native input | 3,260,972 | 2,984,839 | 3,926,353 | 3,689,316 |
| Native input P50 / P95 / max | 1,088 / 2,776 / 4,334 | 1,122 / 2,572 / 5,816 | 1,081 / 2,851 / 7,149 | 1,146 / 2,997 / 7,154 |
| Native output | 491,826 | 341,227 | 664,235 | 379,452 |
| Native output P50 / P95 / max | 85 / 316 / 8,192 | 68.5 / 256 / 8,192 | 109.5 / 352 / 8,192 | 74 / 274 / 8,192 |
| Input refusals | 101 | 77 | 117 | 111 |
| Length stops | 19 | 10 | 31 | 12 |
| Planning seconds | 8,067.435 | 6,880.979 | 9,300.973 | 7,407.195 |
| Execution seconds | 5.004 | 17.485 | 18.756 | 19.301 |
| Peak process RSS / system swap, GiB | 24.146 / 2.997 | 23.670 / 2.844 | 23.807 / 2.850 | 23.755 / 2.783 |

No dispatch reached 8,000 estimated input tokens. Both the host and the independently serialized native body stayed below the limit, including seed and temperature. Delivery's highest native-body estimate was 7,530. The highest host estimate plus issued output allowance was 16,185. Lower phase ceilings and output reservations remained active. No measured completion exceeded its issued allowance. Neither the 5,000 P95 target nor the refusal reduction target was met.

| Deployment | Requests | Estimated input | Native input | Native output | Refusals | Truncated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 | 1,530 → 1,294 | 5,786,814 → 4,666,838 | 2,075,315 → 1,692,103 | 194,019 → 166,825 | 54 → 46 | 7 → 8 |
| Qwen 3.6 | 989 → 1,342 | 3,719,093 → 5,168,578 | 1,185,657 → 1,997,213 | 297,807 → 212,627 | 47 → 65 | 12 → 4 |

| Phase | Before | Delivery |
| --- | ---: | ---: |
| Intent including independent checks | 723 | 679 |
| Selection | 160 | 32 |
| Implementation | 460 | 426 |
| Discovery | 359 | 362 |
| Draft | 566 | 597 |
| Local review | 2 | 3 |
| Global review | 153 | 351 |
| Replan | 96 | 186 |

Independent source reading used 127 requests in 92 trials before and 244 in 176 delivery trials. The 117 extra reading calls are a gross change. Other phases also changed. Replans with an accepted edit rose from 8 to 45. Replans without an accepted edit rose from 88 to 141. Accepted intent corrections fell from 44 to 8. Four independently successful delivery trials followed an accepted change versus zero before. The two primary series each had zero immediately repeated identical request bodies within a trial.

## Savings and regressions

* Total planning time fell by 660.240 seconds (8.2%). Per-trial planning P50 / P95 / max changed from 15,996 / 54,251 / 140,678 ms to 15,611 / 32,099 / 124,116 ms. Execution P50 / P95 / max was 235 / 674 / 674 ms on 14 verified baseline executions and 298 / 666 / 713 ms on 45 delivery executions. The mixes differ.
* Field plan cost fell from 816/12 = 68.00 to 760/44 = 17.27 physical calls per pass. Historical cost rose from 587/61 = 9.62 to 659/45 = 14.64. Generic questions are excluded from both. The regular 500-step cost fell from 35/4 = 8.75 to 30/10 = 3.00. The irregular 500-step cost went from undefined to 76/10 = 7.60. All include failures.
* The 30 irregular trials needed 64 fewer calls and 709.359 fewer planning seconds. Their native input increased by 172,868 tokens. Native output decreased by 110,884. Qwen 3.6 needed additional pages on two of five 500-item lists. There is no overall physical-call saving across the complete matrix. Calls rose by 117, estimated input rose by 329,509 and measured input already exceeds baseline by 428,344 despite two missing native counters.
* Paired refusal counts fell by 75 on some trials, rose by 85 on others and overlapped by 26. This is a net **increase of 10**. Draft refusals fell from 57 to 22 while replan refusals rose from 33 to 88. The other delivery refusal was a global review. The 88 refused replans averaged 9,257 estimated tokens including 2,850 for schemas and 2,124 for repair context. No unsent request has native usage.

## Where the input goes

The final classifier was also applied offline to the baseline. This avoids crediting new labels with savings. The table shows summed per-component estimates over sent requests. The [full breakdown](components.csv) includes per-model byte counts, P95 when present and maxima. An envelope includes 256 tokens per request. The provider does not supply token counts by component.

| Component | Before | Delivery |
| --- | ---: | ---: |
| Instructions | 1,755,425 | 1,963,402 |
| Response JSON schema | 3,395,544 | 2,898,469 |
| MCP contracts | 319,147 | 396,551 |
| MCP descriptors | 344,189 | 365,411 |
| Construction context | 1,126,880 | 1,197,488 |
| History | 89,289 | 125,877 |
| Diagnostics | 32,706 | 63,203 |
| Repair context | 73,625 | 228,258 |
| Validation evidence | 52,827 | 153,752 |
| Other evidence | 177,484 | 175,172 |
| Fragments | 99,196 | 251,175 |

Schema estimates fell by 497,075. Repeated schema domains can share validated definitions. Focused root decisions omit unavailable lexical branches, contract previews stop at the phase target and identical repair diagnostics can reference an existing location. The full contract remains authoritative. More reviews, longer paths and repeated repairs offset these savings.

## Offline projection

The effective gate remains `ceil(serialized UTF-8 bytes / 3) + 256`, bounded by the phase ceiling, output reservation and context. `ILocalPlanningTokenCounter` was evaluated but left unbound. The installed deployment did not expose a reproducible native rendering and tokenizer including schema handling. A model template alone is insufficient. The local preflight count is blank. No projected estimate authorized an extra dispatch.

The frozen historical fit used 3,104 Qwen 4 and 2,998 Qwen 3.6 observations. For matching model, digest and context within the observed range, the offline estimator multiplies the estimate excluding the response schema by 88% and 85% respectively and rounds up. The sensitivity run adds 12.5%, rounded up and capped at the original estimate. Unknown or out-of-range data fall back to the full estimate. The [replay ledger](calibration.csv) separates later observations, missing usage, fallback counts and refusals.

| Independent sample | Measured calls | Missing | Full estimate undercounts | Projection undercounts | With margin | Refusals projected to fit, raw / padded |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Earlier validation split | 2,622 | 1 | 0 | 0 | 0 | 69 / 69 of 76 |
| Prior PR head | 1,923 | 0 | 0 | 0 | 0 | 72 / 72 of 83 |
| Fresh baseline | 2,519 | 0 | 0 | 0 | 0 | 92 / 92 of 101 |
| First candidate | 2,428 | 0 | 0 | 23 | 0 | 47 / 47 of 77 |
| Second candidate | 2,754 | 0 | 0 | 26 | 1 | 101 / 101 of 117 |
| Delivery | 2,634 | 2 | 0 | 26 | 1 | 63 / 63 of 111 |

One delivery global review had 5,861 native input tokens. Its full estimate was 6,743, the projection was 5,191 and the padded value was 5,840. Even the padded estimate was short by 21 tokens. This invalidates using it as a guaranteed upper bound. The 63 apparent fits are counterfactual. Refused requests were never sent.
