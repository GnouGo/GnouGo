# First candidate and regression review

The frozen Release at `b7a46016834e5394b9127c8d6e395cebc7418ba4` finished all 310 trials, following the [reference protocol](before.md). The public comparison below motivated the revision. The first candidate's reserved results remained sealed during that work. The original source tree and every receipt were retained. No previous trial was resubmitted.

| Family | Reference | First candidate | Physical calls | Host refusals | Truncated | Estimated P95 / max |
|---|---:|---:|---:|---:|---:|---:|
| [13 workflows](after-field.csv) · [calls](after-field-calls.csv) | 20/130 | 20/130 | 847 | 27 | 8 | 7,245 / 7,998 |
| [Regressions](after-regression.csv) · [calls](after-regression-calls.csv) | 77/90 | 13/90 | 763 | 24 | 0 | 7,637 / 7,996 |
| [Business compilation](after-business.csv) · [calls](after-business-calls.csv) | 0/30 | 0/30 | 189 | 6 | 4 | 7,508 / 7,981 |
| [Five steps](after-small.csv) · [calls](after-small-calls.csv) | 10/10 | 10/10 | 30 | 0 | 0 | 2,870 / 2,870 |
| [500 steps](after-expanded.csv) · [calls](after-expanded-calls.csv) | 9/10 | 5/10 | 35 | 0 | 0 | 2,778 / 2,778 |

The [per-case summary](after-summary.csv) separates both models. All 20 newly correct questions offset 20 lost read-chain matches. There were no structured successes or incorrect compilations. The regression controls lost most of their previously correct plans. The 1,864 public calls included 781 intent requests. Rejected references could repeat unchanged. Of 57 host input refusals, 42 were repairs. Compared by trial, 58 previous refusals disappeared and 45 new ones appeared. This left 13 fewer refusals overall. A plan that stops earlier can avoid even attempting a difficult request.

Every Qwen 4 run of 500 additions succeeded in three calls. Every Qwen 3.6 run stopped after four. The compact rendering discarded absolute positions along with the old page window. The host still verified the full chain, but the table assigned consecutive positions to nonconsecutive examples. Qwen 3.6 objected to the apparent length and operands and no correction progressed. The revision preserves sample positions through rendering and restoration. A new test checks both positions and operands. The global verdict and the exhaustive proof are still required.

The other corrections keep numeric role classification separate from the direct question option, attach literal sides to their consuming read and prevent repeated identical source-only corrections. A directory alone no longer triggers another interpretation. The revised trigger covers an extracted chain, a missing, repeated or multi-fragment lookup with competing observations, caller inputs and control flow. It does not expose a proposed key to the reader. A short unique key can still have the wrong meaning. The [development comparison](development.md) quantifies the remaining false blocks.

For the first candidate the exporter originally combined two new component labels under `other`. Re-export from the same raw measurements after adding both labels to the allowlist gave byte-identical trial files. Recombining those two component counters restored every original call row. No inference or oracle changed in that export.
