# Development evidence and rejected candidates

[Qualification summary](README.md) · [Protocol](method.md)

## Why the historical score moved

The [earlier report](../README.md) compared a 77/90 baseline with a 58/90 final run. The two versions used different declaration and second-reading behavior. The later short interface offered a direct question first for requests with reads and no standalone number. A supplied compound key could therefore become a question. Even correct drafts could be blocked by an independently extracted key boundary, service, transformation or output that disagreed with the candidate. A fresh run at the same production tree scored 61/90. Treat that three-pass swing as observed variation. No single prompt edit accounts for the full historical difference.

The new reference gave neither model a pass on key-willow. The independent structure check still found two matching retained plans for Qwen 4 and four for Qwen 3.6. Competing time-qualified producers share a signature. A read of a historical value cannot substitute for a current one. On key-flint the reference retained five matching Qwen 4 structures but only one passed. Qwen 3.6 retained none. A prefix, a suffix and a bare identifier all fit the same string contract. The literal must be on the correct side of the observed value and the public name must survive independently. The [per-case ledgers](before-summary.csv) preserve both the blocked and accepted counts.

The new tests cover reordered catalogs, ferry, pier, tram, train, berth, instrument and other unrelated vocabulary, multiple keys, punctuation, typed prerequisites, time qualifiers, prefix direction, interruption and recovery. Positive controls accept the intended structural evidence. Mutations of keys, provenance, source version, consumers, ports, count, operator or dependencies do not receive the same evidence. An issued older decision retains its original reference interpretation. These deterministic tests do not establish that a model understands the user's request.

## Source reader controls

[All 60 local receipts](development.csv) use the same six development inputs at `8c744d48`. There were five repetitions per model and input. Only this diagnostic experiment reused a loaded model across inputs. The observation policy reads all six cases. The targeted comparison reuses the four lookup cases from those exact receipts, excluding the two constant controls. It incurs no second dispatch. A deterministic comparison checks a valid structure and a deliberate mutation against the extracted facts. Unusable replies include two native length stops, both kept. The offline parser replay used the 58 complete replies. A rejection of the valid structure takes precedence over scoring the mutation.

| Model | Read policy | Calls | Distinguishes pair | Rejects valid | Misses mutation with valid allowed | Unusable | Native in / out |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Qwen 4 | All | 30 | 14 | 0 | 0 | 16 | 13,630 / 17,836 |
| Qwen 4 | Targeted subset | 20 | 14 | 0 | 0 | 6 | 9,395 / 735 |
| Qwen 3.6 | All | 30 | 5 | 19 | 0 | 6 | 13,300 / 1,449 |
| Qwen 3.6 | Targeted subset | 20 | 5 | 14 | 0 | 1 | 9,175 / 983 |

With fixed ground truth, the deterministic control in `BlindReadingSurvivesRestoreAndCannotApproveMutations` accepts its sound structure and detects all six mutations without inference. Those known facts are supplied only in the unit test. The experiment exposes the substantial cost of trusting a fallible extraction as a veto. The production path checks citations, exact observable facts and the actual compiler graph. A disputed reading can be challenged once with fresh evidence. A judge refusal never grants approval. The targeted study compares subsets at the indicated commit. It cannot establish the effect on later versions.

## Additional development trials

The [pilot ledger](pilots.csv) keeps 162 fresh single-repetition trials and 1,097 physical requests separate from all four qualification series. These probes are selected, overlapping public cases. Neither their success rates nor the rejected candidate results are pooled with the final estimate. A pilot question is scored only in `questionCheck`.

| Batch | SHA prefix | Trials | Calls | Correct plans or verified executions | Correct questions | Incorrect final plans |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| expressions | ed7d3e07 | 6 | 29 | 2 | — | 0 |
| reads1 | ed7d3e07 | 8 | 53 | 6 | — | 0 |
| expressions2 | 2aefc84a | 6 | 21 | 6 | — | 0 |
| reads2 | cf898231 | 18 | 114 | 5 | — | 0 |
| reads3 | 3f5f43bc | 16 | 98 | 1 | — | 2 |
| reads4 | e8413413 | 12 | 82 | 2 | — | 1 |
| reads5 | c6fae6ca | 24 | 155 | 7 | 3/4 | 1 |
| reads6 | 6a413950 | 24 | 188 | 6 | 2/4 | 1 |
| reads7 | 8a8e5f57 | 24 | 178 | 6 | 3/4 | 0 |
| reads8 | c340e356 | 24 | 179 | 8 | 2/4 | 0 |

The first arithmetic pilot navigated away from all four tested irregular lists. A separate explicit left-fold choice let the author select the source operations without regenerating the list. Later read trials exposed literal port names substituted for caller arguments, delivery of identifiers instead of a per-item transformation, and type labels mistaken for caller names. These triggered source-evidence checks and a detailed declaration route. The pilots also show why a single successful seed is insufficient.

## Why two complete series were superseded

* [ecce56a5](after-summary.csv) achieved 35/110 feasible field plans, 11/20 expected questions and 56/90 historical checks. Two field-indigo plans returned a consumed key instead of a second observation. Four key-flint plans misspelled the public output. An incorrect edited arithmetic sequence also reached compilation but failed the isolated approval check. All failures remain in the ledgers. This prompted the intermediate-return check, short-name validation and exact item checks during list repair.
* [fbbd9cef](final-summary.csv) restored 9/10 expected questions on the former holdouts but fell to 16/110 feasible field plans and 22/90 regressions. Qwen 3.6 selected detailed indexing on all 65 field trials. Qwen 4 did so on 59. The short decision led with optional clarification guidance. The subsequent change removed that emphasis, retained checks on the caller's names and made an unchanged transfer an explicit alternative to text additions.
* Both versions passed the ten regular 500-step trials in exactly three calls each. Their irregular results were 20/30 and 24/30. The changing cost of additional reviews is preserved, including failed attempts. No sealed case, diagnostic or response informed the corrections.

## Width simulation

[All 24 offline measurements](width.csv) use the frozen irregular lists. Each policy consumes the actual ordered operators and operands, maintains a running value, checks it, restores state and records the peak serialized operation bytes. All completed without arithmetic errors. The review-page count assumes ordinary 32-row pages. These are simulated draft counts at hypothetical ceilings.

| Positions | Fixed and adaptive at 8 | At 16 | At 32 | At 64 | Review pages | Result |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 20 | 3 | 2 | 1 | 1 | 1 | 82 |
| 100 | 13 | 7 | 4 | 2 | 4 | 541 |
| 500 | 63 | 32 | 16 | 8 | 16 | 274 |

Under these light payloads both policies reached their ceilings. The width controller alone saved zero simulated drafts at equal limits. Separate capacity tests cover saturation, shrinkage, recovery, contract bytes and repair headroom. The real host retained the captured eight-task ceiling. Selecting a source-bound list avoids repeated transcription while still advancing through checked task fragments. The full campaign compares the complete policies, so the real call savings cannot be attributed to width alone. A ceiling of 64 was never activated for a real trial.
