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

    def test_matching_exposes_failures_and_rejects_lost_cases(self):
        with TemporaryDirectory() as root:
            a = Path(root) / "before.trx"
            b = Path(root) / "after.trx"
            a.write_text('<TestRun><UnitTestResult testName="case" outcome="Failed"/></TestRun>')
            b.write_text('<TestRun><UnitTestResult testName="different" outcome="Passed"/></TestRun>')
            with self.assertRaisesRegex(ValueError, "Missing baseline"):
                incremental["matched_scale"](a, b)
            b.write_text(a.read_text().replace("Failed", "Passed"))
            report = incremental["matched_scale"](a, b)
            self.assertEqual(["case"], report["before"]["failed"])
            self.assertEqual([], report["after"]["failed"])

    def test_even_sample_median_and_nearest_rank_p95(self):
        self.assertEqual(dict(total=210, mean=10.5, median=10.5, p95=19, maximum=20),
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


local = runpy.run_path(str(Path(__file__).with_name("prepare-local-ollama.py")))


analysis = runpy.run_path(str(Path(__file__).with_name("analyze-local-ollama.py")))


class Calibration(unittest.TestCase):
    def test_only_earlier_receipts_fit_the_deployment_bound(self):
        study = analysis["stability"]([])
        self.assertEqual([2998, 3104], sorted(model["samples"] for model in study["models"].values()))
        self.assertEqual([85, 88], sorted(model["percent"] for model in study["models"].values()))
        validation = list(study["validation"].values())
        self.assertEqual(2622, sum(r["measured"] for r in validation))
        self.assertEqual(2, sum(r["fallback"] for r in validation))
        self.assertEqual(0, sum(r["undercounts"] for r in validation))

    def test_pairing_refuses_different_samples_even_with_the_same_model(self):
        row = dict(case="sum-5", model="m", digest="d", start="cold", profile="off", expanded="False",
                   seed="42", temperature="0", repetition="1", independentlyVerified="True")
        for field in ("seed", "temperature", "repetition", "digest"):
            with self.assertRaises(ValueError):
                analysis["paired"]([row], [dict(row, **{field: "different"})])

    def test_controlled_pairs_distinguish_compilation_from_correct_composition(self):
        trial = dict(case="relay-example", model="m", digest="d", start="cold", profile="off", expanded="False",
                     seed="42", temperature="0", planningCalls="6", compiled="True", diagnostics="", status="final_review")
        records = [dict(trial, repetition=str(i), productionCommit=side, batch=side + "-plans",
                        independentPlanCheck=str(side == "corrected"))
                   for i in range(1, 6) for side in ("reference", "candidate", "corrected")]
        compare = analysis["controlled_pairs"]
        report, = compare(records).values()
        self.assertEqual(5, report["samples"]["candidate-plans"]["falseAccepted"])
        self.assertEqual(0, report["comparisons"]["candidate-plans"]["gain"])
        self.assertEqual(5, report["comparisons"]["corrected-plans"]["gain"])
        for bad in (records[:-1], records + records[:1], records[:-1] + [dict(records[-1], productionCommit="other")]):
            with self.assertRaises(ValueError):
                compare(bad)

    def test_calibration_excludes_unmeasured_and_refused_calls_and_falls_back_off_support(self):
        row = dict(model="m", digest="d", effectiveContext="32768", admission="admitted",
                   estimate="1300", schemaEstimate="300", input="841")
        excluded = [dict(row, input=""), dict(row, admission="rejected_before_dispatch", input="1200"),
                    dict(row, schemaEstimate=""), dict(row, input="0")]
        fit, project = analysis["fit"], analysis["shadow"]
        self.assertEqual({}, fit([row] * 99 + excluded))
        models = fit([row] * 100 + excluded)
        self.assertEqual(850, project(dict(row, input=""), models))
        for change in (dict(model="other"), dict(digest="d2"), dict(effectiveContext="4096"),
                       dict(schemaEstimate=""), dict(schemaEstimate="1"), dict(schemaEstimate="1300")):
            self.assertEqual(1300, project(dict(row, **change), models))
        outcome = analysis["evaluate"]([dict(row, input="851"), *excluded[:2]], models)
        self.assertEqual((1, 1), (outcome["measured"], outcome["undercounts"]))

    def test_refusals_and_unknown_schema_costs_cannot_improve_estimates(self):
        row = dict(admission="admitted", estimate="1200", input="400", schemaEstimate="600")
        report = analysis["calibration"]([row, dict(row, estimate="2000", schemaEstimate=""),
            dict(row, input=""), dict(row, admission="rejected_before_dispatch", input="", estimate="9000")])
        self.assertEqual(report["original"]["ratio"]["median"], 4)
        self.assertEqual(report["shadow"]["ratio"]["median"], 1.5)
        self.assertEqual(report["missing"], 1)
        self.assertEqual(report["measuredShare"], 0.5)
        self.assertEqual(report["lowerBoundShare"], 0.1875)
        self.assertEqual(report["admissions"]["rejected_before_dispatch"], 1)

    def test_pairs_preserve_failures_and_reject_mismatched_deployments(self):
        row = dict(case="sum-5", model="model", digest="v1", start="cold", profile="off",
                   expanded="False", independentlyVerified="False")
        win = dict(row, independentlyVerified="True")
        self.assertEqual(analysis["paired"]([row], [win])["gain"], 1)
        self.assertEqual(analysis["paired"]([win], [row])["loss"], 1)
        for changed in ([row, row], [dict(row, digest="v2")], [dict(row, start="warm")], []):
            with self.assertRaises(ValueError):
                analysis["paired"]([row], changed)


class LocalComparison(unittest.TestCase):
    def setUp(self):
        self.plan = local["manifest"]()
        self.record = dict(next(row for row in self.plan["runOrder"] if row["case"] == "sum-5"),
                           memoryPressure="normal", planGenerated=True, approved=True, executed=True,
                           independentlyVerified=True, tasks=5, total=15, trace=[1, 3, 6, 10, 15],
                           calls=[dict(stage="planning", prompt_eval_count=32, prompt_eval_duration=500000000,
                                       eval_count=16, eval_duration=2000000000, firstTokenMs=555,
                                       schemaValid=True, truncated=False)])

    def test_process_samples_count_only_local_server_and_runner(self):
        sampler = runpy.run_path(str(Path(__file__).with_name("sample-ollama-macos.py")))
        procs = "1200 /bin/ollama\n800 /lib/ollama_llama_server\n500 /bin/unrelated"
        row = sampler["snapshot"](procs, "total = 10.00M  used = 1.50M  free = 8.50M", "2")
        self.assertEqual(dict(processes=2, rssBytes=2048000, swapUsedBytes=1572864, pressureLevel=2), row)
        self.assertIsNone(sampler["snapshot"]("", "used = 0M", "1")["rssBytes"])

    def test_irregular_receipts_bind_each_operator_operand_predecessor_and_intermediate(self):
        for case in local["irregular"]():
            operations, trace = [], []
            for i, step in enumerate(case["oracle"]["changes"]):
                operations.append({"id": str(i), "operator": "add" if step > 0 else "subtract", "operand": abs(step),
                                   "from": str(i-1) if i else None, "seed": None if i else 0, "port": "result" if i else None})
                trace.append((trace[-1] if trace else 0) + step)
            record = dict(self.record, case=case["case"], compiled=True, operations=operations, tasks=len(trace),
                          trace=trace, total=trace[-1], caseHash=local["fingerprint"](case), promptHash=case["templateSha256"])
            case["caseHash"] = record["caseHash"]
            local["score"](record, case)
            for change in ({"operator": "multiply"}, {"operand": -1}, {"from": "3"}, {"port": "other"}, {"seed": 1}, {"id": "0"}):
                bad = [operations[0], {**operations[1], **change}, *operations[2:]]
                with self.assertRaises(ValueError):
                    local["score"](dict(record, operations=bad), case)
            for change in (dict(total=0), dict(trace=[0] + trace[1:]), dict(promptHash="x")):
                with self.assertRaises(ValueError):
                    local["score"](dict(record, **change), case)

    def test_paired_prompts_and_unknown_capabilities(self):
        self.assertFalse(self.plan["dispatch"])
        self.assertEqual(len(self.plan["runOrder"]), 56)
        for scenario in self.plan["cases"]:
            runs = [r for r in self.plan["runOrder"] if r["case"] == scenario["case"]]
            self.assertEqual({scenario["caseHash"]}, {r["caseHash"] for r in runs})
            self.assertEqual({(model, start) for model in self.plan["models"] for start in ("warm", "cold")},
                             {(r["model"], r["start"]) for r in runs})
        for row in self.plan["unverifiedOverrides"].values():
            self.assertIsNone(row["Capabilities"]["SupportsStructuredOutput"])

    def test_real_counters_and_unobserved_runs(self):
        report = local["compare"](self.plan, [self.record])
        self.assertEqual(55, len(report["missing"]))
        row = report["measured"][0]
        self.assertEqual((64, 8, 48, 555, 1, 0), (row["prefillTokensPerSecond"], row["generationTokensPerSecond"],
                         row["tokens"], row["medianFirstTokenMs"], row["schemaCompliance"], row["truncated"]))
        self.record["calls"].append(dict(stage="planning", schemaValid=False))
        row = local["compare"](self.plan, [self.record])["measured"][0]
        self.assertIsNone(row["tokens"])
        self.assertIsNone(row["truncated"])
        self.assertEqual(0.5, row["schemaCompliance"])

    def test_repeated_measurements_retain_separate_slots_and_reject_duplicates(self):
        self.record["calls"][0]["options"] = dict(temperature=0, seed=42)
        rows = [dict(self.record, repetition=i, temperature=0, seed=42) for i in range(1, 6)]
        report = local["compare"](self.plan, reversed(rows))
        self.assertEqual([1, 2, 3, 4, 5], [row["repetition"] for row in report["measured"]])
        self.assertEqual(55 * 5, len(report["missing"]))
        with self.assertRaises(ValueError):
            local["compare"](self.plan, rows + rows[:1])

    def test_mismatched_cases_or_unverified_execution_cannot_pass(self):
        for change in (dict(approved=False), dict(total=17), dict(trace=[15]), dict(caseHash="different"),
                       dict(calls=[dict(stage="execution")]), dict(tasks=1)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                local["compare"](self.plan, [dict(self.record, **change)])
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            local["compare"](self.plan, [self.record, self.record])

    def test_failed_attempts_stay_visible(self):
        failed = dict(self.record, approved=False, executed=False, independentlyVerified=False, calls=[])
        row = local["compare"](self.plan, [failed])["measured"][0]
        self.assertFalse(row["independentlyVerified"])
        self.assertIsNone(row["tokens"])
        self.assertIsNone(row["schemaCompliance"])


if __name__ == "__main__":
    unittest.main()
