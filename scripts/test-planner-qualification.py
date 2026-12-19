"""Run with python scripts/test-planner-qualification.py from the checkout."""

import copy
import json
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory
import unittest

module = runpy.run_path(str(Path(__file__).with_name("prepare-planner-qualification.py")))
prepare = module["prepare"]
cases = json.loads(module["CASES"].read_text(encoding="utf-8"))
measure = runpy.run_path(str(Path(__file__).with_name("measure-planner-convergence.py")))
incremental = runpy.run_path(str(Path(__file__).with_name("measure-incremental-planner.py")))


class IncrementalScorecard(unittest.TestCase):
    def test_selection_requires_admitted_followups(self):
        case = dict(test="Passed", wideSelection=[50, 1, 3800, 4000])
        for followup in (None, 4001):
            case["wideFollowup"] = followup
            with self.assertRaisesRegex(ValueError, "selection pages"):
                incremental["qualification"](dict(scenarios={"Suite.CompositionProjection": case}))

    def test_scale_requires_review_execution_and_admission(self):
        case = dict(test="Passed", result=dict(status="approved", verified=True),
                    phases={}, rejected=1, finalReview="final_review")
        data = dict(scenarios={"Suite.DiverseReaders": case})
        with self.assertRaisesRegex(ValueError, "approved execution"):
            incremental["qualification"](data)
        case["rejected"] = 0
        with self.assertRaisesRegex(ValueError, "No final review"):
            incremental["qualification"](data)
        case["phases"]["construction_global_judge"] = dict(estimatedInput=dict(maximum=8001))
        with self.assertRaisesRegex(ValueError, "strict maximum"):
            incremental["qualification"](data)
        case["phases"]["construction_global_judge"]["estimatedInput"]["maximum"] = 7999
        case["phases"]["construction_discovery"] = dict(estimatedInput=dict(maximum=4001))
        with self.assertRaisesRegex(ValueError, "strict maximum"):
            incremental["qualification"](data)
        case["result"]["verified"] = False
        with self.assertRaisesRegex(ValueError, "approved execution"):
            incremental["qualification"](data)

    def test_refuses_unmatched_scenarios_and_unverified_stops(self):
        chain = dict(finalReview="final_review", result=dict(status="approved", verified=True, obligations=1,
                                                             boundOutputs=1), stop="CONSTRUCTION_REVIEW_INCONCLUSIVE")
        before = dict(failures=0, scenarios={"chain": chain})
        with self.assertRaisesRegex(ValueError, "same scenarios"):
            incremental["comparison"](before, dict(failures=0, scenarios={}))
        with self.assertRaisesRegex(ValueError, "undelivered"):
            incremental["comparison"](before, before)
        chain.update(stop=None)
        chain["result"]["verified"] = False
        with self.assertRaisesRegex(ValueError, "undelivered"):
            incremental["comparison"](before, before)
        after = copy.deepcopy(before)
        chain["result"]["verified"] = True
        with self.assertRaisesRegex(ValueError, "Lost verified outcome"):
            incremental["comparison"](before, after)

    def test_prepared_state_can_only_supplement_equal_phase_measurements(self):
        report = dict(scenarios={"repair": dict(phases={"replan": dict(calls=2)}, result=None)})
        observed = copy.deepcopy(report)
        observed.update(failures=0)
        observed["scenarios"]["repair"].update(result=dict(status="generating"))
        observed["scenarios"]["repair"]["phases"]["replan"]["calls"] = 1
        with self.assertRaisesRegex(ValueError, "Unmatched"):
            incremental["supplement"](report, observed)
        self.assertIsNone(report["scenarios"]["repair"]["result"])

    def test_even_sample_median_and_nearest_rank_p95(self):
        self.assertEqual(dict(total=210, median=10.5, p95=19, maximum=20),
                         incremental["distribution"](list(range(20, 0, -1))))


class ConsultationCensus(unittest.TestCase):
    def test_lookups_after_a_choice_cannot_establish_prior_visibility(self):
        classify = measure["assessment"]
        row = dict(addresses=2, information="page:interfaces task")
        self.assertEqual("unknown", classify(row, None)["prior_projection"])
        for displayed, expected in enumerate(("unproven", "partial", "all")):
            result = classify(row, dict(resolvedReads=2, regeneratedDisplayedReads=displayed))
            self.assertEqual(expected, result["prior_projection"])
            self.assertEqual(displayed == 2, result["reasoning"] == "lookup redundant")

    def test_deduplicate_revisions_without_moving_a_receipt_across_a_gap(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / "replay.json"
            replay = dict(providerCalls=0, decisions=[
                dict(revision=4, originalRequestHash="a", logicalCall=1),
                dict(revision=1, originalRequestHash="a", logicalCall=1),
                dict(revision=5, finding="missing"),
                dict(revision=7, originalRequestHash="b", logicalCall=3)])
            path.write_text(json.dumps(replay), encoding="utf-8")
            rows = measure["replay_rows"](path)
            self.assertEqual([(1, 1), (7, 3)], [(r["revision"], r["logicalCall"]) for r in rows])
            replay["providerCalls"] = 1
            path.write_text(json.dumps(replay), encoding="utf-8")
            with self.assertRaises(ValueError):
                measure["replay_rows"](path)


class OfflineQualification(unittest.TestCase):
    def test_amazon_counts_occurrences_in_both_arms(self):
        case = next(row for row in cases if row["case"] == "amazon")
        self.assertIn("sponsored listings and repeats", case["request"])
        checks = " ".join(case["verification"])
        self.assertIn("repeated ASINs", checks)
        self.assertNotIn("unique products", checks)
        policy = Path("tests/GnOuGo.Agent.Planning.Benchmark/AmazonFirstProductsPolicy.cs")
        self.assertIn("including sponsored cards and repeated ASINs", policy.read_text(encoding="utf-8"))

    def test_only_the_request_and_approved_context_reach_the_template(self):
        manifest = prepare(cases)
        self.assertFalse(manifest["dispatch"])
        self.assertEqual(manifest, prepare(cases))
        for index, row in enumerate(manifest["cases"]):
            changed = copy.deepcopy(cases)
            changed[index]["verification"].append("Independent check")
            updated = prepare(changed)["cases"][index]
            self.assertEqual(row["naturalTemplate"], updated["naturalTemplate"])
            self.assertEqual(row["templateSha256"], updated["templateSha256"])
            self.assertNotEqual(row["verification"], updated["verification"])

    def test_incomplete_or_recipe_guided_comparisons_are_rejected(self):
        for key, value in [("technical", ["recipe"]), ("historical", "../README.md"),
                           ("request", " "), ("verification", [])]:
            with self.subTest(field=key):
                changed = copy.deepcopy(cases)
                changed[0][key] = value
                with self.assertRaises(ValueError):
                    prepare(changed)
        with self.assertRaises(ValueError):
            prepare(cases[:-1])


if __name__ == "__main__":
    unittest.main()
