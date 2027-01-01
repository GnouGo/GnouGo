"""Offline regression checks for the opt-in Ollama harness. Requires jsonschema."""
from collections import Counter
import csv
import hashlib
import io
import json
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

runner = runpy.run_path(str(Path(__file__).with_name("run-local-ollama.py")))
native = runner["native"]


class LocalProbes(unittest.TestCase):
    def test_expensive_reference_walk_is_unknown_and_cannot_pass(self):
        check = runner["validate"]
        leaf = {"type": "integer"}
        schema = {"$defs": {"item": leaf}, "anyOf": [{"$ref": "#/$defs/item"}] * 8}
        self.assertIsNone(check('"bad"', schema, branch_limit=4))
        self.assertIs(check('"bad"', schema), False)
        self.assertIs(check('1', schema), True)

    def test_strict_contract_and_answer_are_distinct(self):
        check = native["check"]
        self.assertEqual(dict(schemaValid=True, correct=False), check("cold", '{"total":43}', []))
        for bad in ('{"total":42,"other":0}', '{"total":true}', '{"total":"42"}', '{'):
            self.assertFalse(check("warm", bad, [])["schemaValid"])
        self.assertTrue(check("nested", json.dumps(native["EXPECTED"]), [])["correct"])
        self.assertFalse(check("nested", '{"items":[{"kind":"bad","total":42}],"note":null}', [])["schemaValid"])
        links = json.dumps(native["LINKS"])
        self.assertTrue(check("recursive", links, [])["correct"])
        self.assertTrue(runner["validate"](links, native["CHAIN"]))
        for invalid in ("null", '{"value":1,"next":0}', '{"value":true,"next":null}'):
            self.assertFalse(check("recursive", invalid, [])["schemaValid"])
        self.assertTrue(runner["validate"](json.dumps(native["EXPECTED"]), native["NESTED"]))
        self.assertFalse(runner["validate"]('{"count":3}', native["SIMPLE"]))
        self.assertIsNone(runner["validate"]("42", {"$ref": "https://example.invalid/never"}))

    def test_pins_and_named_levels_must_be_observed(self):
        identity = dict(model=native["MODELS"][0], digest="one")
        rows = [identity] + [dict(name=name, correct=True, done_reason="stop",
                               loaded=[dict(context_length=32768, digest="one")])
                           for name in ("cold", "warm", "nested", "nonstream")]
        rows.append(dict(name="limit", done_reason="length"))
        with TemporaryDirectory() as folder:
            file = Path(folder) / "probe.jsonl"
            file.write_text("\n".join(map(json.dumps, rows)), encoding="utf-8")
            runner["qualify"](identity, file)
            with self.assertRaises(ValueError):
                runner["qualify"](dict(identity, digest="two"), file)
            with self.assertRaises(ValueError):
                runner["qualify"](identity, file, phased=True)

    def test_never_dispatch_to_unverified_deployment(self):
        with patch.dict(native["deployment"].__globals__, api=Mock(return_value={"cloud": {"disabled": False}})):
            for model in (*native["MODELS"], "remote"):
                with self.assertRaises(ValueError):
                    native["deployment"](model)


class ContentFreeComparison(unittest.TestCase):
    report = runpy.run_path(str(Path(__file__).with_name("report-local-ollama.py")))

    def test_source_costs_remain_separate_from_private_component_names(self):
        names = ["numbered_source", "observation_meanings", "private_key"]
        row = dict(Components=[dict(Component=name, SerializedBytes=15, EstimatedTokens=5) for name in names])
        self.assertEqual({"numbered_source": [15, 5], "observation_meanings": [15, 5], "other": [15, 5]},
                         json.loads(self.report["components"](row)))

    def test_paired_export_separates_raw_ok_from_compilation_and_requires_independent_sessions(self):
        export = runpy.run_path(str(Path(__file__).with_name("review-local-ollama.py")))["export_reviews"]
        phases = ("intent", "implementation", "discovery", "draft", "draft", "global_judge")
        requests = [dict(Admission="admitted", Phase="construction_" + phase, EstimatedInputTokens=200,
                         InputLimit=7999, InputTokens=0, OutputTokens=0) for phase in phases]
        requests[-1].update(InputTokens=50, OutputTokens=10)
        call = dict(http=200, done_reason="stop", truncated=False, think=False, verdict="ok",
                    prompt_eval_count=50, eval_count=10, prompt_eval_duration=10, eval_duration=10,
                    options=runner["STABLE"], sha256="private")
        pairs = [["A", "example", "reversed", "x", ""]]
        cases = [dict(case="example", prompt="private prompt")]
        rows = [dict(split="A", case="example", variant="reversed", model=model, repetition=i,
                     session=f"private-{model}-{i}", start="cold", scriptedSteps=5, expanded=False,
                     maxCalls=64, maxSteps=300, approved=False, executed=False, executionCalls=0,
                     independentlyVerified=False, compiled=False, finalReview=False, planGenerated=False,
                     independentPlanCheck=False, promptHash=hashlib.sha256(cases[0]["prompt"].encode()).hexdigest(),
                     calls=[call], requests=requests, tasks=2, contributions=1, corrections=0,
                     diagnostics=["CONSTRUCTION_REVIEW_INCONCLUSIVE"], **runner["STABLE"])
                for model in native["MODELS"] for i in range(1, 6)]
        with TemporaryDirectory() as folder:
            path = Path(folder)

            def write(records):
                (path / "records.jsonl").write_text("\n".join(map(json.dumps, records)))
                export(path, pairs, cases, path / "report.csv")

            for change in (dict(session=rows[1]["session"]), dict(independentPlanCheck=True),
                           dict(requests=requests[1:]), dict(calls=[dict(call, eval_duration=None)])):
                with self.assertRaises(ValueError):
                    write([dict(rows[0], **change), *rows[1:]])
            with self.assertRaises(ValueError):
                write(rows[:-1])
            write(rows)
            data = (path / "report.csv").read_text()
            self.assertNotIn("private", data)
            self.assertEqual([("ok", "False", "False")] * 10,
                [(r["verdict"], r["compiled"], r["independent"]) for r in csv.DictReader(io.StringIO(data))])
            # A wrong initial argument can only earn credit after the real repair
            # and a new review. The default experiment cannot import this batch.
            attempts = [dict(call, verdict="needs_change", sha256="first"), dict(call, verdict=None, sha256="patch"), call]
            sequence = requests + [dict(requests[-1], Phase="replan"), requests[-1]]
            follow = [dict(row, calls=attempts, requests=sequence, follow=True, compiled=True, planGenerated=True,
                           finalReview=True, independentPlanCheck=True, diagnostics=[], corrections=1,
                           transitions=[[]] * 6 + [[dict(Signals=["effective_correction"], NonProductiveModelCalls=0)], []])
                      for row in rows]
            with self.assertRaises(ValueError):
                write(follow)
            export(path, pairs, cases, path / "follow.csv", follow=True)
            with (path / "follow.csv").open() as report:
                first = next(csv.DictReader(report))
                self.assertEqual(["needs_change", "ok", "3", "2", "1", "1", "True"],
                    [first[k] for k in ("verdict", "finalVerdict", "native", "reviews", "replans", "effectiveCorrections", "independent")])
                self.assertEqual("admitted", first["firstRepairAdmission"])
                self.assertEqual(str(sequence[6]["EstimatedInputTokens"]), first["firstRepairEstimate"])
                self.assertEqual("", first["refusedRepairEstimate"])
            measured = path / "measured"
            measured.mkdir()
            measured.with_suffix(".sha").write_text("a" * 40)
            (measured / "records.jsonl").write_text("\n".join(map(json.dumps, follow)))
            export(measured, pairs, cases, measured.with_suffix(".csv"), follow=True, ledger=path / "measured-calls.csv")
            analyze = runpy.run_path(str(Path(__file__).with_name("analyze-local-ollama.py")))
            calls = list(analyze["receipts"]([measured.with_suffix(".csv")]))
            self.assertEqual(30, len(calls))
            self.assertEqual({"construction_global_judge", "replan"}, {c["phase"] for c in calls})
            self.assertEqual({"reversed"}, {c["variant"] for c in calls})
            self.assertNotIn("private", (path / "measured-calls.csv").read_text())
            (path / "records.jsonl").write_text("\n".join(json.dumps(dict(r, transitions=[])) for r in follow))
            with self.assertRaises(ValueError):
                export(path, pairs, cases, path / "unproven.csv", follow=True)
            attempts[1]["eval_count"] = 20
            (path / "records.jsonl").write_text("\n".join(map(json.dumps, follow)))
            with self.assertRaises(ValueError):
                export(path, pairs, cases, path / "bad.csv", follow=True)

    def test_controlled_batches_require_five_unique_repetitions_and_exact_native_options(self):
        check = runner["prepare"]["check_repetitions"]
        record = next(self.report["historical"]())
        for call in record["calls"]:
            call["options"] = dict(seed=42, temperature=0)
        rows = [dict(record, seed=42, temperature=0, repetition=i) for i in range(1, 6)]
        check(rows)
        trial = self.report["metrics"]("stable", rows[0], self.report["BASELINE"][record["model"]])
        self.assertEqual((42, 0, 1), (trial["seed"], trial["temperature"], trial["repetition"]))
        for invalid in (rows[:-1], rows + rows[:1], rows + [record], [dict(rows[0], repetition=True)] + rows[1:]):
            with self.assertRaises(ValueError):
                check(invalid)
        rows[-1]["calls"][-1]["options"]["temperature"] = 0.1
        with self.assertRaises(ValueError):
            check(rows)

    def test_selection_counts_exclude_incomplete_output_and_never_export_identifiers(self):
        bound = dict(binding=dict(operationIds=["private_one", "private_two"]))
        linked = dict(choiceV1=dict(extension=dict(bindings={"a": 1, "b": []})))
        data = [dict(response=json.dumps(obj)) for obj in (bound, linked, bound, bound)]
        data.append(dict(response="  { \n"))
        calls = [dict(schemaValid=True, truncated=False)] * 3 + [
            dict(schemaValid=False, truncated=False), dict(schemaValid=False, truncated=True)]
        count = self.report["inspection_counts"]
        self.assertEqual(dict(boundOperations=4, repeatedBoundOperations=2, mostBindingsPerOperation=2,
            linkedDrafts=1, truncatedVisibleChars=5, truncatedWhitespaceChars=4, truncatedPeriodicChars=0, truncatedMaxDepth=1,
            reviewOk=0, reviewNeedsChange=0, reviewNeedsContext=0), count(data, calls))
        with self.assertRaises(ValueError):
            count(data, calls[:-1])

    def test_truncated_periodic_tail_is_distinct_from_formatting_and_valid_text(self):
        count = self.report["inspection_counts"]
        completed = json.dumps(dict(description="?" * 300))
        data = [dict(response=value) for value in (" " * 2048, "before:" + "αβ" * 50 + "α",
                                                    "!" * 32, "hi" * 9, "a " * 60, completed)]
        counts = count(data, [dict(truncated=i < 5, schemaValid=i == 5) for i in range(len(data))])
        self.assertEqual(133, counts["truncatedPeriodicChars"])
        self.assertEqual(2108, counts["truncatedWhitespaceChars"])
        self.assertNotIn("αβ", json.dumps(counts, ensure_ascii=False))
        self.assertEqual(0, self.report["periodic_tail"]("abc" * 20 + "!"))
        self.assertEqual(0, self.report["periodic_tail"]("0123456789" * 7))
        self.assertEqual(80, self.report["periodic_tail"]("0123456789" * 8))

    def test_truncated_depth_excludes_strings_escapes_and_completed_documents(self):
        text = '{"body":[' * 276 + json.dumps('["]\\{{{{')
        counts = self.report["inspection_counts"](
            [dict(response=text), dict(response='[[[]]'), dict(response='{"note":"[["}')],
            [dict(truncated=True, schemaValid=False)] * 2 + [dict(truncated=False, schemaValid=True)])
        self.assertEqual(552, counts["truncatedMaxDepth"])
        self.assertEqual(0, self.report["json_depth"](json.dumps('\\"[[[')))
        self.assertEqual(2, self.report["json_depth"]('{"key":[0]} ['))

    def test_only_complete_review_verdicts_contribute_to_context_counts(self):
        data = [dict(response=json.dumps(dict(decision=dict(verdict=v, reason="private"))))
                for v in ("ok", "needs_context", "needs_change", "needs_context")]
        result = self.report["inspection_counts"](data, [
            dict(schemaValid=True, truncated=i == 3) for i in range(len(data))])
        for field in ("reviewOk", "reviewNeedsContext", "reviewNeedsChange"):
            self.assertEqual(result[field], 1)
        self.assertNotIn("private", json.dumps(result))

    def test_holdouts_cannot_mix_with_historical_or_receive_execution_credit(self):
        prepare = runner["prepare"]
        baseline = prepare["manifest"]()
        holdouts = prepare["manifest"](True)
        previous = [r for r in holdouts["runOrder"] if r["case"].startswith(("source-", "text-"))]
        self.assertEqual((56, 16), (len(baseline["runOrder"]), len(previous)))
        for prefix, count in (("relay-", 3), ("dev-", 7), ("blind-", 5), ("chain-", 3), ("key-", 3), ("pick-", 2), ("field-", 13), ("vault-", 4), ("seal-", 6)):
            self.assertEqual(4 * count, sum(r["case"].startswith(prefix) for r in holdouts["runOrder"]))
        self.assertTrue({c["case"] for c in baseline["cases"]}.isdisjoint(c["case"] for c in holdouts["cases"]))
        for case in holdouts["cases"]:
            record = dict(caseHash=case["caseHash"], promptHash=case["templateSha256"], calls=[], executionCalls=0,
                          approved=False, executed=False, independentlyVerified=False, expanded=False,
                          independentPlanCheck=True, planGenerated=True, compiled=True, finalReview=True)
            prepare["validate_holdout"](record, case)
            for flag in ("approved", "executed", "independentlyVerified", "expanded", "compiled", "finalReview"):
                with self.assertRaises(ValueError):
                    prepare["validate_holdout"](dict(record, **{flag: not record[flag]}), case)

    def test_unsent_projection_uses_only_input_refusals_in_the_observed_deployment_range(self):
        module = runpy.run_path(str(Path(__file__).with_name("analyze-local-ollama.py")))
        base = dict(model="local", digest="digest", effectiveContext="8192", admission="rejected_before_dispatch",
                    refusal="input", estimate="7000", limit="6000", schemaEstimate="1000", input="", output="")
        model = {("local", "digest", "8192"): dict(percent=88, minimum=1500, maximum=6000)}
        result = module["refused_projection"]([base, dict(base, digest="other"), dict(base, estimate="7001"),
            dict(base, refusal="schema"), dict(base, limit=""), dict(base, admission="prepared")], model)
        self.assertEqual((4, 2, 1, 1), tuple(result[key] for key in ("refused", "fallback", "missing", "withinPhase")))
        self.assertEqual(1, result["paddedWithinPhase"])
        tighter = module["refused_projection"]([dict(base, limit="5939")], model)
        self.assertEqual((1, 0), (tighter["withinPhase"], tighter["paddedWithinPhase"]))
        with self.assertRaises(ValueError):
            module["refused_projection"]([dict(base, input="1")], model)

    def test_verified_cost_accounts_for_failures_and_separates_questions(self):
        module = runpy.run_path(str(Path(__file__).with_name("analyze-local-ollama.py")))
        base = dict(case="field-random", planGenerated="True", compiled="True", finalReview="True", executed="False",
                    approved="False", independentPlanCheck="True", planningCalls="3", inputTokens="60",
                    outputTokens="30", planningMs="600", effectiveCorrections="0")
        rows = [base, dict(base, independentPlanCheck="False"), dict(base, clarificationCheck="True",
                compiled="False", finalReview="False", planGenerated="False", independentPlanCheck="False")]
        result = module["results"](rows)
        self.assertEqual(2, result["independent"]["trials"])
        self.assertEqual(1, result["clarification"]["successes"])
        self.assertEqual(1, result["falseAccepted"])
        self.assertEqual(120, result["perSuccess"]["inputTokens"])
        stopped = module["results"]([dict(base, case="sum-5", independentlyVerified="False")])
        self.assertEqual(0, stopped["falseAccepted"])
        self.assertEqual(1, stopped["compiledUnverified"])
        self.assertIsNone(module["results"](rows[1:])["perSuccess"]["inputTokens"])

    def test_blind_catalog_controls_only_change_the_offered_tools(self):
        path = Path(__file__).resolve().parents[1] / "tests/GnOuGo.Agent.Planning.Benchmark/LocalWorkflowTrials.json"
        cases = json.loads(path.read_bytes())
        self.assertEqual(13, len({r["case"] for r in cases}))
        self.assertGreaterEqual(len({r["prompt"] for r in cases}), 10)
        self.assertEqual(2, sum("question" in row for row in cases))
        self.assertEqual(4, sum("returns" in row for row in cases))
        for key in ("prompt", "source", "first", "second", "argument", "public"):
            self.assertEqual(cases[0][key], cases[1][key])
            self.assertEqual(cases[0][key], cases[2][key])
        self.assertEqual(cases[0]["order"][::-1], cases[1]["order"])
        self.assertEqual(cases[0]["order"] + ["extra"], cases[2]["order"])
        self.assertEqual(5, len(cases[2]["extra"]))

    def test_baseline_preserves_unobserved_usage_and_refusals(self):
        records = list(self.report["historical"]())
        rows = [self.report["metrics"]("baseline", r, self.report["BASELINE"][r["model"]]) for r in records]
        self.assertEqual(44, len(rows))
        self.assertEqual(233, sum(r["planningCalls"] for r in rows))
        self.assertEqual(232, sum(r["reportedCalls"] for r in rows))
        self.assertEqual(12, sum(r["refusals"] for r in rows))
        self.assertEqual(12, sum(r["inputRefusals"] for r in rows))
        self.assertEqual(61, sum(r["repeatedBodies"] for r in rows))
        self.assertEqual(268617, sum(r["repeatMs"] for r in rows))
        self.assertEqual(27, sum(r["repeatedBodies"] > 0 for r in rows))
        calls = [c for r in records for c in self.report["requests"]("baseline", r)]
        self.assertEqual({"construction_intent"}, {c["phase"] for c in calls if c["repeat"]})
        self.assertFalse(any("sha256" in c or "prompt" in c or "response" in c for c in calls))

    def test_frozen_phase_and_failure_distribution(self):
        records = list(self.report["historical"]())
        self.assertFalse(any(r["planGenerated"] != "False" or int(r["tasks"]) for r in records))
        self.assertEqual(Counter(construction_intent=143, construction_select=12, construction_implementation=68,
                                 construction_draft=7, replan=2, construction_local_judge=1),
                         Counter(c["phase"] for r in records for c in r["calls"]))
        self.assertEqual(16, sum("CONSTRUCTION_SOURCE_COVERAGE" in r["diagnostics"] for r in records))
        self.assertEqual(12, sum("PROPOSAL_ACTION_INVALID" in r["diagnostics"] for r in records))
        shares = [100 * int(r["lastSchemaEstimate"]) / int(r["rejectedEstimate"]) for r in records
                  if r["rejectedEstimate"] and r["lastSchemaEstimate"] and r["phase"] in ("construction_draft", "replanning")]
        self.assertEqual((9, 52.0, 77.6), (len(shares), round(min(shares), 1), round(max(shares), 1)))

    def test_prospective_evidence_is_neither_a_refusal_nor_a_dispatch(self):
        record = next(r for r in self.report["historical"]() if not r["rejectedEstimate"])
        record["requests"].append(dict(Phase="construction_draft", Admission="prepared", EstimatedInputTokens=7890))
        row = self.report["metrics"]("trial", record, self.report["BASELINE"][record["model"]])
        self.assertEqual((1, 0, None), (row["prepared"], row["refusals"], row["refusedEstimate"]))
        self.assertEqual(len(record["calls"]), row["planningCalls"])
        receipt = list(self.report["requests"]("trial", record))[-1]
        self.assertEqual(("prepared", None, None), (receipt["admission"], receipt["call"], receipt["refusal"]))
        record["requests"][-1]["Admission"] = "unknown"
        with self.assertRaises(ValueError):
            list(self.report["requests"]("trial", record))

    def test_only_numeric_memory_pressure_levels_are_exported(self):
        record = next(self.report["historical"]())
        digest = self.report["BASELINE"][record["model"]]
        record["memoryPressure"] = [2, 1, 2]
        self.assertEqual("1|2", self.report["metrics"]("trial", record, digest)["memoryPressure"])
        record["memoryPressure"] = [1, "private"]
        with self.assertRaises(ValueError):
            self.report["metrics"]("trial", record, digest)

    def test_invalid_schema_precedes_input_refusal_even_when_oversized(self):
        record = next(r for r in self.report["historical"]() if r["rejectedEstimate"])
        record["diagnostics"] = ["MODEL_SCHEMA_INVALID"]
        record["requests"][-1]["EstimatedInputTokens"] = 9000
        row = self.report["metrics"]("trial", record, self.report["BASELINE"][record["model"]])
        self.assertEqual((1, 0, 1), (row["refusals"], row["inputRefusals"], row["schemaRefusals"]))
        self.assertEqual("schema", list(self.report["requests"]("trial", record))[-1]["refusal"])

    def test_transition_signals_and_component_fields_are_allowlisted(self):
        changes = [{"Signals": ["intent_correction_accepted", "untrusted"]}]
        self.assertEqual((False, True, False, False), self.report["outcomes"](changes))
        self.assertEqual((False,) * 4, self.report["outcomes"]([{"Kind": "new_evidence"}]))
        components = self.report["components"]({"Components": [
            {"Component": "private", "SerializedBytes": 12, "EstimatedTokens": 4},
            {"Component": "response_schema", "SerializedBytes": 90, "EstimatedTokens": 30}]})
        self.assertEqual({"other": [12, 4], "response_schema": [90, 30]}, json.loads(components))

    def test_extra_receipt_requires_the_same_completed_body_and_exact_final_usage(self):
        attempts = [dict(http=200, done_reason="stop", sha256="same", prompt_eval_count=3, eval_count=n) for n in (10, 7)]
        row = dict(calls=attempts, requests=[dict(Admission="admitted", InputTokens=3, OutputTokens=7)],
                   transitions=[[{"Kind": "new_evidence"}]])
        matched = self.report["wire_receipts"](row)
        self.assertEqual("prior_completed_http_attempt", matched["requests"][0]["Result"])
        self.assertIsNone(matched["transitions"][0])
        attempts[0]["sha256"] = "different"
        with self.assertRaises(ValueError):
            self.report["wire_receipts"](row)

    def test_wrong_profile_and_oversized_admission_cannot_be_reported_as_comparable(self):
        record = next(self.report["historical"]())
        digest = self.report["BASELINE"][record["model"]]
        record["calls"][0]["think"] = True
        with self.assertRaises(ValueError):
            self.report["metrics"]("baseline", record, digest)
        record["calls"][0]["think"] = False
        record["requests"][0]["EstimatedInputTokens"] = 8000
        with self.assertRaises(ValueError):
            self.report["metrics"]("baseline", record, digest)


class Relay(unittest.TestCase):
    def request(self, **changes):
        request = dict(model=native["MODELS"][0], stream=True, think=False, format=native["SIMPLE"], messages=[],
                       options=dict(num_ctx=32768, num_predict=256))
        request.update(changes)
        body = json.dumps(request).encode()
        instance = runner["Observer"].__new__(runner["Observer"])
        instance.rfile, instance.wfile = io.BytesIO(body), io.BytesIO()
        instance.headers = {"Content-Length": str(len(body)), "Authorization": "Bearer ephemeral"}
        instance.path = "/api/chat"
        instance.server = self.relay
        for method in ("send_error", "send_response", "send_header", "end_headers"):
            setattr(instance, method, Mock())
        return instance

    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        info = dict(model=native["MODELS"][0], digest="one")
        self.relay = Mock(info=info, path=Path(folder.name), calls=[], token="ephemeral", blocked=False, phased=False, pair=None)
        self.connection = Mock()
        scoped = patch.dict(native, deployment=Mock(return_value=info), connect=Mock(return_value=self.connection))
        scoped.start()
        self.addCleanup(scoped.stop)

    def test_native_reasoning_profiles(self):
        allowed = runner["allowed_effort"]
        levels, toggle = native["MODELS"]
        for value in ("low", "high"):
            self.assertFalse(allowed(toggle, value, True, False))
            self.assertTrue(allowed(levels, value, True, False))
        self.assertTrue(allowed(toggle, True, True, False))
        self.assertFalse(allowed(levels, True, True, False))
        self.assertFalse(allowed(toggle, False, False, True))

    def test_paired_review_forwards_only_one_real_verdict(self):
        pairs = runpy.run_path(str(Path(__file__).with_name("review-local-ollama.py")))
        case = dict(public="answer", argument=41, first=["first", "", "number", "observed"])
        pair = self.relay.pair = pairs["ReadPair"](case, " a", "b ")
        self.relay.stable = True
        step = self.request(format={"type": "object", "required": ["intent"]})
        step.do_POST()
        self.assertEqual(0, json.loads(step.wfile.getvalue())["eval_count"])
        self.connection.request.assert_not_called()
        self.assertEqual([], self.relay.calls)
        pair.index = 3
        def argument(second):
            body = dict(messages=[dict(content=json.dumps(dict(operations=[{}, second])))])
            return pair.reply(body)["choiceV1"]["extension"]["bindings"]["step_2"]

        self.assertEqual([dict(kind="string", text=" a"), dict(kind="output", source="step_1", port="observed"),
                          dict(kind="string", text="b ")], argument({}))
        self.assertEqual(dict(prefix=" a", suffix="b "), argument(dict(observation=dict(source="step_1", port="observed"))))
        named = pairs["ReadPair"](dict(case, argument="AB 旧", first=["first", "", "label", "item"]), "", "")
        named.index = 3
        body = dict(messages=[dict(content=json.dumps(dict(namedFirstText=True, operations=[{}, {}])))])
        self.assertEqual({"label": "AB 旧"}, named.reply(body)["choiceV1"]["extension"]["bindings"]["step_1"])
        pair.index = 5
        with self.assertRaises(ValueError):
            self.request().do_POST()
        self.connection.request.assert_not_called()
        schema = dict(type="object", properties=dict(decision=dict(type="object")))
        row = dict(done=True, done_reason="stop", message=dict(content='{"decision":{"verdict":"needs_change"}}'))
        response = Mock(status=200)
        response.__iter__ = Mock(return_value=iter([(json.dumps(row) + "\n").encode()]))
        self.connection.getresponse.return_value = response
        self.request(format=schema).do_POST()
        self.assertEqual("needs_change", self.relay.calls[0]["verdict"])
        followup = self.request(format=schema)
        followup.do_POST()
        followup.send_error.assert_called_once_with(400)
        self.connection.request.assert_called_once()
        pair.follow = True
        self.assertFalse(pair.respond(followup, {}))

    def test_endpoint_model_context_and_tools_are_confined(self):
        wrong_path = self.request()
        wrong_path.path = "/api/pull"
        no_key = self.request()
        no_key.headers.pop("Authorization")
        for request in (no_key, wrong_path, self.request(model="remote"), self.request(think=True),
                        self.request(think="high"), self.request(tools=["no"]), self.request(stream=False),
                        self.request(options=dict(num_ctx=32768, num_predict=8193)),
                        self.request(options=dict(num_ctx=65536, num_predict=1))):
            request.do_POST()
            request.send_error.assert_called_once_with(403)
        self.assertEqual(self.relay.calls, [])
        self.connection.request.assert_not_called()

    def respond(self, rows):
        response = Mock(status=200)
        lines = [(json.dumps(row) + "\n").encode() for row in rows]
        response.__iter__ = Mock(return_value=iter(lines))
        self.connection.getresponse.return_value = response
        request = self.request()
        request.do_POST()
        self.assertEqual(b"".join(lines), request.wfile.getvalue())
        self.connection.request.assert_called_once()
        self.assertNotIn("ephemeral", str(self.connection.request.call_args))
        return self.relay.calls[0]

    def test_length_even_if_json_parses(self):
        call = self.respond([dict(message=dict(thinking="hidden")), dict(message=dict(content='{"total":42}')),
                             dict(done=True, done_reason="length", eval_count=256)])
        self.assertTrue(call["truncated"])
        self.assertTrue(call["schemaValid"])
        completion = json.loads((self.relay.path / "completed.jsonl").read_text())
        self.assertIsNone(completion["schemaValid"])
        self.assertEqual(completion["eval_count"], 256)
        self.assertEqual(completion["sha256"], call["sha256"])
        self.assertIsNotNone(call["firstTokenMs"])
        self.assertNotIn("hidden", (self.relay.path / "calls.jsonl").read_text())

    def test_opt_in_sampling_preserves_schema_and_bounds_and_records_both_hashes(self):
        self.relay.stable = True
        call = self.respond([dict(message=dict(content='{"total":42}'), done=True, done_reason="stop")])
        forwarded = json.loads(self.connection.request.call_args.args[2])
        self.assertEqual(native["SIMPLE"], forwarded["format"])
        self.assertEqual(dict(num_ctx=32768, num_predict=256, seed=42, temperature=0), forwarded["options"])
        self.assertNotEqual(call["sha256"], call["admittedSha256"])
        self.assertEqual(call["options"], forwarded["options"])

    def test_stable_relay_never_overrides_an_issued_sampling_value(self):
        self.relay.stable = True
        self.request(options=dict(num_ctx=32768, num_predict=256, seed=12)).do_POST()
        self.connection.request.assert_not_called()
        self.assertTrue(self.relay.blocked)

    def test_controlled_body_including_sampling_cannot_cross_the_input_ceiling(self):
        self.relay.stable = True
        request = self.request(messages=[dict(role="user", content="x" * 23229)])
        request.do_POST()
        request.send_error.assert_called_once_with(413)
        self.connection.request.assert_not_called()
        self.assertTrue(self.relay.blocked)

    def test_expanded_capacity_does_not_relax_isolation_or_per_request_limits(self):
        for expanded, limit in ((False, 64), (True, 512)):
            self.relay.expanded = expanded
            self.relay.calls = [{}] * limit
            request = self.request()
            request.do_POST()
            request.send_error.assert_called_once_with(403)
            self.relay.calls.pop()
            for request in (self.request(model="elsewhere"), self.request(think=True),
                            self.request(options=dict(num_ctx=32768, num_predict=8193))):
                request.do_POST()
                request.send_error.assert_called_once_with(403)
        self.connection.request.assert_not_called()

    def test_opt_in_fixture_inspection_excludes_headers_and_reasoning(self):
        self.relay.inspect = True
        self.respond([dict(message=dict(thinking="hidden", content='{"total":42}')),
                      dict(done=True, done_reason="stop", eval_count=8)])
        record = (self.relay.path / "private.jsonl").read_text()
        self.assertNotIn("hidden", record)
        self.assertNotIn("ephemeral", record)
        self.assertEqual('{"total":42}', json.loads(record)["response"])

    def test_changed_tag_is_refused_before_network_send(self):
        native["deployment"].return_value = dict(self.relay.info, digest="changed")
        request = self.request()
        request.do_POST()
        request.send_error.assert_called_once_with(403)
        self.connection.request.assert_not_called()

    def test_client_disconnect_preserves_missing_usage_and_blocks_retry(self):
        response = Mock(status=200)
        response.__iter__ = Mock(return_value=iter([b'{"done":true,"eval_count":2}\n']))
        self.connection.getresponse.return_value = response
        request = self.request()
        request.wfile = Mock()
        request.wfile.write.side_effect = BrokenPipeError()
        request.do_POST()
        self.assertTrue(self.relay.blocked)
        self.assertEqual(self.relay.calls[0]["deliveryError"], "BrokenPipeError")
        self.assertNotIn("eval_count", self.relay.calls[0])
        self.request().do_POST()
        self.connection.request.assert_called_once()

    def test_unfinished_delivery_blocks_further_dispatch(self):
        call = self.respond([dict(message=dict(content="{"))])
        self.assertIsNone(call["schemaValid"])
        self.assertTrue(self.relay.blocked)
        self.request().do_POST()
        self.connection.request.assert_called_once()


if __name__ == "__main__":
    unittest.main()
