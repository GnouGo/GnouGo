# Offline qualification on Apple Silicon · 29 December 2026

## Scope and reproducibility

Baseline **3ef6bd7f** is the checked PR #123 tip. This run used one main checkout,
an Apple M5 Pro, 48 GiB of unified memory, arm64 .NET 11.0.100, Release builds,
Python 3.9.6, Node 24.24 and pnpm 10.14. A vulnerability advisory for YamlDotNet
18.1.0 blocked the initial warnings-as-errors build. The baseline tests ran
before updating direct references to 18.1.2. The baseline planning suite passed
4,029 cases. The original 82-case TRX was retained in ignored local artifacts.
The desktop migration preserved the checkout, Git index and all source changes.
Tests started under a path that disappeared are excluded and were rerun locally.

```sh
python3 scripts/test-planner-qualification.py
dotnet build tests/GnOuGo.Agent.Planning.Benchmark/GnOuGo.Agent.Planning.Benchmark.csproj -c Release -m:1 -warnaserror -p:SkipClientBuild=true
dotnet test tests/GnOuGo.Flow.Planning.Tests -c Release -m:1 -warnaserror
python3 scripts/measure-incremental-planner.py scale
python3 scripts/measure-incremental-planner.py scale --summarize --baseline artifacts/mac/base.trx
```

The last command needs the retained baseline TRX and uses the new
`artifacts/local-planner/scale.trx`. Pairing uses full test identities and
requires every baseline case. The scorer reports missing measurements, failures
and additional cases separately. The emitted `scale.json` contains per-phase and
per-case distributions and the qualification rows. It contains no prompts from
a live model. The procedures never require a second checkout.

## Paired observations

| Measurement | Original | Revised |
| --- | ---: | ---: |
| Shared cases | 82 | 82 |
| Scripted planning calls | 1,631 | 1,631 |
| Serialized request bytes | 27,324,859 | 26,952,965 |
| Mean estimated input | 5,840.9 | 5,764.9 |
| Median estimated input | 5,962 | 5,848 |
| Nearest-rank p95 | 7,523 | 7,382 |
| Maximum estimated input | 9,823 | 7,863 |
| Total estimated input | 9,526,514 | 9,402,523 |
| Estimated response tokens | 753,989 | 753,726 |
| Recorded pre-dispatch refusals in resource rows | 0 | 0 |
| CPU seconds summed over 53 instrumented rows | 128.921 | 126.237 |
| Cumulative allocated GB over those rows | 189.726 | 175.608 |

The paired input reduction was 123,991 estimated tokens (1.30%). The strict
500-task chain increased from 345,345 to 345,481 with 67 calls in both runs.
Its forced-recovery allocations fell from 8.012 to 6.992 GB. With in-memory
checkpoints they fell from 6.906 to 5.886 GB. This is a single pair of runs.
JIT, collection, concurrent test activity and OS scheduling affect CPU and
allocation measurements. No price, energy use or real model throughput follows
from this experiment.

## Current run

All 104 scale tests passed, including 22 additional cases. The 2,202 measured
requests used 12,946,954 estimated input and 1,104,369 estimated response tokens.
The largest complete request used 23,222 bytes (7,997 estimated tokens). The
7,999 ceiling applies by default in diagnostic mode too. Tests inject exactly
23,226, 23,229, 23,230 and 23,233 bytes across ordinary, strict, advisory
and diagnostic policies. The first two fit and the others stop before dispatch.
These are GnOuGo envelopes, independent of provider-native encoding and actual
tokenization.

| Phase | Calls | Maximum estimated input |
| --- | ---: | ---: |
| Intent | 6 | 3,288 |
| Business selection | 69 | 3,369 |
| Implementation | 12 | 4,412 |
| Discovery | 7 | 4,915 |
| Draft | 1,674 | 7,863 |
| Local review | 70 | 7,050 |
| Global review including final composition | 344 | 7,997 |
| Replan | 20 | 7,306 |

Two calls were classified as administrative evidence consultations. The other
2,200 include decisions, contributions and reviews. This is a structural proxy
for useful work. It does not rate business judgment. The earlier capture used
a narrower administrative classification. The 68 chains instrumented for
progress recorded 137 skipped inspection events and zero flagged repeat
attempts. Those events are a partial count of automatic transitions. The
scripted corpus contains 20 recorded repairs. It cannot establish how often a
real model will request another page, reselect a step or make a mistake.

### Ordinary chains with recovery

All rows start at an existing responsibility with one inspected operation in a
20-entry catalog. They include actual construction, global review, explicit
approval, compilation and deterministic execution with checked results. Timing
and allocation counters cover the planning loop up to final review. The output
check runs afterward. CPU time is process time, GB means cumulative decimal
gigabytes allocated and p95 uses nearest rank. The review column is the highest
input over all global review calls. Fixture graph and call capacities were raised
for long chains. The application defaults are unchanged.

| Tasks | Calls | Mean | Median | p95 | Max | Review max | Total input | CPU s | GB allocated | Repairs | Refusals | Verified |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 1 | 2 | 4881 | 4881 | 6807 | 6807 | 2955 | 9762 | 0.088 | 0.061 | 0 | 0 | yes |
| 5 | 2 | 5393 | 5393 | 6807 | 6807 | 3979 | 10786 | 0.043 | 0.040 | 0 | 0 | yes |
| 10 | 3 | 5136.3 | 4859 | 6809 | 6809 | 3741 | 15409 | 0.098 | 0.058 | 0 | 0 | yes |
| 20 | 4 | 5143.2 | 4871.5 | 6809 | 6809 | 4021 | 20573 | 0.073 | 0.082 | 0 | 0 | yes |
| 50 | 8 | 5106.8 | 4920 | 6809 | 6809 | 4461 | 40854 | 0.167 | 0.202 | 0 | 0 | yes |
| 100 | 14 | 5172.4 | 5064 | 6810 | 6810 | 5618 | 72414 | 0.645 | 0.475 | 0 | 0 | yes |
| 250 | 34 | 5182.3 | 5069 | 6810 | 7256 | 7256 | 176198 | 1.497 | 2.051 | 0 | 0 | yes |
| 500 | 67 | 5163.3 | 5069 | 6810 | 7256 | 7256 | 345941 | 5.241 | 6.990 | 0 | 0 | yes |

All eight sizes also passed under strict and diagnostic policies. The ordinary
500-task case took 63 draft calls and four global reviews. The ordinary capacity
of 64 calls and 300 graph steps cannot cover that case.

### 500-task variants with verified execution

| Variant | Calls | Total input | Review max | Corrected task indices | Reused prefix spans |
| --- | ---: | ---: | ---: | --- | ---: |
| Strict chain | 67 | 345481 | 7256 | none | — |
| Diagnostic chain | 67 | 344951 | 7431 | none | — |
| Fresh discovery, one operation | 72 | 364210 | 7367 | none | — |
| 500 distinct operations with prepared catalog | 175 | 1208907 | 6672 | none | — |
| 50 independent business blocks | 202 | 940562 | 6861 | none | — |
| First repair | 69 | 504664 | 7560 | 0 | 0 |
| Middle repair | 69 | 504338 | 7560 | 250 | 1 |
| Final repair | 69 | 499732 | 6917 | 499 | 3 |
| Three successive repairs | 74 | 541224 | 7997 | 0, 250, 499 | 0 |

The fresh run includes intent, selection, implementation and discovery. All model
decisions are scripted. The coordinator checks actual receipt coverage and the
approval hash. The negative control removes an accepted review span and verifies
that approval fails. Unchanged flat prefixes can be reused after a repair.
A changed dependency, evidence or contract invalidates the corresponding proof.
Complex controls and non-contiguous independent spans can still cause wider
review. The implementation does not guarantee a globally minimal recheck.

### Projection boundaries and retained history

The qualification table contains 75 verified execution cases. The other tests
include focused recovery and presentation checks. In particular, the 500-task
probes with 50 obligations, 50 public outputs or 50 constraints measured maxima
of 7,283, 6,144 and 7,220 respectively. The 100-group nested projection measured
4,522. These are projection checks. Separate compiler and execution fixtures
exercise nested controls, cleanup, cross-block dependencies, branches and
pending requests. No single recorded scenario combines all stress dimensions.

The six original campaign logs were absent on this Mac. The 264 identities,
6,564,822 estimated tokens, 19,491,434 bytes and the 10,250-token retained-result
example are historical references only. No historical regeneration, simulated
additional reads, paired replay, financial adjustment or journal edits occurred.
The [local comparison manifest](../../local-ollama-qualification.md) is prepared
for a future authorized run. No model was downloaded or invoked.

## Engineering assessment

One incremental coordinator, compiler and execution engine remain. Presentation
and admission share a ceiling. The per-request advisory bypass was removed.
The planner reuses measured byte counts and immutable serialization defaults,
avoids constructing duplicate progress nodes, and shares exact contracts,
unchanged repair values and retained evidence through explicit references.
The final review binds all windows, including obligations and supporting values
outside the current span. A new finding cannot retroactively change the
supporting declarations used to verify an earlier receipt.

The packing logic grew. Under pressure it can narrow the available grammar,
require another decision or reject an indivisible input. Allocation growth and
the model's ability to reason from compact evidence still need investigation.
The synthetic call count is stable on the shared set. There is no demonstrated
reduction in real model calls.

## Validation

The table counts each test identity once. The measurement run and targeted
reruns overlap the suites. The initial server run on the restored path passed
3,081, failed 15 and skipped three. Eleven browser cases needed built UI assets.
The other four rejected macOS's linked `/var` temporary directory. Rebuilding the
UI and using the physical temporary path resolved all 15. Supplying the staged
Playwright module also enabled the isolated clarification smoke. The combined macOS rerun passed all 42 targeted cases. Every failed
identity was matched to its passing rerun. The server total combines these
runs. A subsequent targeted pass also checked 594 provider, policy, budget,
lifecycle and HTTP journal tests after the final phase configuration changes.

| Suite | Passed | Outstanding failures | Skipped |
| --- | ---: | ---: | ---: |
| Flow.Planning | 4058 | 0 | 0 |
| Agent.Server | 3097 | 0 | 2 |
| AI.Core | 425 | 0 | 0 |
| Flow.Integrations | 134 | 0 | 1 |
| Flow.Persistence | 44 | 0 | 0 |
| Flow | 1586 | 0 | 0 |
| Files.Server | 12 | 0 | 0 |
| KeyVault.Core | 25 | 0 | 0 |
| Browser.Mcp structured-output subset | 16 | 0 | 0 |
| Python qualification | 16 | 0 | 0 |
| Total | 9413 | 0 | 3 |

The two Copilot SDK opt-in cases and the external, patched DeckCraft CLI
roundtrip were unavailable. No live or paid suite was run. See the
[DeckCraft prerequisites](../../deckcraft-and-vision.md) for the separate
distribution toolchain. The server test can be reproduced with
`scripts/test-planner-host-macos.sh` after the frozen pnpm install. It
canonicalizes the temporary directory without relaxing path checks, builds the
Vite UI and points to the staged Playwright module. It accepts a VSTest filter.

The benchmark Release build passed with zero warnings and errors. The affected
planning, core, integration, persistence and files packages packed successfully.
The osx-arm64 Native AOT planner smoke passed, including exact recovery,
approval, deterministic execution, typed mappings and stdio transport.
The published, trimmed self-contained Agent.Server persistence smoke also
passed with the client and bundled tools excluded. Its strict publish attempt
identified an unsafe browser JSON insertion, now fixed. The normal host
publication still emits six EF tooling notices for experimental query
precompilation and Native AOT support, plus IL2101 from the ASP.NET Core
Components.Endpoints linker substitution. A warnings-as-errors trimmed host
publish therefore remains unresolved. No project warning suppressions were added.
