# Local comparison protocol

[Results](README.md) · [Procedure](../../../../local-ollama-qualification.md) · [Planner](../../../../incremental-taskplan-construction.md)

## Frozen conditions

The starting branch matched `d445ed0e83de92a6050e23d89b51bf0d7b28c0c5`. The reference commit changed only the benchmark, its tests and local scripts. Both revisions have the same `src` tree, `a8cffbe52cf148753bdbf3b296a71986c030a42f`. The following four builds have separate session stores, exported receipts and complete SHA sidecars.

| Export prefix | Measured code | .NET passed / skipped | Why this series exists |
| --- | --- | ---: | --- |
| before | [2219344a](https://github.com/GnouGo/GnouGo/commit/2219344ad0f4264420b14cfdf6099ee8bc1e3949) | 11,466 / 16 | Fresh baseline on all 40 conditions before production edits |
| after | [ecce56a5](https://github.com/GnouGo/GnouGo/commit/ecce56a57ffec5ba89e92a08904fb677b7bcc9fc) | 11,498 / 16 | First candidate retained in full after public regressions |
| final | [fbbd9cef](https://github.com/GnouGo/GnouGo/commit/fbbd9ceffeeb5c9d2a2e321be079e6fc4b8462d3) | 11,507 / 16 | Second candidate retained after excessive detailed indexing |
| delivery | [c340e356](https://github.com/GnouGo/GnouGo/commit/c340e356f3eee0c69e683ddc0703be9d3d4ad4ce) | 11,512 / 16 | Published engine, measured on the entire matrix |

The prefixes are the original private run labels. The primary comparison is **before → delivery**. The batch named `final` was subsequently superseded. No score combines attempts from different code revisions.

Both manifests were regenerated for each build. SHA-256 of the generic manifest was `7100feca20ecd97efeb6125b4bdb029ab7882a4aaac7fbb73b6123775415e2bd` and the standard manifest was `5bba2e077dd5fd00c962d78c683c355702fccd87ee1810555b9a34274bf21824`. The six new bilingual requests and oracles in `LocalSealedWorkflows.json` were frozen with digest `1eb7f6ac9bf664fd4d78837f13aa7b967f94899b874148a607e887e65e4fef9c`. The three rows in `LocalIrregular.json` have file digest `7a1418f63fec18372bbbb35826a75050944c6a2cc85baa4a71c46b8db179e7a0`. Catalogs, permitted capabilities and oracles stayed fixed.

The author of the holdouts also worked on the implementation. The fixture text, control structure and feasible witnesses were known. Results, model output, diagnostics and console logs for all four sealed batches were withheld from development. During the runs, monitoring was limited to progress and transport integrity, including reconciling one interrupted response in the sealed group. This is a prospective holdout with an independence limitation. It is now public and should be treated as regression data.

## Reproduction

The Mac ran SDK 11.0.100, Python 3.9.6 with jsonschema 4.23.0, Ollama 0.40.26 and MLX 0.32.5-108-g30cf178 on GPU. The two installed deployments were `qwen4:35b-a3b-nvfp4` (`3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0`) and `qwen3.6:35b` (`0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba`). Both native probes used `--off-only`, seven calls per model including a deliberate output limit. The benchmark host retained its 12-minute HTTP timeout and the native client its 300-second timeout. The loopback server on 127.0.0.1 port 11434 had cloud access disabled, one slot, one resident model and a 32,768-token context. There was no remote provider, cloud fallback, external review, new model download or business execution.

For each revision run the following in the same main checkout with the documented local environment. The two Python commands use the qualification environment. Both Release builds had zero warnings and errors, all 33 .NET test suites had zero failures, and the Python suites passed 24 and 35 tests. The offline fixture output matched byte for byte with 11 compiled structured witnesses including four new feasible cases.

```sh
dotnet build GnOuGo.Agent.sln -c Release -m:1 -warnaserror
dotnet build tests/GnOuGo.Agent.Planning.Benchmark -c Release -m:1 -warnaserror
dotnet tests/GnOuGo.Agent.Planning.Benchmark/bin/Release/net11.0/GnOuGo.Agent.Planning.Benchmark.dll --check-local-workflow-fixtures
python3 scripts/test-planner-qualification.py
python3 scripts/test-local-ollama.py
dotnet test GnOuGo.Agent.sln -m:1 -warnaserror
```

Generate each manifest with `scripts/prepare-local-ollama.py` and repeat with `--generic`. Save `git rev-parse HEAD` in a sibling `.sha` for every fresh batch. Keep probe receipts in the private campaign root. Run `scripts/run-local-ollama.py` with `--stable --cold-only --inspect` and the following selectors. Model order alternates in manifest order. The driver unloads before each trial, fixes seed 42, temperature 0 and thinking off, creates a fresh session and repeats five times. A fixed seed does not guarantee identical outputs. Hashes of the benchmark's GnOuGo libraries were checked throughout each campaign.

| Batch | Additional flags | Cases | Sessions |
| --- | --- | --- | ---: |
| field | `--generic` | field-birch, field-pine, field-oak, field-quartz, field-jade, field-coral, field-cove, field-topaz, field-plum, field-elm, field-indigo, field-lilac, field-umber | 130 |
| regression | `--generic` | relay-amber, relay-cedar, relay-slate, chain-dune, chain-maple, chain-opal, key-willow, key-flint, key-fern | 90 |
| business | none | amazon, deckcraft, code-local | 30 |
| small | `--verify` | sum-5 | 10 |
| expanded | `--expanded --verify` | sum-500 | 10 |
| reserved | `--generic` | vault-sand, vault-mist, vault-reed, vault-ice | 40 |
| irregular | `--expanded --verify` | irregular-20, irregular-100, irregular-500 | 30 |
| sealed | `--generic` | seal-pumice, seal-marble, seal-shale, seal-granite, seal-chalk, seal-gneiss | 60 |

Ordinary sessions retain 64 calls and 300 nodes. Only the four expanded fixtures use 512 calls and 5,000 nodes. The independent C# approver pins the arithmetic request, validates the exact operation, operand, input edge, graph, artifact and caller result, then rechecks approval before isolated execution. Python checks the operation list, dependency sequence, all intermediate integer values and total. An algebraically equivalent change to a prescribed operator fails. No approval extends to an arbitrary input.

Score each batch with `scripts/prepare-local-ollama.py --records`, then export via `scripts/report-local-ollama.py` with `--measured --inspection-counts`. Use the generic flag where shown for both commands. Run `scripts/analyze-local-ollama.py --matched` for each corresponding pair of trial CSVs. All three comparisons use `before` as the left side. Preserve all failed trials. A refusal has no provider usage. Never repeat a request with unresolved delivery.

## Reading the evidence

Each trial file has a sibling ending in `-calls.csv`. Join on batch, case, model, start and repetition. Full SHA and digest are on the trial. A physical model call is a request confirmed sent to the server. In these series each admitted row has a matching dispatch, including the two [interrupted responses](costs.md#receipt-audit). Only the subset with native usage contributes to `reportedCalls` and native token totals. Prepared and refused rows cost zero calls. All cycles include failed trials in costs per success. A zero denominator leaves that field blank. Native input, output and generation counters come from Ollama. Host estimates include schema and envelope. Median, nearest-rank P95 and maximum for requests and trials are separate. Planning and execution times use milliseconds. A missing execution time is unobserved. Peak process RSS and machine-wide swap are bytes. Memory peaks are sampled, and system swap cannot be attributed exclusively to the planner.

* A generic positive requires the independently checked compiled artifact. A question case requires the specified clarification. A business endpoint measures compilation alone. Arithmetic requires approval, execution and independent trace verification.
* `structuralMatch` compares a retained candidate or plan to the structural oracle. `blockedMatches` counts uncompiled structural matches. These are potential false blocks. They do not prove all required reviews or runtime semantics would pass. `falseAccepted` in the summary counts a compiled structural mismatch or compilation on a question case. Arithmetic mismatches denied test approval are reported separately from unsafe approvals. Business correctness and clarification necessity are unscored.
* `necessaryQuestions` counts expected question opportunities. `correctQuestions` counts oracle matches. `unnecessaryQuestions` counts requests for input on feasible controls. A wrong question on an ambiguous case is a failed clarification. `effectiveCorrections` counts applied edits or corrected indexing. A replan without an accepted edit is a separate count. `successfulAfterEdit` measures an eventual pass following a change. These counters do not establish that an edit caused success.
* `components.csv` applies the final content-free component classifier to all dispatched prompts offline. It retains each actual schema and envelope size and reconciles every complete serialized byte count. The three candidate breakdowns also match the live component counts. Individual estimates round separately and assign 256 overhead tokens to the envelope. They need not sum to the request estimate. Refusals retain their original breakdown in the call ledger. No prompt, response, session ID or private artifact is exported.
