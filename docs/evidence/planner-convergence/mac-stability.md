# Controlled local planning and native input calibration

## Conditions

The [qualification protocol](../../local-ollama-qualification.md) uses Ollama
0.40.26 with MLX on the GPU, cloud disabled, one runner on loopback and
one loaded model at a time. Both pinned model digests passed the native
cold, warm, nested, nonstreaming and forced-length checks. Loaded model
size equalled reported VRAM size. The effective context was 32,768.
Full digests appear in each trial CSV.

Every measured group uses five separate cold sessions per model and
fixture with reasoning off, temperature 0 and seed 42. Every forwarded
request carries those options. The local relay adds them after host
admission. Request estimates use the original complete host request,
including the serialized schema. All sessions retain the ordinary 64-call,
300-node and 7,999 estimated input ceilings and any lower phase limit.
Only the isolated arithmetic case permits approval and execution.
Composition uses the independent structural check with no execution.

Repetitions test repeatability on this machine. They share inputs and
do not represent five independent tasks. The builds ran sequentially
with other tests running locally. No speed claim follows from the clocks.
For example, the reference produced two different first replies to a
byte-identical first request across five Qwen 4 prefix trials. The
corresponding runs took 4, 11, 11, 11 and 7 calls. Fixing sampling options
does not make the complete system deterministic.

## Offline estimate

The fit uses the nine historical series listed in `HISTORY` in
[`analyze-local-ollama.py`](../../../scripts/analyze-local-ollama.py).
Only 6,102 admissions have a positive input receipt and a separable
schema estimate. Each pair belongs to one exact Ollama model, digest
and effective context. The base is the original estimate less the
response schema estimate. The multiplier is the highest native input
count divided by the corresponding base, rounded up to the next whole
percentage point. The projection rounds the product up to an integer.
This preserves the envelope and discounts only a measured native
deployment. Neither the fit nor the projection authorizes any dispatch.

| Deployment | Fit pairs | Supported base | Multiplier |
|---|---:|---:|---:|
| Qwen 4 | 3,104 | 837–7,156 | 88% |
| Qwen 3.6 | 2,998 | 834–6,127 | 85% |

The four later [obligations series](mac-obligations.md) were available
for method development and excluded from the fit. They contain 2,622
usable input receipts, one unknown, 76 refusals and 224 preparation-only
observations. The last three categories earn no calibration credit. Two
Qwen 4 measurements outside the fitted range retain the complete original
estimate. No variant undercounted a measured input on this split.

| Deployment | Estimate / native input | P5 | Median | P95 | P99 | Max absolute error in tokens |
|---|---|---:|---:|---:|---:|---:|
| Qwen 4 | Original | 1.503 | 3.423 | 4.052 | 5.930 | 6,808 |
| Qwen 4 | Base | 1.265 | 2.440 | 2.662 | 2.744 | 3,247 |
| Qwen 4 | Projected | 1.114 | 2.148 | 2.345 | 2.417 | 2,493 |
| Qwen 3.6 | Original | 1.632 | 3.502 | 4.058 | 6.482 | 6,447 |
| Qwen 3.6 | Base | 1.382 | 2.048 | 2.747 | 2.837 | 2,570 |
| Qwen 3.6 | Projected | 1.175 | 1.741 | 2.335 | 2.412 | 1,813 |

An input receipt cannot prove a zero context cost for native schemas.
Refusals have no observed native usage. No production estimate, financial
reservation, admission rule or historical series has changed.

## Structural whitespace

The local diagnostic used all 2,631 available private response captures
from the preceding investigation, including exploratory runs. This sample
differs from the public calibration series. The longest uninterrupted
structural whitespace run among 55 length stops was 827 characters.
One output contained over 350,000 structural whitespace characters
broken up by data. Reducing the consecutive limit would also affect
ordinary formatting.

The [stream monitor](../../../src/GnOuGo.AI.Core/StructuralWhitespaceMonitor.cs)
keeps the existing 4,096 consecutive limit. Its second counter allows
64 characters per gap and credits one character for each unit of data.
It stops after 8,192 excess characters. Quoted spaces remain data and
reasoning is outside the monitored stream. The bounds were explored on
these captures, so this is a retrospective check.

Feeding the decoded responses through the compiled monitor in 128-character
chunks triggered the new rule for 8 of 55 length stops and 0 of 2,575
normal stops. The one incomplete response tripped the existing consecutive
rule. The other 47 length stops require separate diagnosis. This replay
measures detection only. It cannot establish saved tokens, elapsed time
or the exact point of a live provider cancellation. Deeply indented valid
JSON remains a possible false positive.

A received Ollama terminal chunk preserves usage even if it includes
padding. A length stop cannot authorize acceptance. An interrupted
Ollama stream keeps its reservation and partial evidence without a second
send. Repeated padding alone cannot authorize regeneration on any protocol.

## Interrupted experiment

The first alternative (`0bafa8c6`) displays the exact output reference
required by each subsequent read. This is a proposal aid. The compiler
still validates the complete expression, the preceding task must be
referenced and a separate decision binds the caller return.

On the suffix case, Qwen 4 produced five correct plans. Qwen 3.6 reversed
the order in five out of five plans. The global judge accepted all five
incorrect plans. The independent check rejected them. All ten trials took
six calls. This variant fails the quality check despite its compilation rate.

The prefix batch on this variant stopped early. The following three trials
remain outside all complete-pair comparisons. Each was planning only, with
no approval, execution or verified plan. The amounts for the last row
cover the four completed calls only.

| Model | Repeat | Sends | Receipts | Reported input | Reported output | Peak estimate | Stop |
|---|---:|---:|---:|---:|---:|---:|---|
| Qwen 3.6 | 1 | 5 | 5 | 5,901 | 1,071 | 7,725 | Input refusal |
| Qwen 4 | 1 | 6 | 6 | 7,139 | 479 | 4,164 | Input refusal after review |
| Qwen 3.6 | 2 | 5 | 4 | 4,086 | 331 | 7,725 | Interrupted repair |

The relay recorded 20,788 decoded characters, including 18,965 whitespace
characters, on the last repair. Its longest whitespace run was 221.
The captured prefix crossed the new excess threshold. The relay saw a
broken pipe and no terminal usage. The host retained
`MODEL_DISPATCH_UNVERIFIABLE`. The batch stopped and the request was
excluded from further dispatches. Its usage remains unknown.

Inspection found that the two Server adapters duplicated only part of
the integration adapter's failure mapping. They now use the shared
adapter, which preserves `MODEL_OUTPUT_STALLED` and prohibits replay.
The historical interruption retains its original diagnosis. Host tests
exercise the corrected mapping with synthetic streams.

## Comparing complete conditions

The reference is `a3df73c9`. The first experiment is `0bafa8c6`
(`candidate`) and the second is `06685dd0` (`ordered`). The latter
shows operand order explicitly in the draft instructions. Its suffix
case still yielded two incorrect accepted plans in ten trials. Two
other trials stopped at 2,048 output tokens with only 47 visible
characters each. Both include the exact receipt and no reissue.
The prefix case improved from five to nine verified plans, but the
unchanged-value case yielded none. No reduction in calls on failed
trials counts as a saving.

The final build `3b8f1b79` removes both experimental instruction
changes. It retains the incremental planner, stricter stream handling
and shared Server diagnostic mapping. The experiments used frozen
binaries from one checkout. The first batches used the same sampling
values before an additional decoded-payload equality check was added
to the relay. The check rejects a change to any other field.

Each condition below has five cold trials. Success requires independent
execution verification for `sum-5` and an independent plan check for
the three read compositions. An incorrect compiled plan is counted
separately. The checks cover a suffix (`relay-cedar`), a prefix
(`relay-slate`) and an unchanged observation (`relay-amber`).
The latter was added after the two instruction variants were designed.
All are existing fixtures. No inference about unseen domains follows
from the repetition count.

| Case | Model | Reference successes | First successes | Ordered successes | Final successes | Reference calls | Final calls |
|---|---|---:|---:|---:|---:|---:|---:|
| Arithmetic | Qwen 4 | 5 | 5 | 5 | 5 | 15 | 15 |
| Arithmetic | Qwen 3.6 | 5 | 5 | 5 | 5 | 15 | 15 |
| Suffix | Qwen 4 | 0 | 5 | 3 | 0 | 31 | 36 |
| Suffix | Qwen 3.6 | 0 | 0 | 0 | 0 | 29 | 31 |
| Prefix | Qwen 4 | 0 | Interrupted | 4 | 0 | 44 | 49 |
| Prefix | Qwen 3.6 | 5 | Interrupted | 5 | 5 | 30 | 30 |
| Unchanged | Qwen 4 | 0 | Unmeasured | 0 | 0 | 64 | 67 |
| Unchanged | Qwen 3.6 | 0 | Unmeasured | 0 | 0 | 32 | 35 |

The reference and final build each verified 15 of 40 trials with no
incorrect compiled plans observed. The same 15 trials succeeded on
both builds and consumed a total of 60 calls per build. All 18 additional calls on the final
build occurred in failed trials. Total native input rose from 378,416
to 415,575 and output from 25,322 to 28,049. Input refusals rose from
16 to 17. These runs show no convergence or cost improvement. Neither
of these builds encountered a length stop on the four selected cases.
The second experiment had four length stops across the two English
composition cases. No length stop earned a successful plan.

## Receipt audit

Across all 143 sessions there were 861 forwarded calls, 860 native
completion receipts and one unresolved repair. No reissue was observed.
The complete batches consist of 140 trials and 845 calls. The three
interrupted-batch trials account for the other 16 calls. The largest
host estimate was 7,999. Reconstructing each native body including the
sampling fields and matching its private dispatch hash gave a maximum
of 21,161 bytes, or 7,310 using the host byte formula. The relay now
applies this second bound before forwarding as well. The original host
gate still runs first.

The 845 measured calls from complete batches are a fresh check of the
fixed offline projection. All were in range and none undercounted.
They cover a small number of repeated requests. The ratio remains
above one and these observations cannot establish a safe production
discount.

| Deployment | Calls | Original median | Projected P5 | Projected median | Projected P95 | Projected P99 | Max absolute error in tokens |
|---|---:|---:|---:|---:|---:|---:|---:|
| Qwen 4 | 477 | 3.030 | 1.137 | 1.665 | 2.217 | 2.431 | 1,392 |
| Qwen 3.6 | 368 | 2.936 | 1.462 | 1.670 | 2.427 | 2.427 | 1,491 |

The [arithmetic trials](mac-stability-controls.csv) and
[call records](mac-stability-controls-calls.csv) are separate from
the [planning-only trials](mac-stability-plans.csv) and their
[call records](mac-stability-plans-calls.csv). They include the build,
model digest, start mode, repetition, phase limits and observed usage
where available. A prepared request is outside the call count. The
interrupted batch is excluded by the five-repetition check and reported
in full above. Recompute the complete-batch results from the repository root.

```sh
python3 scripts/analyze-local-ollama.py --stability \
  docs/evidence/planner-convergence/mac-stability-controls.csv \
  docs/evidence/planner-convergence/mac-stability-plans.csv
```
