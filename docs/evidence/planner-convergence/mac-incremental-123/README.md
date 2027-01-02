# PR 123 · Incremental planning on the Mac

**Qualification failed.** Qwen 4 verified every 500-step run in three calls. Qwen 3.6 verified none after the change. The final build produced no wrong compiled plan in the independently checked cases, but also failed to compile any new structured or business case. Fewer false acceptances came with a loss of useful plans. Keep the PR in draft.

## Builds and evidence

All three builds ran 31 cases × two installed models × five repetitions. Every comparison uses the original reference. No attempt was removed, pooled across revisions or repeated to replace a failure.

| Code tested | Role | Trial and call files | Wall time |
|---|---|---|---:|
| [47021111f9b283f8d882dc39f5310e515f0d8cf0](https://github.com/GnouGo/GnouGo/commit/47021111f9b283f8d882dc39f5310e515f0d8cf0) | [Reference](before.md), production identical to e338e35e | [before summary](before-summary.csv) | 111 min |
| [b7a46016834e5394b9127c8d6e395cebc7418ba4](https://github.com/GnouGo/GnouGo/commit/b7a46016834e5394b9127c8d6e395cebc7418ba4) | [First candidate and regression review](first-candidate.md) | [after summary](after-summary.csv) | 113 min |
| [f29cca49bda713de28195619dfe2618d6763a387](https://github.com/GnouGo/GnouGo/commit/f29cca49bda713de28195619dfe2618d6763a387) | **Final** with the [public regression fixes](https://github.com/GnouGo/GnouGo/commit/0fe56176b991e5822300d06b793f2d16cdf0fe88) | [final summary](final-summary.csv) | 107 min |

The reference was built and exported before production edits. Its 270 public sessions were [published immediately](https://github.com/GnouGo/GnouGo/commit/c57566c393e690e291b263affcda99cf718718b8). The four new cases were pinned in the benchmark commit. The original 13 were unchanged. The reference holdout aggregate was opened after the first freeze. The first candidate then exposed a reproducible row-position error and large regressions on **public** cases. That led to a new freeze and a complete new campaign. The reference aggregate was thus known at the second freeze. The first candidate's holdout scores stayed hidden through the revision. No reserved result was used to design the fixes. Further validation should use a new blind set.

| Family | Reference | First candidate | Final |
|---|---|---|---|
| A · 13 workflows | [trials](before-field.csv) · [calls](before-field-calls.csv) | [trials](after-field.csv) · [calls](after-field-calls.csv) | [trials](final-field.csv) · [calls](final-field-calls.csv) |
| B · 9 regressions | [trials](before-regression.csv) · [calls](before-regression-calls.csv) | [trials](after-regression.csv) · [calls](after-regression-calls.csv) | [trials](final-regression.csv) · [calls](final-regression-calls.csv) |
| C · business | [trials](before-business.csv) · [calls](before-business-calls.csv) | [trials](after-business.csv) · [calls](after-business-calls.csv) | [trials](final-business.csv) · [calls](final-business-calls.csv) |
| D · five tasks | [trials](before-small.csv) · [calls](before-small-calls.csv) | [trials](after-small.csv) · [calls](after-small-calls.csv) | [trials](final-small.csv) · [calls](final-small-calls.csv) |
| E · 500 tasks | [trials](before-expanded.csv) · [calls](before-expanded-calls.csv) | [trials](after-expanded.csv) · [calls](after-expanded-calls.csv) | [trials](final-expanded.csv) · [calls](final-expanded-calls.csv) |
| F · four reserved cases | [trials](before-reserved.csv) · [calls](before-reserved-calls.csv) | [trials](after-reserved.csv) · [calls](after-reserved-calls.csv) | [trials](final-reserved.csv) · [calls](final-reserved-calls.csv) |

## What worked and what regressed

A workflow pass requires the independent oracle. A clarification pass requires the specified suspended question. An arithmetic pass requires approval, execution and verification of every intermediate output. Business trials stop at planning and can establish compilation only. No external tool or business workflow was approved or executed.

| Endpoint | Qwen 4 before → final | Qwen 3.6 before → final | Combined before → final | First candidate |
|---|---:|---:|---:|---:|
| Seven read chains | 0 → 11 / 35 | 20 → 0 / 35 | 20 → 11 / 70 | 0/70 |
| Four structured workflows | 0 → 0 / 20 | 0 → 0 / 20 | 0 → 0 / 40 | 0/40 |
| Two requested clarifications | 0 → 7 / 10 | 0 → 10 / 10 | 0 → 17 / 20 | 20/20 |
| All 13 workflows | 0 → 18 / 65 | 20 → 10 / 65 | 20 → 28 / 130 | 20/130 |
| Nine regression controls | 39 → 32 / 45 | 38 → 26 / 45 | 77 → 58 / 90 | 13/90 |
| Three business compilations | 0 → 0 / 15 | 0 → 0 / 15 | 0 → 0 / 30 | 0/30 |
| Five verified steps | 5 → 5 / 5 | 5 → 5 / 5 | 10 → 10 / 10 | 10/10 |
| 500 verified steps | 5 → 5 / 5 | 4 → 0 / 5 | 9 → 5 / 10 | 5/10 |
| Three reserved structured workflows | 0 → 0 / 15 | 0 → 0 / 15 | 0 → 0 / 30 | 0/30 |
| Reserved clarification | 0 → 4 / 5 | 0 → 5 / 5 | 0 → 9 / 10 | 2/10 |

The 13-case score reached 21.5%, far short of 80%. Excluding clarification controls, 11/110 possible plans passed, down from 20/110. Including the reserved structured workflows gives 11/140. These repeated cold trials share prompts and model digests. They measure repeatability on fixed conditions, with no claim of independent samples from a broader workload.

* **Read chains.** All 28 final successes across the 13 cases were paired gains and all 20 reference successes were lost. Birch, pine and oak use the same request under three catalogs. Qwen 4 passed 5, 4 and 1 repetition respectively, plus one cove repetition. Qwen 3.6 previously passed all four five times each. Its final first decisions on the first three sought clarification, including nine invalid questions. All five cove trials reached a contract limit.
* **Regressions.** The final build retained 55 paired passes, gained three and lost 22. Willow and flint account for 16 losses. Willow exposed conflicting interpretations, review failures and missing input capacity. Flint stopped on inconclusive reviews or invalid questions. Numeric role selection and the narrower second-reading trigger recovered substantial ground from the first candidate. The original regression rate remains unmet.
* **Reserved.** Sand, mist and reed failed all 30 trials on every build. The nine final successes were all on ice. Many Qwen 3.6 trials stopped to ask unnecessary questions. A lower call count after early suspension cannot establish improved generalization.
* **Oracle audit.** The reference compiled 111 generic plans, of which 14 failed the independent check. Inspection of all 14 showed the same entity label included in the key. That changes the actual lookup argument. None was an equivalent implementation. The first and final candidates compiled 13 and 69 generic plans respectively, all independently matched. There is no demonstrated structural false negative among the compiled plans. Different decompositions, equivalent string expressions or redundant bindings could still fail the strict oracle. A candidate stopped by the planner before compilation has no such equivalence verdict. No oracle was changed.

## Recorded operations and review

The [historical study](../mac-workflow-trials.md#isolated-sums) measured 80 calls per success, one intent, 63 drafts and 16 review pages. The new reference often used one intent, one explicit rule and eight review pages. The new compact review can use a single global call only after the host verifies every recorded operation, each dependency, the source, the checkpoint chain and the final binding. Incomplete proof falls back to ordinary review. The compiler and execution engine still receive 500 distinct tasks.

Each entry below is a physical request count in repetition order. A cross marks a failed trial. The numerator for calls per verified run includes failures.

| Build and model | 1 | 2 | 3 | 4 | 5 | Verified | Calls / verified |
|---|---:|---:|---:|---:|---:|---:|---:|
| Reference · Qwen 4 | 10 | 10 | 10 | 10 | 10 | 5/5 | 10 |
| Reference · Qwen 3.6 | 5 × | 10 | 10 | 10 | 10 | 4/5 | 11.25 |
| First candidate · Qwen 4 | 3 | 3 | 3 | 3 | 3 | 5/5 | 3 |
| First candidate · Qwen 3.6 | 4 × | 4 × | 4 × | 4 × | 4 × | 0/5 | undefined |
| Final · Qwen 4 | 3 | 3 | 3 | 3 | 3 | 5/5 | 3 |
| Final · Qwen 3.6 | 4 × | 4 × | 4 × | 4 × | 4 × | 0/5 | undefined |

Each final Qwen 4 trial used one intent, one draft and one global review. The five successful executions verified 2,500 intermediate outputs and five results of **125,250**. Qwen 4 native input plus output fell from 160,126 to 15,012 across five trials. Summed planning time fell from 224.131 s to 85.166 s, with 3.214 s of final execution time. All ten five-step controls succeeded at three calls each.

Qwen 3.6 rejected the compact evidence even after the rendering correction. Inspection confirmed absolute positions 1, 499 and 500 in every final request. Each reviewer treated the sampled actions as insufficient proof of complete recording. A fourth call attempted correction and stopped without progress. No approval or execution followed. The successful reference executions verified another 2,000 intermediate outputs for that deployment. A future option is a complete compact coverage representation with explicit evidence retrieval. A rejection must never be treated as acceptance.

Across both models the 500-step cost went from 95/9 = 10.56 to 35/5 = 7 calls per success while reliability fell. The 13-case cost went from 878/20 = 43.90 to 821/28 = 29.32 with questions included. For the 11 realizable cases the cost rose from 748/20 = 37.40 to 775/11 = 70.45. For regressions it rose from 571/77 = 7.42 to 597/58 = 10.29.

## Business blockers

The [first-blocker ledger](business-blockers.csv) covers all 90 attempts and includes terminal diagnostics separately. A failure returned by the host, a native length stop or a required diagnostic in the next request can precede the 350 ms state sample. The ledger uses the earliest observed event and reports completed calls at that boundary. An unsent request can follow an earlier semantic error at the same count. Terminal clarification is reported when no earlier defect was observed. Sampling can still miss short-lived findings.

| Ten trials per case | Calls before → final | Input refusals | Truncations | Tasks retained across attempts | Compilations |
|---|---:|---:|---:|---:|---:|
| Amazon | 91 → 105 | 3 → 4 | 0 → 0 | 14 → 8 | 0 → 0 |
| DeckCraft | 51 → 44 | 7 → 5 | 2 → 0 | 0 → 0 | 0 → 0 |
| SlimFaaS (code-local) | 64 → 68 | 6 → 5 | 1 → 1 | 5 → 6 | 0 → 0 |

Amazon first hit seven unavailable step inputs, two contract limits and one repeat without progress. Restricting visible object-port projections did not resolve all producer and field choices. DeckCraft hit four clarification stops, three draft limits, two dependency errors and an input limit. It lacks a qualified local presentation tool. SlimFaaS hit four source-coverage failures, three clarification stops, two contract limits and a length stop. A correction accepted by the host can still leave an unusable plan. No business delivery is established.

## Admission, performance and accounting

| All 310 sessions per build | Reference | First candidate | Final |
|---|---:|---:|---:|
| Physical model requests | 2,072 | 2,106 | 1,923 |
| Estimated complete input total | 7,985,742 | 7,490,802 | 7,317,180 |
| Estimated P50 / P95 / maximum | 3,860 / 7,455 / 7,999 | 2,768.5 / 7,473 / 7,998 | 3,427 / 7,409 / 7,995 |
| Native input total | 2,993,154 | 2,426,964 | 2,519,218 |
| Native input P50 / P95 / maximum | 1,180 / 2,966 / 4,018 | 911 / 2,722 / 3,640 | 1,137 / 2,632 / 3,695 |
| Native output total | 311,788 | 370,785 | 326,354 |
| Native output P50 / P95 / maximum | 73 / 251 / 8,192 | 90 / 227 / 8,192 | 83 / 257 / 8,192 |
| Time to first token P50 / P95 / max (ms) | 686 / 3,861 / 4,481 | 461 / 3,964 / 4,466 | 641 / 3,903 / 4,423 |
| Host input refusals / relay refusals | 101 / 0 | 57 / 0 | 83 / 0 |
| Length stops | 10 | 15 | 13 |
| Corrections / accepted corrections | 102 / 14 | 459 / 38 | 135 / 31 |
| Replan calls without an accepted edit | 61 | 130 | 65 |
| Planning / native generation / execution (s) | 5,952.495 / 3,159.539 / 8.424 | 6,128.806 / 3,695.453 / 5.632 | 5,737.863 / 3,152.132 / 5.530 |
| Peak Ollama RSS / system swap (GiB) | 23.603 / 3.112 | 23.872 / 3.065 | 23.793 / 3.042 |
| Compiled / approved / executed / verified | 130 / 19 / 19 / 19 | 28 / 15 / 15 / 15 | 84 / 15 / 15 / 15 |
| External inference cost | €0 | €0 | €0 |

Time values sum over trials. Generation is part of planning. Memory is sampled process RSS and machine-wide swap, not an allocation attributable solely to planning. A correction can occur outside the replan phase. Accepted corrections count an applied patch or corrected intent. The separate replan column counts individual requests that did neither. Neither metric certifies a successful recovery.

| Calls by phase | Reference | First candidate | Final |
|---|---:|---:|---:|
| Intent, including any extra reading | 314 | 947 | 500 |
| Selection | 4 | 91 | 112 |
| Implementation | 480 | 351 | 397 |
| Discovery | 377 | 190 | 304 |
| Draft | 591 | 269 | 420 |
| Local review | 5 | 4 | 1 |
| Global review | 226 | 102 | 121 |
| Replan | 75 | 152 | 68 |

**Every dispatch stayed below 8,000 estimated tokens** on both complete host requests and serialized native bodies. Native body maxima by the same byte formula were 7,388, 7,037 and 7,567. The final estimated P95 missed 5,000. Oversized preparations are still visible. Of the 83 final refusals, 78 exceeded 7,999 and five exceeded a lower phase limit. There were 56 draft, 22 repair and five implementation refusals. Input estimates for refused requests have no provider measurements.

| Host refusals | Before | Final | Removed in matching trial | New in matching trial |
|---|---:|---:|---:|---:|
| A · 13 workflows | 52 | 47 | 30 | 25 |
| B · regressions | 2 | 14 | 0 | 12 |
| C · business | 16 | 14 | 8 | 6 |
| D and E · arithmetic | 0 | 0 | 0 | 0 |
| F · reserved | 31 | 8 | 25 | 2 |
| Total | 101 | 83 | 63 | 45 |

**18 fewer refusals overall, five more on the 270 public trials.** Thirty-eight refusals remained in matching trials. A paired difference compares the counts within a common case, model and repetition. It cannot establish that the exact same payload was admitted, especially after an earlier question or termination. There were no admissions gained by relaxing a threshold.

The full estimate remains `ceil(serialized UTF-8 bytes / 3) + 256`. The optional local preflight counter receives a copy of the exact request and can only tighten admission. Neither installed deployment exposed a locally reproducible pair of exact tokenizer and native renderer. A prompt placeholder or tokenizer configuration cannot establish equivalence to the active renderer. Local counts are blank. Native counts come from terminal provider receipts only.

The [offline projections](input-projections.csv) put 86/101 reference refusals and 72/83 final refusals within their own phase limits. The unpadded historical projection underestimated native input on 56 admitted reference calls, all in expanded arithmetic. Padding by one eighth gave zero observed undercounts on these three builds. This is observation only. The [historical recalculation](development.md#retrospective-input-estimates) reproduces 10/18 on one ledger and 9/17 on the only ledger with 17 refusals.

Among admitted requests, the separately estimated schema, instruction, MCP contract and construction-context totals changed from 2,503,075 / 1,484,475 / 415,525 / 1,551,031 to 2,512,765 / 1,373,875 / 290,381 / 1,255,920. Total schema cost rose slightly. The components map records serialized bytes and estimated tokens. Descriptors, interfaces, evidence, requirements, numbered source and the envelope have their own entries. Component rounding and the envelope allowance make independent component estimates unsuitable as native usage.

## Architecture, controls and next work

The [planner contract](../../../incremental-taskplan-construction.md) still uses one coordinator, one TaskPlan, one compiler and one execution engine. The revised production diff has no model, fixture, service-name or test-size branch. It retains issued decisions and validates accepted work, permissions, effects, source versions and approval against the compiled artifact. The compact uniform proof requires exact coverage. A successful mechanical check cannot override the business reviewer. Checkpoint-prefix hashing adds work as a sequence grows.

The second reading uses original text, authorized answers and version-bound visible observation meanings. C# checks ordered producers, lookup, affixes, guards and public return for explicit chains. Other claims receive structural checks. Meaning, freshness beyond service identity, and full control semantics still need review. The targeted check covers only eligible compact single-page originals. It can miss a wrong unique key. It ran 72 times across 63 final sessions, versus 544 calls across 232 initial candidate sessions. Six correct final generic plans had an extra reading. The lower false-acceptance count cannot be credited to that check alone.

See the [development study](development.md) for all 360 additional local calls, source-numbering overhead, the two reading policies, and the 24 deterministic irregular-list measurements. Fixed and adaptive sizing at cap eight both needed 63 drafts for 500 irregular operations, versus 64 with the old ramp. The higher experimental caps were never enabled in the host.

Priorities are to distinguish missing user choices from supplied values, improve grounding of compound keys and literal sides, make the full rule coverage intelligible without ambiguous samples, and make mandatory contract and repair evidence fit earlier. Validate against fresh bilingual cases. Do not waive a review, assume a missing connector exists or raise the captured budgets.

## Reproduction and limits

Use [the reference setup and exact six command lines](before.md#reproduction) and [the local qualification guide](../../../local-ollama-qualification.md). For each tested SHA, build the benchmark in Release on the single main checkout with the SDK pinned by global.json. Run the fixture check, both prepare commands and verify the manifest hashes in the reference report. Keep a distinct private directory per family. Write the full tested SHA to the corresponding batch sidecar. The benchmark file, runner, generation inputs, existing 13 workflows, four reserved fixtures and oracles are fixed across the comparisons, apart from the added nullable local count in the measurement export. Both manifests were byte-identical across builds.

The two installed native probes at 32,768 context were checked before the reference. The same loopback server and deployment digests were retained, with a single loaded model, one in-flight request, no cloud, no fallback, no thinking, seed 42 and temperature zero. All three builds used five fresh cold repetitions per condition, balanced in manifest order. The ordinary cap was 64 calls and 300 nodes. Only sum-500 used 512 and 5,000. All business catalogs were local metadata only. Only arithmetic was approved and executed.

For reproduction without inference, run the following from the repository root with the documented Python environment. Each paired report checks one family and a single SHA on each side.

```sh
e=docs/evidence/planner-convergence/mac-incremental-123
for version in after final
do
  for family in field regression business small expanded reserved
  do
    python3 scripts/analyze-local-ollama.py --matched \
      "$e/before-$family.csv" "$e/$version-$family.csv"
  done
done
```

Join trial and call records by batch, model, case, start and repetition. The trial supplies the full SHA and digest. Count only admitted rows as physical calls. The other rows preserve measurements of preparations and refusals. For each case and deployment, group by phase, sum native counters and durations, use the median and nearest-rank P95 on admitted calls and take maxima for sampled memory. The summaries include failures in calls per pass. Empty fields denote inapplicable or unavailable data, including business correctness and ratios without a success. The separate business endpoint is compilation. Only positive compiled outcomes can be checked for structural equivalence here.

All 930 sessions had distinct identities. Each of the 6,101 campaign dispatches had a matching terminal receipt, request hash and native counters. The server recorded 6,475 successful local chat calls including 360 development calls and 14 native controls. Unload requests are administrative. No uncertain request was retried. The private server was unloaded and stopped. No private prompts, plans, session IDs, raw logs or binaries are included.

The final full solution test with warnings as errors passed 11,465 tests with 16 skips and no failures, including 4,326 planning tests. The Release solution build reported zero warnings and zero errors. The two Python suites passed 23 and 35 tests. The offline fixture check passed. The skip count remains a coverage limit. All three GitHub workflows passed for the final measured SHA.
