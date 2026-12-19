"""Run with python scripts/test-planner-qualification.py from the checkout."""

import copy
import json
from pathlib import Path
import runpy
import unittest

module = runpy.run_path(str(Path(__file__).with_name("prepare-planner-qualification.py")))
prepare = module["prepare"]
cases = json.loads(module["CASES"].read_text(encoding="utf-8"))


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
