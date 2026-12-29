# Local Ollama qualification on Apple Silicon

## Current evidence

The Mac used for offline validation has an arm64 M5 Pro, 48 GiB of unified memory,
.NET 11.0.100 and the Ollama 0.40.26 CLI. The installed distribution includes
Metal/MLX libraries. No server, model pull, generation, live browser session or
business campaign is part of the validation. The active backend, memory fit,
latency, available thinking values and schema fidelity of both model builds remain
unknown. Local pricing needs an explicit declaration under the existing budget rules.

The native client writes a complete schema to `format`, keeps temperature and
positive context/output limits under `options`, and requires a complete native
response. A complete delivery and a schema-valid result are separate observations.
The adapter reports output exhaustion even when the last text parses. The planner
checks the issued schema locally. Error bodies, cancellation, incomplete streams
and uncertain HTTP receipts must go through the existing journal. Changed payloads
cannot claim the old request's receipt. Do not retry an uncertain dispatch.

[Ollama structured outputs](https://docs.ollama.com/capabilities/structured-outputs)
describe the native schema field. [Ollama thinking](https://docs.ollama.com/capabilities/thinking)
describes the differences between toggles and supported levels. These API documents
cannot establish support in a specific Metal or MLX backend.

## Prepare without dispatch

Run from the repository root.

```sh
mkdir -p artifacts/local-planner
python3 scripts/prepare-local-ollama.py > artifacts/local-planner/ollama-manifest.json
python3 scripts/test-planner-qualification.py
```

The manifest uses the existing natural requests, source digests and independent
checks from the convergence benchmark. It pairs `qwen4:35b-a3b-nvfp4` and
`qwen3.6:35b` in alternating order with a cold and a warm trial for each.

- Review the pinned SlimFaas PR using only the supplied local evidence. Verify changed lines and coverage independently.
- For the Amazon.fr workbook, preserve the observed listing order and verify the actual opened workbook against independent acquisition evidence.
- For the presentation use DeckCraft exclusively. Verify both reopened presentations, slide contents, editability and revision.
- The eight synthetic cases need only local integer operations. Check every ordered partial sum, count and final public output. A model that collapses the sequence to a single expression fails the trace check.

The file is an offline preparation artifact. It is not a runnable application
configuration. Keep the case manifest and template hashes with the results.
Use a fresh workspace for each trial, identical fixtures, model digest, runtime
version, backend, sampling parameters, execution limits and tool grants across
repeats of the same model. Keep the independent checks out of the model prompt.
Record changed live observations separately from matched snapshots. A large
fixture needs explicitly authorized capacity above the ordinary 64 calls or
300 steps. An admission refusal is an outcome. Do not change production budgets.

## After separate authorization for local model use

1. For a manually started local server use `scripts/serve-local-ollama.sh`.
   It binds to `127.0.0.1:11434`, disables cloud, sets one parallel request and
   one loaded model, and requests a 32,768-token window. It does not install a
   service. Do not run a second daemon on the same socket. Leave fallback unset.
2. After authorized model installation, record the digest from `/api/tags`, the
   local `/api/show` response including thinking values, and the actual context
   and processor from `/api/ps` or `ollama ps` under load. Inspect backend
   diagnostics for MLX versus another Metal implementation. Measure peak pressure
   and swap before claiming the model fits. Never infer usable context from a tag.
3. Probe each backend in isolation using exact structured schemas, including
   recursive references, required nullable fields, arrays, nested objects,
   enums, closed objects and alternatives. Verify independent local validation,
   tool support, cancellation, output length, timeouts, streaming and usage.
   Compare the effective context with the full prompt plus output reservation.
   Test Boolean and named thinking only as exposed by the deployment.
4. Use `/llm add` for an Ollama provider with URL `http://127.0.0.1:11434`
   and no authentication. Check `/llm list` and `/llm models ollama`. Choose
   the exact tag with `/llm default`. The configuration flow stores the choice
   in the runtime store and KeyVault. It must not be used to bypass incomplete
   metadata. Set verified values via the provider metadata flow or exact
   `LLMOptions.ModelOverrides` entries keyed by `ollama/<full tag>`. Preserve
   the colon in the tag when loading metadata. The manifest's null placeholders
   are deliberately incomplete. Set context, input and output maxima, supported
   capabilities, pricing and currency only with deployment evidence. A zero
   charge represents a verified zero marginal provider fee and excludes hardware
   and electricity. Retain all financial admission and approval checks.
5. The proposed `TypedWorkflowPlanning.PhasePolicy` uses `none` for navigation
   and discovery, `low` for drafts and local review, and optional
   `ReplanReasoning` and `GlobalReviewReasoning` of `high`. Omit either override
   to inherit the ordinary draft or review policy. Only verified named levels
   are sent as strings. Boolean-only backends cannot distinguish low from high.
   Use compatible efforts and output limits before capture. Check the end-to-end
   correction rate as well as raw throughput. The plan cap is 7,999 estimated
   input tokens and remains independent of the model window and output allowance.
6. Start a new planning session after selecting a model. Existing captures retain
   their model and policy. Unspecified `llm.call` steps follow the runtime default,
   explicit models remain explicit, and deterministic steps run directly. Run
   simple calls with a supported low/off setting. Check the whole workflow for
   explicit remote providers before a local-only trial. Decline incompatible
   trials without silently substituting a provider. Require real business review,
   approval and independent verification for a success.

## Score local evidence

For each trial run `python3 scripts/sample-ollama-macos.py --seconds 3600`
in a separate terminal and redirect its JSON lines to a run-specific local
file. Stop with Ctrl-C at the end of the trial. The final row contains peak
sampled RSS, the raw pressure levels seen and peak system swap usage. The sampler
reads process names and system counters without opening a network connection.
Absence of a server yields null RSS. Summed process RSS can double count shared
pages or miss GPU allocations. Keep the system counters and spot-check Instruments.

Use one JSON object per line for the separate scenario records. Each record copies `case`, `caseHash`, `model`
and `start` from the exact manifest run. Preserve failed attempts. Include the
following fields from the actual run and verifier.

| Fields | Source |
| --- | --- |
| `planGenerated`, `approved`, `executed`, `independentlyVerified` | Explicit Boolean outcomes from distinct lifecycle and verifier events |
| `obligationsSatisfied`, `publicResults`, `tasks`, `corrections`, `rollbacks`, `consultations` | Final plan and durable trace |
| `planningMs`, `executionMs` | Elapsed stage times from monotonic timestamps |
| `peakMemoryBytes`, `memoryPressure`, `swapPeakBytes` | Sample the server and runners, macOS Activity Monitor or Instruments, and `sysctl vm.swapusage` throughout. Record baseline and interval separately. Shared GPU memory can overlap process RSS. |
| `trace`, `total` | Synthetic execution's observed ordered integer results and public integer |
| `calls` | One entry per physical attempt in the two stages, including incomplete responses |

Each call has `stage` equal to `planning` or `execution`. Copy native
`prompt_eval_count`, `prompt_eval_duration`, `eval_count` and `eval_duration`
from the terminal response, in tokens and nanoseconds. Record `firstTokenMs`
at the first nonempty generated token, including thinking, when observable.
Record `schemaValid` from the independent validator, null when no check was
possible, and `truncated` from the terminal status. Leave unavailable counters
null. Separate retry attempts from receipt recovery. Export only these counters
and verified outcomes, never secrets, raw prompts or protected journal payloads.

```sh
python3 scripts/prepare-local-ollama.py --records artifacts/local-planner/observations.jsonl
```

The scorer reports paired identities, missing runs, measured call counts,
median time to first token, sample counts, schema pass fraction and weighted
tokens per second. Missing native usage leaves the aggregate unknown. The
scorer consumes exported evidence. It does not run models or implement the business verifiers. Preserve independent verifier reports and
compare failures, corrections and total elapsed cost across all runs.
