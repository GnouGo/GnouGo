# Planner convergence qualification

The branch starts at PR #121 head `f3a02901`. The project and CI pin SDK 11.0.100 and net11.0. The comparison uses the whole production assembly, including untouched files. Roslyn counts methods and branch syntax nodes as in [the previous study](incremental-qualification.md), including logical operators and pattern branches. The compact partials are a subset. Physical lines include comments and blank lines.

| Production | Before files / lines / source / methods / branches | After |
| --- | --- | --- |
| Flow.Planning | 126 / 32,520 / 29,474 / 1,320 / 14,797 | Pending |
| PlanningCompactConstruction | 26 / 11,585 / 10,351 / 460 / 4,789 | Pending |
| Flow.Core/Planning | 23 / 2,113 / 1,806 / 93 / 269 | Pending |

### Historical provider results

The last local three-case set with a common build is `69ee178e-fresh19`. These are historical observations from the existing *-metrics.json and *-outcome.json exports in artifacts/pr121-construction19, before later changes on #121. The [earlier comparison](incremental-qualification.md) at 3159dd53 had 51 consultations in 141 planning calls and no verified deliveries. Neither campaign measures a live run at the branch point. The table counts logical planning calls and execution HTTP attempts, host skips, replan calls and retained definitions outside rollback. Costs are known EUR, excluding any unresolved reservations.

| Metric | Amazon | DeckCraft | SlimFaas | New live |
| --- | ---: | ---: | ---: | --- |
| Planning / execution calls | 60 / 0 | 89 / 0 | 13 / 6 | Unrun |
| Administrative / automatic | 14 / 9 | 38 / 5 | 1 / 3 | Unrun |
| Repairs / rollbacks | 1 / 0 | 7 / 0 | 0 / 0 | Unrun |
| Outside rollback / restored / changed | 34 / 0 / 0 | 41 / 0 / 0 | 9 / 0 / 0 | Unrun |
| Closed obligations / bound returns | 0 of 9 / 1 of 1 | 0 of 6 / 0 of 5 | 2 of 2 / 1 of 1 | Unrun |
| Planning tokens in / out | 865699 / 47933 | 1657433 / 55390 | 132073 / 9767 | Unrun |
| Execution tokens in / out | 0 / 0 | 0 / 0 | 226212 / 1497 | Unrun |
| Planning / execution seconds | 2403.27 / — | 3418.93 / — | 473.12 / 272.02 | Unrun |
| Planning / execution EUR | 2.235366 / 0 | 4.110594 / 0 | 0.352443 / 0.532839 | Unrun |
| Verified delivery | Stopped | Cancelled | Private report verified | Unrun |

**53 of 162 planning calls were consultations.** There were 19 during implementation, 20 during discovery, 11 during drafting and 3 during repair. Fifteen requested only retained items, indices or values. Two requested only operation pages, one only a schema. The other 35 include task, producer, consumer, checkpoint, rejection, scope and mixed requests. Preparing the exact dependency group matters more than showing a single extra producer. The [earlier 47-call audit](admin-reads.csv) also contains original-only repair reads. The [paired reconstruction](dec16-live.md) matched only 6 of 125 historical consultations before their addresses were known. It does not justify counting every resolvable read as a saved call.

Amazon's bound return preceded validation of any obligation. DeckCraft accumulated 41 definitions and seven checkpoints without any bound return. SlimFaas passed independent verification with two checkpoints. A fixed task ceiling would penalize legitimate composition and would not distinguish any of these outcomes.

No live authorization, dispatch, recovery, release or change to a campaign is part of this comparison. The target of 70% fewer administrative calls requires a separately funded, matched live comparison with the same or better verified outcomes.

### Convergence and public results

The baseline test process was stopped after 3,728 tests to eliminate competing compiler and test processes. Its partial summary is excluded. On the first progress-only assembly both new cross-obligation cases failed (no diagnostic). Independent strict and advisory cases cover information, prerequisite binding, tentative behavior, acceptance, review and elapsed accounting. The initial convergence changes added 46 physical lines and six branch nodes across the assembly.
