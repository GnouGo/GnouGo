# Local Ollama qualification on Apple Silicon

This page preserves the original baseline. The [read chain follow-up](mac-read-chains.md)
reports the subsequent two-tool trials and scoped corrections. The
[read key study](mac-read-keys.md) tests new catalogs, review failures
and the cost of a second correction. The
[frozen workflow qualification](mac-workflow-trials.md) measures
unfamiliar structured plans, targeted questions, paired repairs and
explicit recurrence expansion on both local deployments.

**Neither model qualifies for end-to-end GnOuGo planning on this configuration.**
All 44 baseline trials stopped before a plan was ready for final approval.
Neither model produced a deliverable. There were no approvals, workflow executions
or independent business verifications. No evidence supports switching the default
planner to either deployment.

The [trial table](mac-ollama.csv) records the cases, starting conditions,
diagnostics and measurements. Filter on `profile=off` for the 44 matched trials.
The [call table](mac-ollama-calls.csv) contains content-free physical request
measurements. The [native controls](mac-ollama-controls.csv) are separate.

## Baseline

The eight synthetic cases requested ordered sequences of 1, 5, 10, 20, 50,
100, 250 and 500 additions. Each model saw those cases and the same three
business prompts once cold and once warm. No trial is missing.

| Measured outcome | Qwen 4 | Qwen 3.6 |
| --- | ---: | ---: |
| Plans ready for approval | 0/22 | 0/22 |
| Accepted tasks at stop / public results delivered | 0 / 0 | 0 / 0 |
| Physical planning calls / execution calls | 118 / 0 | 115 / 0 |
| Corrections / rollbacks / evidence consultations | 74 / 0 / 26 | 69 / 0 / 27 |
| Planning time to stop across 22 trials | 569.335 s | 763.159 s |
| Median first token, all planning calls | 389.5 ms | 330 ms |
| Median first token of each trial, cold / warm | 4,571 / 57 ms | 4,038 / 71 ms |
| Calls with native usage | 118/118 | 114/115 |
| Observed input / generated tokens | 125,235 / 39,481 | 110,352 / 87,248 |
| Observed total tokens | 164,716 | ≥197,600 |
| Weighted reported prefill, tokens/s | 3,533.4 | 4,583.1 |
| Weighted generation, tokens/s | 85.0 | 135.1 |
| Independently valid JSON Schema responses / checked | 117/118 | 110/113 |
| Confirmed truncations / known finishes | 1/118 | 4/114 |
| Largest admitted complete request estimate | 7,957 | 7,993 |
| Largest prompt count reported by Ollama | 2,431 | 2,103 |
| Peak sampled Ollama RSS | 23.42 GiB | 22.74 GiB |
| Raw macOS pressure levels during planning | 1 | 1 |
| Peak system swap / largest within-trial increase | 3.19 / 0 MiB | 3.19 / 0 MiB |

Qwen 3.6 generated tokens faster but spent longer reaching a stop. Its rates
use just the calls with usage. One warm five-addition stream broke at the
client connection after 27.3 s. The relay blocked a subsequent request.
The Server recorded no retained completion. That attempt remains in the call
count with unknown usage, schema and finish. The independent validator also
returned no verdict on a truncated ten-addition response. No missing value
was treated as zero or as a success. The incomplete session was never resumed.

### Where work stopped

| Final diagnostic, one per trial | Qwen 4 | Qwen 3.6 |
| --- | ---: | ---: |
| Correction allowance exhausted | 10 | 13 |
| Input refused before dispatch | 10 | 2 |
| Output token limit | 1 | 4 |
| No progress after replanning | 1 | 1 |
| Empty intent | 0 | 1 |
| Request rejected following the interrupted stream | 0 | 1 |

All 233 admitted requests respected the 7,999-token ceiling. Twelve additional
requests were rejected before inference. Eleven exceeded 7,999. One DeckCraft
implementation request was 6,312 against a 6,000 phase limit. Even one addition
produced rejected Qwen 4 drafts estimated at 8,356 and 8,030. Of the nine
rejected drafts or replans with component measurements, the response schema
alone contributed 5,291 to 7,414 estimated tokens.

For all 232 calls with terminal usage, both token counts matched the Server
request measurements.

The most useful next experiments are to reduce the size of the draft grammar
while preserving legal bindings, and to test how exactly the model preserves
all verbatim source clauses including whitespace. Source coverage appeared
in the terminal diagnostics of 16 trials. Invalid proposal actions appeared
in 12. These counts include accompanying diagnostics. They can overlap with
the final stops above. Keep the estimator and limits fixed when comparing a
change. The observed token speeds provide no evidence that larger budgets
would solve semantic failures.

### Business planning

| Prompt | Qwen 4 cold / warm | Qwen 3.6 cold / warm |
| --- | --- | --- |
| Amazon.fr workbook | Input limit / correction limit | Correction limit / correction limit |
| Eight-slide French DeckCraft presentation | Navigation limit / correction limit | Correction limit / correction limit |
| Local SlimFaas PR review | Correction limit / input limit | Correction limit / output limit |

Across the six business trials per model, Qwen 4 made 28 calls, used 52,350
tokens and stopped after a cumulative 199.860 s. Qwen 3.6 made 27 calls,
used 63,232 tokens and stopped after 277.004 s. No execution time or satisfied
business obligations can be inferred from these measurements.

### Additional reasoning trials

Four fresh Qwen 4 trials repeated the one-addition case. They are outside
the 44-trial comparison.

| Profile on one addition | Calls | Generated tokens | Total time cold + warm | Corrections | Final stops |
| --- | ---: | ---: | ---: | ---: | --- |
| Baseline off | 10 | 1,662 | 31.122 s | 5 | Two input limits |
| Phased with navigation off | 10 | 2,271 | 37.450 s | 5 | Two input limits |
| Phased with low navigation | 13 | 23,263 | 309.942 s | 7 | Input limit, no progress |

With navigation off, both drafts were rejected before the first low call.
The low-navigation variant sent low on all 13 calls and reached selection
without a correction in the first phase. It still produced no approvable plan.
No planning call exercised high reasoning. These four observations cannot
establish an effective effort for final review.

## Test conditions

On 29 December 2026 the single local checkout used the planner from
`2dc877d2` and an opt-in benchmark entry point. The Mac had an Apple M5 Pro,
48 GiB of unified memory, .NET 11.0.100, Python 3.9.6 and Ollama 0.40.26.
The server listened on IPv4 loopback only. Its status endpoint reported cloud
disabled. Both models used the MLX GPU runner, a reported 100% GPU load
placement and a 32,768-token window. A single model and one generation ran
at a time. No fallback or paid model was configured.

| Tag | Installed digest |
| --- | --- |
| `qwen4:35b-a3b-nvfp4` | `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0` |
| `qwen3.6:35b` | `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba` |

### Native controls

Both deployments produced the expected integer in streaming and nonstreaming
mode, a closed nested object with local references and a nullable field, and a
two-link recursive structure. Both returned the expected synthetic tool name
and argument. No tool was invoked. Both returned `done_reason=length` when
deliberately restricted to a single output token. Native controls used
temperature zero. The first cold and warm seven-token answers took respectively
11,720 and 399 ms to first token on Qwen 4, and 2,813 and 43 ms on Qwen 3.6.
These are single observations. A cold start unloads the model and leaves the
operating system file cache intact.

Qwen 4 advertised false, off, low, high and xhigh with high as the default.
Each setting produced the expected answer. False and off produced no thinking
text, while each named active level produced thinking text. Qwen 3.6 advertised
false and true with true as the default. Both worked. Native xhigh support
does not establish that the GnOuGo adapter sends that named setting.
No live timeout or client cancellation was induced.

### Trial design and limits

Each case used the frozen natural request with the same relative workspace
substitution for both models. See the [reproduction commands](../../local-ollama-qualification.md).
The two hashes in the [trial table](mac-ollama.csv) bind each case to its
verification inputs and to the rendered request. Independent checks stayed
outside the prompt. Each trial used a new private Server home, databases,
tenant-scoped session and protected local operator path. Authentication and
antiforgery preceded the ordinary planning request. No prior campaign budget,
reservation, journal or provider setting was changed. The host emitted a local
ASP.NET Data Protection key storage warning. Per-trial key files and logs stay
in the private, ignored run directories (mode 0700). The exports contain no
key material, credentials or message contents.

The baseline used the same profile for both models with thinking disabled,
ordinary sampling defaults, strict limits, a 6,000-token navigation ceiling
and a 7,999-token overall input ceiling. Drafts could emit up to 8,192
tokens and reviews up to 2,048. The ordinary 64-call and 300-step ceilings
remained active. Even a perfectly faithful 500-step plan would exceed that
graph allowance. The experiment ran cold then warm for each case in model
batches, Qwen 4 first, because installation overlapped early trials. This
differs from alternating model order. The results are descriptive. Cache
reuse, thermal conditions, background downloads and stochastic choices can
affect the comparison.

Planning time includes host work from session creation through observation
of the waiting or terminal status. Model load is included. Startup of the
Server process and its login are excluded. Time to first token starts at relay
dispatch. Native throughputs divide summed counts by summed native durations,
including cached prompts. The prefill value does not measure uncached throughput.
The planner estimates the entire serialized request, including the response
grammar and envelope. Ollama counts tokens differently. The two quantities
are not interchangeable.

The trial table counts planner corrections from the durable replan counter,
rollbacks from accepted invalidations, and consultations from requests carrying
the evidence consultation signal. A schema check uses the complete returned
text and the exact native format with a separate Python validator. Every
physical attempt counts, including truncations. The per-trial memory estimate
is the peak summed server and runner RSS sampled roughly every 750 ms. It may
miss GPU allocations or double-count shared pages. System swap and raw macOS
pressure are recorded separately. The initial Qwen 4 native control briefly
sampled pressure level 2.

### Scope of the evidence

Amazon and the local SlimFaas review exposed filtered discovery metadata.
The presentation trial had no qualified DeckCraft binary on this machine.
No substitute presentation tool was used. The business prompts describe
inputs for execution. The tests did not scrape Amazon, check out a review
repository, execute generated code or create deliverables. The harness stops
at review or an earlier stop. A successful end-to-end trial still requires
artifact-bound approval and independent verification of the resulting work.
A blank execution time or satisfied-obligation count means unobserved.

Two setup attempts are excluded from the comparison. The first refused a
non-isolated configuration before dispatch. The second used four local
calls and stopped at a missing MCP server. The corrected harness uses the
benchmark's read-only discovery path and local host lookup. Early export
versions omitted component sizes for the first two Qwen 4 addition trials.
The measured complete request estimates and rejection reasons remain available.

## Regression checks

The Release benchmark build completed with zero warnings and zero errors.
The full Agent.Server suite passed 3,099 tests and skipped three. Its isolated
clarification browser test passed separately with the staged Playwright module.
The two opt-in Copilot SDK tests remained disabled. AI.Core passed 425 tests.
The offline planner qualification script passed 16 tests and the local harness
passed eight more. The exports were checked for consistent trial keys, call
counts, admission maxima and schema verdict counts. These checks cover
measurement and runtime behavior. They do not change the live planning result.
