# Development controls for PR 123

The first five comparisons preceded the initial freeze. A sixth checks a correction motivated by public regressions. None uses reserved results. The 360 source-reading calls are separate from the two end-to-end campaigns. The width test and historical projections involve no inference.

## What the extra reading can detect

Six synthetic requests each have a correct candidate and a deliberately incorrect candidate. Four involve observations. One substitutes an alternative key, one reads an old observation, one uses the wrong service with the same signature and one reverses a suffix. Two substitute a wrong literal. The model sees only the source and applicable observation descriptions. The offline C# check applies the same reading to both candidates. The control for a shared wrong key also puts the wrong key in the primary interpretation in the unit suite.

A discrimination requires accepting the valid candidate **and** detecting the mutation. A false block rejects the valid candidate, even if it also rejects the mutation. A miss permits both. Unusable includes clarification, invalid references and unusable answers. This measures a guard in isolation. It cannot establish how many delivered errors the guard would avert.

| Reading version | Policy | Calls | Discriminations | False blocks | Misses | Unusable | Native input / output |
|---|---|---:|---:|---:|---:|---:|---:|
| [Numbered ranges](development.csv) · e69131bd | All | 60 | 0 | 44 | 0 | 16 | 35,770 / 4,963 |
| [Quotes and occurrences](occurrence.csv) · 34fc7d30 | All | 60 | 0 | 8 | 0 | 52 | 26,570 / 3,622 |
| [Full-string grammar](fullmatch.csv) · d4ca2c4f | All | 60 | 10 | 31 | 0 | 19 | 26,570 / 4,455 |
| [Explicit transition instructions](transitions.csv) · 4b541022 | All | 60 | 11 | 17 | 0 | 32 | 28,970 / 6,257 |
| [Source key choices](keys.csv) · a2045dab | All | 60 | 15 | 16 | 7 | 22 | 29,270 / 5,286 |
| [Same source key receipts](keys.csv) | Targeted | 40 | 15 | 16 | 0 | 9 | 20,130 / 3,095 |
| [Affixes bound to consumers](linked.csv) · 0fe56176 | All | 60 | 20 | 15 | 0 | 25 | 26,270 / 3,259 |
| [Same consumer receipts](linked.csv) | Targeted | 40 | 20 | 14 | 0 | 6 | 18,130 / 1,895 |

Policy A requests the reading systematically. Policy B reuses exactly the requests marked `targeted` by the host, excluding the two constant-only requests. The revised fixtures mark the four observation cases as having an extracted chain. A private sentinel stands in for that extraction and never appears in the blind request. On this set B saves 20 calls and 9,504 native tokens. The skipped 20 opportunities provide no protection. A and B consumed 52.51 and 26.73 seconds of summed native request time on the last version, including any load cost on the retained calls. The subset is a replay estimate of cost. It does not simulate different cache histories or measure full planning latency.

| Final targeted subset | Calls | Discriminations | False blocks | Unusable | Native input / output |
|---|---:|---:|---:|---:|---:|
| Qwen 4 | 20 | 15 | 0 | 5 | 9,175 / 735 |
| Qwen 3.6 | 20 | 5 | 14 | 1 | 8,955 / 1,160 |

Qwen 4 distinguished the key, freshness and wrong-service cases five times each. Its five suffix readings were unusable. Qwen 3.6 distinguished all key mutations, blocked all valid suffix and wrong-service examples and lost the five freshness distinctions seen at d4ca2c4f. The revised reading attaches each transformation to its consumer. This removes out-of-range transition indices and improves pooled discrimination, with a substantial remaining risk of rejecting correct plans. The same grammar applies to all deployments. No control output supplies a planner expectation.

Numbering each word, whitespace group and punctuation mark cost **91–331 estimated input tokens** extra. Keeping one intact sentence page with ordinal citations cost **4–5**. This compares the prepared request with an otherwise identical plain-text source field, holding the schema fixed within each version. The key choices also cost schema tokens. The comparison does not imply a native tokenizer measurement of individual fields. Repeated rules still support exact ranges on the issued page. Source membership does not establish a role, service identity or freshness.

### Reproduce the comparison

At each ledger's code SHA, build the planning tests. Set `GNOUGO_READING_EXPERIMENT` to an empty private directory, then run the test below. This writes six private requests without dispatch. In an authorized local run only, use the same local probe client, installed digests and limits as the [reference](before.md). The development client uses non-streaming native chat. Unload before each model block, run Qwen 4 then Qwen 3.6, five passes each, alternating ascending and descending request filename order from ascending. Each request is a new single user message from `Prompt`, with `StructuredOutputSchema` as format, `MaxTokens` as the output allowance, context 32,768, temperature zero, seed 42 and thinking disabled. Journal each dispatch before sending it and reconcile the native completion before continuing. Save only the response content privately as `<case>.<q4|q36>.<1-5>.answer`. Rerun the same offline test to check each saved answer against its byte-identical issued request. The test rejects changed inputs. Count each terminal receipt once. Use the targeted column to compare policies.

```sh
dotnet test tests/GnOuGo.Flow.Planning.Tests -m:1 -warnaserror \
  --filter FullyQualifiedName~IndependentReadingTests --logger 'console;verbosity=detailed'
```

## Sizing irregular contributions

The [24 deterministic observations](irregular.csv) use generated nonuniform integer operands and a mixture of additions and subtractions. At a ceiling of eight, starting at four then six then eight needs 64 drafts for 500 elements. A fixed eight needs 63. With enough capacity, starting at the largest fitting offer gives the same draft count as fixed sizing.

| Tasks | Drafts at 8 | At 16 | At 32 | At 64 | Additional 32-row review pages |
|---:|---:|---:|---:|---:|---:|
| 20 | 3 | 2 | 1 | 1 | 1 |
| 100 | 13 | 7 | 4 | 2 | 4 |
| 500 | 63 | 32 | 16 | 8 | 16 |

Each run serialized the lists, applied their values, restored one checkpoint and finished without capacity errors. At 500 and a cap of eight, fixed and adaptive sizing took 0.1904 and 0.5297 ms respectively. The CSV records 100 ns ticks. These single observations include initialization noise, omit actual inference and exclude the calculated review pages. They demonstrate no speedup over fitting fixed batches. Separate tests shrink an offer after a length stop or admission failure and preserve the prior accepted prefix. The tested host still caps contributions at eight. The experimental ceilings only exercise the sizing function. A 160-element projection batch cannot stand in for the actual recorded review width of 32 or the matching-rule width of 64.

Use `FullyQualifiedName~ContributionWidthTests` in the detailed command above. The test introduced at 449f5315 emits one `IRREGULAR` line per row. The timing ledger retains its original observations.

## Retrospective input estimates

The [historical scan](refusals-history.csv) applies the frozen history in [the analyzer](../../../../scripts/analyze-local-ollama.py) to root-level Mac call ledgers with input refusals. Some ledgers overlap. Do not sum them. For each model, digest and effective context, compute the base by subtracting the schema estimate from the complete estimate. Round the maximum observed native input to base ratio upward to a whole percent. A separate calculation on the CSVs reproduced the fit.

| Deployment | Samples | Base range | Ceiling |
|---|---:|---:|---:|
| Qwen 4 | 3,104 | 837–7,156 | 88% |
| Qwen 3.6 | 2,998 | 834–6,127 | 85% |

Apply that percentage only in range, rounding up. Unknown identities, missing schemas and out-of-range bases retain the full estimate. For the padded sensitivity test use the smaller of the full estimate and the rounded-up projection times 9/8. Compare refusals to their own phase limits. The historical fit and padded alternative are observational. No rejected row has an observed provider input count.

| Business ledger | Refusals | Projected within phase | Qwen 4 portion | Qwen 3.6 portion |
|---|---:|---:|---:|---:|
| [nominalbiz](../mac-workflow-nominalbiz-calls.csv) | 17 | 9 | 8 | 1 |
| [checkedbiz](../mac-workflow-checkedbiz-calls.csv) | 18 | 10 | 10 | 0 |
| [spannedbiz](../mac-workflow-spannedbiz-calls.csv) | 18 | 9 | 9 | 0 |
| [matchedbiz](../mac-workflow-matchedbiz-calls.csv) | 18 | 8 | 8 | 0 |

Only the first ledger has 17 input refusals in this scan. Nine of those 17 used Qwen 4. The proposed 12/17 and 22 Qwen 4 requests across the two studies could not be reproduced. Multiple ledgers have 18 refusals. Only checkedbiz among these business ledgers yielded 10/18. These counts establish neither provider acceptance nor useful output.

To repeat the scan from the repository root, use the same Python environment as the local tests.

```python
import runpy

a = runpy.run_path("scripts/analyze-local-ollama.py")
e = a["EVIDENCE"]
fit = a["fit"](a["receipts"](e / f"mac-{name}.csv" for name in a["HISTORY"]))
for calls in sorted(e.glob("mac-*-calls.csv")):
    if not any(row.get("refusal") == "input" for row in a["read"](calls)):
        continue
    trials = calls.with_name(calls.name.replace("-calls.csv", ".csv"))
    for model, rows in a["groups"](a["receipts"]([trials]), "model").items():
        result = a["evaluate"](rows, fit)
        print(calls.stem, model, result["refused"], result["measured"],
              result["undercounts"], result["paddedUndercounts"])
```
