"""Exercise native reviews and optional follow-ups after five scripted planning replies."""
import argparse
import csv
import hashlib
import json
import re
from pathlib import Path
import runpy

runner = runpy.run_path(str(Path(__file__).with_name("run-local-ollama.py")))
fixtures = runner["ROOT"] / "tests" / runner["BENCH"]


def frozen(name, digest):
    data = (fixtures / name).read_bytes()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Changed review fixture")
    return json.loads(data)


class ReadPair:
    def __init__(self, case, left, right, follow=False):
        self.follow = follow
        self.case = case
        self.affixes = dict(prefix=left, suffix=right)
        self.pieces = []
        if left:
            self.pieces.append(dict(kind="string", text=left))
        self.pieces.append(dict(kind="output", source="step_1", port=case["first"][3]))
        if right:
            self.pieces.append(dict(kind="string", text=right))
        self.index = 0

    def reply(self, body):
        case = self.case
        if self.index == 0:
            return dict(intent=dict(singleBlock=dict(outputs=[dict(name=case["public"], type="string")], numberRole="identifier")))
        if self.index == 1:
            view = json.loads(body["messages"][-1]["content"].splitlines()[-1])
            source, = view["providerRequests"]["items"]
            request = dict(sourceId=source["sourceId"], focusId=source["focusId"], cursor=None,
                           operationIds=None, query=None, justification="Inspect the available read contracts.")
            return dict(baseHash=body["format"]["properties"]["baseHash"]["enum"][0],
                        choiceV1=dict(step=dict(kind="inspect", scope="/root", closeRequirementIds=[],
                                                outputNames=[], discoveryRequests=[request])))
        if self.index == 2:
            return dict(binding=dict(kind="operation", operationIds=[case["first"][0], case["second"][0]]))
        if self.index == 3:
            view = json.loads(body["messages"][-1]["content"].splitlines()[-1])
            value = self.affixes if "observation" in view["operations"][1] else self.pieces
            key = {case["first"][2]: case["argument"]} if view.get("namedFirstText") else case["argument"]
            return dict(choiceV1=dict(extension=dict(bindings=dict(step_1=key, step_2=value))))
        if self.index == 4:
            return dict(step=dict(kind="contribute", returnValue=dict(kind="output", source="step_2", port=case["second"][3])))
        raise ValueError("Unexpected construction step")

    def respond(self, handler, body):
        relay = handler.server
        if relay.calls:
            if self.follow:
                return False
            # Follow-up context and repairs are outside the first-verdict experiment.
            handler.send_error(400)
            return True
        if self.index == 5:
            if "decision" not in body["format"]["properties"]:
                raise ValueError("Expected the first review")
            return False
        content = json.dumps(self.reply(body), ensure_ascii=False)
        if runner["validate"](content, body["format"]) is not True:
            raise ValueError("Unrecognized construction schema")
        self.index += 1
        handler.send_response(200)
        handler.send_header("Content-Type", "application/x-ndjson")
        handler.send_header("Connection", "close")
        handler.end_headers()
        response = dict(model=body["model"], message=dict(role="assistant", content=content),
                        done=True, done_reason="stop", prompt_eval_count=0, eval_count=0)
        handler.wfile.write((json.dumps(response) + "\n").encode())
        return True


def export_reviews(directory, pairs, cases, destination, follow=False, ledger=None):
    """Audit the boundary between the scripted exchanges and native usage."""
    report = runpy.run_path(str(Path(__file__).with_name("report-local-ollama.py")))
    pending = {(split, key, variant, model, repeat)
               for split, key, variant, *_ in pairs for model in report["BASELINE"]
               for repeat in range(1, runner["REPETITIONS"] + 1)}
    rows, sessions, measurements = [], set(), []
    if ledger is not None:
        commit = directory.with_suffix(".sha").read_text().strip()
        if not re.fullmatch("[a-f0-9]{40}", commit) or not re.fullmatch("[a-zA-Z0-9][a-zA-Z0-9_-]*", directory.name):
            raise ValueError("Invalid measured review provenance")
    for record in report["read"](directory / "records.jsonl"):
        split, key, variant, model, repeat = identity = tuple(record[k] for k in
            ("split", "case", "variant", "model", "repetition"))
        if identity not in pending or not record["session"] or record["session"] in sessions:
            raise ValueError(f"Unexpected trial or reused session for {identity}")
        pending.remove(identity)
        sessions.add(record["session"])
        case, = [c for c in cases if c["case"] == key]
        calls = record["calls"]
        admitted = [r for r in record["requests"] if r["Admission"] == "admitted"]
        native = admitted[5:] if follow else admitted[5:6]
        if (not calls or len(native) != len(calls) or record.get("follow", False) is not follow
                or record["scriptedSteps"] != 5 or record["start"] != "cold" or record["expanded"]
                or record["maxCalls"] != 64 or record["maxSteps"] != 300
                or record["approved"] or record["executed"] or record["executionCalls"] or record["independentlyVerified"]
                or record["promptHash"] != hashlib.sha256(case["prompt"].encode()).hexdigest()
                or [r["Phase"] for r in admitted[:6]] != [
                    "construction_intent", "construction_implementation", "construction_discovery",
                    "construction_draft", "construction_draft", "construction_global_judge"]
                or any(r["EstimatedInputTokens"] > min(7999, r["InputLimit"]) for r in admitted)
                or any(r["InputTokens"] or r["OutputTokens"] for r in admitted[:5])
                or any((r["InputTokens"], r["OutputTokens"]) != (c["prompt_eval_count"], c["eval_count"])
                       or c["http"] != 200 or c["done_reason"] not in ("stop", "length")
                       or c.get("verdict") not in (None, "ok", "needs_change", "needs_context")
                       or c.get("verdict") and r["Phase"] not in ("construction_global_judge", "construction_local_judge")
                       for r, c in zip(native, calls))
                or record["compiled"] != record["finalReview"] or record["compiled"] != record["planGenerated"]
                or not record["compiled"] and record["independentPlanCheck"]
                or len(calls) == 1 and record["independentPlanCheck"] != (record["compiled"] and variant == "correct")
                or record["compiled"] and (native[-1]["Phase"] != "construction_global_judge"
                                           or calls[-1].get("verdict") != "ok" or calls[-1]["truncated"])):
            raise ValueError(f"Unmatched review or oracle for {identity}")
        metrics = report["metrics"]("review", dict(record, requests=native), report["BASELINE"][model])
        if ledger is not None:
            # Drop the entire scripted prefix, including its non-dispatched previews.
            first = next(i for i, request in enumerate(record["requests"]) if request is native[0])
            actual = dict(record, requests=record["requests"][first:], transitions=(record.get("transitions") or [])[first:])
            measurements.extend(dict(r, split=split, variant=variant) for r in report["requests"](directory.name, actual))
        if metrics["reportedCalls"] != len(calls):
            raise ValueError(f"Missing native usage for {identity}")
        rows.append(dict(split=split, case=key, variant=variant, model=model, repetition=repeat,
                         verdict=calls[0].get("verdict"), compiled=record["compiled"], independent=record["independentPlanCheck"],
                         scripted=5, native=len(calls), followupAdmitted=len(admitted) - 6,
                         followupRefused=sum(r["Admission"] == "rejected_before_dispatch" for r in record["requests"]),
                         diagnostics=metrics["diagnostics"], estimated=metrics["maxEstimate"], schemaBytes=metrics["MaxSchemaBytes"],
                         **{k: metrics[k] for k in ("inputTokens", "outputTokens", "truncated", "medianFirstTokenMs",
                                                    "planningMs", "cpuMs", "allocatedBytes", "peakMemoryBytes",
                                                    "swapBaselineBytes", "swapPeakBytes", "corrections")}))
        if ledger is not None:
            rows[-1].update(batch=directory.name, productionCommit=commit, independentPlanCheck=record["independentPlanCheck"],
                **{k: metrics[k] for k in ("start", "seed", "temperature", "digest", "effectiveContext", "profile",
                    "expanded", "planGenerated", "finalReview", "approved", "executed", "planningCalls", "totalEstimate")})
        if follow:
            attempts = [r for r in record["requests"] if r["Phase"] == "replan"]
            if (variant != "correct" and record["independentPlanCheck"] and
                    (metrics["globalReviews"] < 2 or not metrics.get("effectiveCorrections"))):
                raise ValueError(f"No effective correction and renewed review for {identity}")
            rows[-1].update(replans=sum(r["Admission"] == "admitted" for r in attempts),
                            firstRepairEstimate=attempts[0]["EstimatedInputTokens"] if attempts else None,
                            firstRepairAdmission=attempts[0]["Admission"] if attempts else None,
                            refusedRepairEstimate=max((r["EstimatedInputTokens"] for r in attempts
                                if r["Admission"] == "rejected_before_dispatch"), default=None),
                            reviews=metrics["globalReviews"], effectiveCorrections=metrics["effectiveCorrections"],
                            finalVerdict=calls[-1].get("verdict"))
    if pending:
        raise ValueError("Missing review repetitions")
    if ledger is not None:
        if ledger.exists() or ledger == destination:
            raise ValueError("Use a fresh, separate ledger")
        report["save"](ledger, measurements)
    with destination.open("x", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0].keys(), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("sets", nargs="+", choices=["A", "B", "C", "D"])
    parser.add_argument("--export", type=Path, help="Validate and export completed trials offline without dispatch")
    parser.add_argument("--export-calls", type=Path, help="Export native call measurements with --export and --follow")
    parser.add_argument("--follow", action="store_true", help="Forward ordinary planning follow-ups after the review")
    args = parser.parse_args()
    if args.export_calls and not (args.export and args.follow):
        parser.error("Use --export-calls only with --export and --follow")
    directory = args.directory.resolve()
    if runner["ROOT"] / "artifacts" not in directory.parents:
        parser.error("Use a fresh private directory under artifacts")
    cases = frozen("LocalComposition.json", "d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259")
    cases += frozen("LocalReadReview.json", "a76c93a28d91dcfefa0b1b282842fd36531e292cfc0fd59ca0dbd3e3b754d2d4")
    pairs = frozen("LocalReadPairs.json", "a85b7f8729623463a643e2fea9c3dc02f647b021ee0c881389bfc57c48d20b52")
    if "D" in args.sets:
        validation = frozen("LocalReadValidation.json", "00a841d43f951ac304d5e57082c1be55dfd8ea99fa3a38612dea8414c7026fa2")
        cases += validation
        pairs += [["D", c["case"], *variant] for c in validation for variant in c["variants"]]
    pairs = [p for p in pairs if p[0] in args.sets]
    if args.export:
        return export_reviews(directory, pairs, cases, args.export, args.follow, args.export_calls)
    directory.mkdir(mode=0o700)
    for repetition in range(1, runner["REPETITIONS"] + 1):
        for name, model in zip(("q4", "q36"), runner["native"]["MODELS"]):
            for split, key, variant, left, right in pairs:
                case, = [c for c in cases if c["case"] == key]
                path = directory / f"{key}-{variant}-{name}-{repetition}"
                test = dict(model=model, case=key, start="cold", repetition=repetition, split=split,
                            variant=variant, scriptedSteps=5, follow=args.follow, **runner["STABLE"])
                runner["run"](test, case["prompt"], path, directory.parent / (name + "-native.jsonl"),
                              pair=ReadPair(case, left, right, args.follow))


if __name__ == "__main__":
    main()
