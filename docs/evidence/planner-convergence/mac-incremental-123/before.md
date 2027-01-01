# PR 123 · Mac planning reference

**Before optimization**, Qwen 4 and Qwen 3.6 verified nine of ten 500-task executions. Each success cost ten physical calls. The planner also compiled fourteen incorrect workflows and no business plans. Neither deployment qualifies.

The Release benchmark at `47021111f9b283f8d882dc39f5310e515f0d8cf0` preserves the production tree `1e3a64c9240e3982e2a7564d569722af384a514c` from PR head `e338e35eddfd6264a0dcc1cd0806283616b5a93b`. The latter changed documentation since `a3fbfc41`. All 270 public sessions and the 40 sealed sessions ran before any production edits. The sealed batch was exported privately. Its outcomes and resource counts stay out of this interim report until candidate freeze.

## Observations

| Family | Qwen 4 | Qwen 3.6 | Calls | Host input refusals | Truncated | Estimated P95 / max |
|---|---:|---:|---:|---:|---:|---:|
| [13 workflow cases](before-field.csv) · [calls](before-field-calls.csv) | 0/65 | 20/65 | 878 | 52 | 7 | 7,600 / 7,995 |
| [9 regressions](before-regression.csv) · [calls](before-regression-calls.csv) | 39/45 | 38/45 | 571 | 2 | 0 | 4,468 / 7,997 |
| [Business compilation](before-business.csv) · [calls](before-business-calls.csv) | 0/15 | 0/15 | 206 | 16 | 3 | 7,456 / 7,973 |
| [5 additions](before-small.csv) · [calls](before-small-calls.csv) | 5/5 | 5/5 | 30 | 0 | 0 | 2,870 / 2,870 |
| [500 additions](before-expanded.csv) · [calls](before-expanded-calls.csv) | 5/5 | 4/5 | 95 | 0 | 0 | 5,020 / 5,756 |

The [per-model and case summary](before-summary.csv) identifies each endpoint. Success requires an independent plan match for realizable workflow and regression cases, the prescribed suspended question for ambiguity, or verified execution for arithmetic. Compilation is the only measured positive endpoint for business prompts. There were no approved or executed tools or business workflows. The original structural comparisons remain conservative about different but equivalent expressions.

* The seven read-chain conditions passed 20/70. All five Qwen 3.6 repetitions of birch, pine, oak and cove passed. Birch, pine and oak use the same wording under three catalogs. The fourteen incorrect Qwen 4 compilations all included an entity label in the key. An exact substring can still be the wrong identifier.
* The four structured conditions produced no compilations in 40 trials. Neither clarification matched in 20 attempts. The nine regressions had no incorrect compilation.
* Amazon stopped with invalid step inputs, unavailable contracts or a repeated strategy. DeckCraft hit scope, dependency, draft, evidence and request limits. SlimFaaS had five Qwen 3.6 contract stops. Four business sessions requested clarification. The first observed diagnostic and model-call count are in the trial ledger. Sampling at 350 ms can miss a transient diagnostic. Empty entries are unobserved. Terminal diagnostics are separate. The presentation case lacks a qualified local tool.
* On 500 additions, physical calls in repetition order were **10, 10, 10, 10, 10** for Qwen 4 and **5, 10, 10, 10, 10** for Qwen 3.6. Each success used one intent request, one draft and eight global pages. On the first Qwen 3.6 run the second page confused predecessor references with operands. A replan failed to progress. That run had no approval or execution. All 4,500 observed intermediate values and nine final results of 125,250 matched independently. Including failure, calls per verified run were 10 and 11.25 respectively. The [80-call study](../mac-workflow-trials.md) used an older binary.

All 1,780 public dispatches matched terminal receipts. Native usage was 2,548,777 input and 278,547 output tokens. Complete input estimates had median 3,851, nearest-rank P95 7,383 and maximum 7,997. The relay body maximum was 7,388 using the same byte formula. There were no relay refusals. The 70 host refusals included 40 drafts, 25 replans, four implementation requests and one discovery request. Rejected estimates have no native usage. Total external inference cost was **€0**, excluding hardware and electricity.

## Reproduction

Use the [local procedure](../../../local-ollama-qualification.md) on the pinned checkout. The SDK was 11.0.100, Python 3.9.6 with jsonschema 4.23.0, Ollama 0.40.26, MLX 0.32.5-108-g30cf178 on GPU. Each native probe used `--off-only`. Both installed digests in the ledgers showed full GPU placement, 32,768 effective context, no thinking output and the expected deliberate one-token length stop. The daemon used only IPv4 loopback on port 11434, cloud disabled, one request and one loaded model. No fallback or external judge was configured.

The generic and ordinary preparation outputs had SHA-256 `5a9037d828e7df487c19d5408159ac373433cb98e981f14b50a93bc9937dedd5` and `ba7066f0dab3094d3522b10f139be36bccdcf1060f3ef87d14869c02db599a01`. The existing workflow file retained `fe119f66dc06983b4e16d1cd3e7f274aa21e30d586ae8a889658afda5477c5e1`. The new independent bilingual fixture file has `ffac73fd74d037a6a86ce4453fbbb38a0a2d103acb40d3c0ad9f1eb8dc447228`. Three structured controls compiled offline. One case requires clarification. Mock reads and writes throw on invocation. Only the original text and metadata are available to planning. Independent checks run outside model requests.

Use a fresh private directory and SHA sidecar for each family. Run the existing driver with `--stable --cold-only --inspect` and the following arguments in order. The manifest determines alternating deployment order within each of five repetitions. Every trial starts a fresh protected host with seed 42, temperature zero and reasoning disabled. The ordinary limits were 64 calls and 300 nodes. Only the last arithmetic condition used 512 and 5,000.

```text
--generic --cases field-birch field-pine field-oak field-quartz field-jade field-coral field-cove field-topaz field-plum field-elm field-indigo field-lilac field-umber
--generic --cases relay-amber relay-cedar relay-slate chain-dune chain-maple chain-opal key-willow key-flint key-fern
--cases amazon deckcraft code-local
--verify --cases sum-5
--expanded --verify --cases sum-500
--generic --cases vault-sand vault-mist vault-reed vault-ice
```

Export each family separately with `report-local-ollama.py --measured --inspection-counts` and the same generic flag. The calls ledgers also contain unsent preparations and refusals. Count only admitted rows as physical dispatches. Join on batch, case, model, cold start and repetition. Durations ending in Ns are nanoseconds. The components map records serialized bytes and estimated tokens. Native counts apply only to whole completed calls. The replan count without an accepted edit is a per-call indicator, not an assessment of eventual correctness. Private inspections, receipts and binaries are excluded.
