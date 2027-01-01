"""Export allowlisted aggregate fields from isolated local qualifications, never prompt text or response bodies."""
import argparse
from collections import Counter
import csv
import json
import math
from pathlib import Path
import re
import runpy
import statistics

BASELINE = {
    "qwen4:35b-a3b-nvfp4": "3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0",
    "qwen3.6:35b": "0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba",
}
EVIDENCE = Path(__file__).resolve().parents[1] / "docs/evidence/planner-convergence"
prepare = runpy.run_path(str(Path(__file__).with_name("prepare-local-ollama.py")))
METRICS = """status phase planGenerated finalReview compiled approved executed independentlyVerified
obligationsSatisfied closedRequirements tasks contributions traceSteps publicResults corrections rollbacks consultations
repeatedStrategies planningMs executionMs executionCalls cpuMs peakMemoryBytes swapBaselineBytes swapPeakBytes
maxCalls maxSteps hostPeakBytes allocatedBytes modelCalls""".split()
COMPONENTS = frozenset("""construction_context diagnostics envelope evidence fragment instructions intent
interfaces mcp_contracts mcp_descriptors requirements response_schema review_context repair_context
numbered_source observation_meanings history validation_evidence""".split())


def components(request):
    totals = {}
    for part in request.get("Components", []):
        name = part["Component"] if part["Component"] in COMPONENTS else "other"
        pair = totals.setdefault(name, [0, 0])
        for i, key in enumerate(("SerializedBytes", "EstimatedTokens")):
            value = part.get(key, 0)
            if type(value) is not int or value < 0:
                raise ValueError("Invalid request component")
            pair[i] += value
    return json.dumps(totals, separators=(",", ":"), sort_keys=True)


def outcomes(changes):
    signals = {signal for change in changes or [] for signal in change.get("Signals", [])}
    return ("effective_correction" in signals, "intent_correction_accepted" in signals,
            "evidence_consultation" in signals, "checkpoint_accepted" in signals)



def read(path):
    return [json.loads(line) for line in path.read_text().splitlines()] if path.exists() else []


def ratio(a, b):
    return round(a / b, 3) if a is not None and b else None


def distribution(values):
    ordered = sorted(x for x in values if x is not None)
    if not ordered:
        return None, None
    return ordered[-1], ordered[math.ceil(0.95 * len(ordered)) - 1]


def frozen(name):
    with (EVIDENCE / name).open(newline="") as stream:
        return [r for r in csv.DictReader(stream) if r["profile"] == "off"]


def historical():
    calls = frozen("mac-ollama-calls.csv")
    for row in frozen("mac-ollama.csv"):
        wire, requests = [], []
        for c in calls:
            if any(row[key] != c[key] for key in ("case", "model", "start")):
                continue
            wire.append({k: int(v) if v.isdigit() else v for k, v in c.items()})
            requests.append(dict(Phase=c["phase"], Admission="admitted", EstimatedInputTokens=int(c["estimate"])))
        if row["rejectedEstimate"]:
            requests.append(dict(Phase=row["phase"], Admission="rejected_before_dispatch",
                                 EstimatedInputTokens=int(row["rejectedEstimate"])))
        if row["lastSchemaEstimate"]:
            requests[-1]["Components"] = [dict(Component="response_schema", EstimatedTokens=int(row["lastSchemaEstimate"]))]
        yield dict(row, calls=wire, requests=requests, maxCalls=64, maxSteps=300,
                   memoryPressure=[int(level) for level in row.get("memoryPressure", "").split("|") if level],
                   finalReview=row["planGenerated"], diagnostics=row["diagnostics"].split("|") if row["diagnostics"] else [])


def json_depth(text):
    """Peak container nesting in an incomplete stream, without recursive parsing."""
    depth = peak = 0
    quoted = escaped = False
    for char in text:
        if escaped:
            escaped = False
        elif quoted and char == "\\":
            escaped = True
        elif char == '"':
            quoted = not quoted
        elif not quoted and char in "[{":
            depth += 1
            peak = max(peak, depth)
        elif not quoted and char in "]}":
            depth = max(0, depth - 1)
    return peak


def periodic_tail(text):
    """Measure a short non-space cycle at a length stop, including a partial final copy."""
    for period in range(1, min(16, len(text) // 8) + 1):
        if any(c.isspace() for c in text[-period:]):
            break
        start = len(text) - period
        while start and text[start - 1] == text[start - 1 + period]:
            start -= 1
        length = len(text) - start
        if length >= max(32, 8 * period):
            return length
    return 0


def inspection_counts(inspections, calls):
    """Count selections, not equivalent invocations. Export no response values."""
    if len(inspections) != len(calls):
        raise ValueError("Missing or duplicate private inspections")
    selected = Counter()
    reviews = Counter()
    linked = visible = whitespace = periodic = depth = 0
    for inspection, call in zip(inspections, calls):
        response = inspection["response"]
        if call["truncated"]:
            visible += len(response)
            whitespace += sum(c.isspace() for c in response)
            periodic += periodic_tail(response)
            depth = max(depth, json_depth(response))
        elif call["schemaValid"] is True:
            proposal = json.loads(response)
            action = proposal.get("choiceV1", proposal)
            selected.update((action.get("binding") or {}).get("operationIds") or [])
            linked += isinstance((action.get("extension") or {}).get("bindings"), dict)
            if isinstance(action.get("decision"), dict):
                reviews[action["decision"].get("verdict")] += 1
    count = sum(selected.values())
    return dict(boundOperations=count, repeatedBoundOperations=count - len(selected),
                mostBindingsPerOperation=max(selected.values(), default=0), linkedDrafts=linked,
                truncatedVisibleChars=visible, truncatedWhitespaceChars=whitespace, truncatedPeriodicChars=periodic,
                truncatedMaxDepth=depth,
                reviewOk=reviews["ok"], reviewNeedsChange=reviews["needs_change"],
                reviewNeedsContext=reviews["needs_context"])


def trials(directory, inspect=False):
    records = read(directory / "records.jsonl")
    sessions = {record["session"] for record in records}
    for path in sorted(directory.glob("*/trial.jsonl")):
        result = json.loads(path.with_name("result.json").read_text())
        if result["session"] not in sessions:
            # One pre-upgrade recorder failed after delivery but before writing
            # the aggregate. Use only its own receipts, without another dispatch.
            records.append(dict(read(path)[0], **result, calls=read(path.with_name("calls.jsonl")), reconstructed=True))
        if inspect:
            record = next(r for r in records if r["session"] == result["session"])
            record["inspectionCounts"] = inspection_counts(read(path.with_name("private.jsonl")), record["calls"])
    if not records or len(records) != len(list(directory.glob("*/trial.jsonl"))):
        raise ValueError(f"Incomplete or duplicated trial receipts in {directory.name}")
    return records


def refusal(row, request):
    if request["Admission"] in ("admitted", "prepared"):
        return None
    if request["Admission"] != "rejected_before_dispatch":
        raise ValueError("Unexpected admission state")
    # The strict schema check precedes the input gate even when both fail.
    # Older receipts omit the phase limit. Consult their terminal diagnostic.
    code = (row["diagnostics"] or [None])[-1] if request is row["requests"][-1] else None
    if code == "MODEL_SCHEMA_INVALID":
        return "schema"
    if code == "MODEL_INPUT_LIMIT" or request["EstimatedInputTokens"] > min(7999, request.get("InputLimit", 7999)):
        return "input"
    return "other"


def wire_receipts(row):
    """Match extra completed HTTP attempts only when identical body and final usage prove attribution."""
    calls = row["calls"]
    if sum(q["Admission"] == "admitted" for q in row["requests"]) == len(calls):
        return row
    requests, changes, index = [], [], 0
    transitions = row["transitions"]
    if len(transitions) != len(row["requests"]):
        raise ValueError("Missing request transitions")
    for request, transition in zip(row["requests"], transitions):
        if request["Admission"] == "admitted":
            while index < len(calls):
                call = calls[index]
                index += 1
                if (call.get("prompt_eval_count"), call.get("eval_count")) == (request["InputTokens"], request["OutputTokens"]):
                    break
                if (call.get("http") != 200 or call.get("done_reason") != "stop" or index == len(calls)
                        or not call.get("sha256") or call["sha256"] != calls[index]["sha256"]):
                    raise ValueError("Unmatched transport receipt")
                requests.append(dict(request, Result="prior_completed_http_attempt", Reissued=False))
                changes.append(None)
            else:
                raise ValueError("Missing HTTP attempt")
        requests.append(request)
        changes.append(transition)
    if index != len(calls):
        raise ValueError("Extra HTTP attempt")
    return dict(row, requests=requests, transitions=changes)


def metrics(batch, row, digest, phased=False, thinking=False):
    requests, calls = row["requests"], row["calls"]
    admitted = [q for q in requests if q["Admission"] == "admitted"]
    rejected = [q for q in requests if q["Admission"] == "rejected_before_dispatch"]
    if len(admitted) != len(calls) or any(q["EstimatedInputTokens"] > min(7999, q.get("InputLimit", 7999)) for q in admitted):
        raise ValueError(f"Unmatched or oversized admission in {batch}")
    if bool(row.get("thinking")) != thinking or phased and thinking:
        raise ValueError("Unexpected thinking profile")
    if row.get("digest", digest) != digest or bool(row.get("phased")) != phased or row.get("navigationLow"):
        raise ValueError("Unexpected deployment or profile")
    for request, call in zip(admitted, calls):
        toggle = row["model"] == "qwen3.6:35b"
        expected = (True if toggle else "low") if thinking else False
        if phased:
            if request["Phase"] in ("construction_draft", "construction_local_judge"):
                expected = True if toggle else "low"
            if request["Phase"] in ("replan", "construction_global_judge"):
                expected = True if toggle else "high"
        if call.get("think") not in (expected, str(expected)):
            raise ValueError("Unexpected per-call reasoning effort")
    if row.get("effectiveContext", 32768) != 32768:
        raise ValueError("Unexpected loaded context")
    pressure = row.get("memoryPressure", [])
    if not isinstance(pressure, list) or any(type(level) is not int or level < 0 for level in pressure):
        raise ValueError("Unexpected memory pressure sample")
    reasons = [refusal(row, q) for q in rejected]
    codes = row["diagnostics"]
    failure = row.get("verificationFailure") or ""
    if not all(re.fullmatch("[A-Z0-9_]+", code) for code in codes) or not re.fullmatch(r"([a-z]+/[a-zA-Z0-9_]+)?", failure):
        raise ValueError("Unexpected diagnostic")
    result = dict(batch=batch, case=row["case"], model=row["model"], digest=digest, start=row["start"],
                  profile="phased" if phased else "thinking" if thinking else "off", effectiveContext=32768, contextSource="trial" if row.get("effectiveContext") else "control",
                  reconstructed=bool(row.get("reconstructed")), expanded=bool(row.get("expanded")),
                  memoryPressure="|".join(map(str, sorted(set(pressure)))),
                  **{key: row.get(key) for key in METRICS})
    repeats = [i for i in range(1, len(calls)) if calls[i]["sha256"] == calls[i - 1]["sha256"]]
    result.update(diagnostics="|".join(codes), verificationFailure=failure, repeatedDiagnostics=len(codes)-len(set(codes)),
                  admittedDecisions=sum(q.get("Result") != "prior_completed_http_attempt" for q in admitted),
                  planningCalls=len(calls), callsPerTask=ratio(len(calls), int(row["tasks"])),
                  tasksPerContribution=ratio(int(row["tasks"]), row.get("contributions")),
                  repeatedBodies=len(repeats), repeatMs=sum(calls[i]["elapsedMs"] for i in repeats),
                  prepared=sum(q["Admission"] == "prepared" for q in requests),
                  refusals=len(rejected), inputRefusals=reasons.count("input"), schemaRefusals=reasons.count("schema"),
                  otherRefusals=reasons.count("other"), refusedEstimate=max((q["EstimatedInputTokens"] for q in rejected), default=None),
                  truncated=sum(c["truncated"] in (True, "True") for c in calls),
                  invalidSchemas=sum(c.get("schemaValid") in (False, "False") for c in calls),
                  localReviews=sum(q["Phase"] == "construction_local_judge" for q in admitted),
                  globalReviews=sum(q["Phase"] == "construction_global_judge" for q in admitted))
    reported = [c for c in calls if all(type(c.get(field)) is int for field in
                ("prompt_eval_count", "eval_count", "prompt_eval_duration", "eval_duration"))]
    result["reportedCalls"] = len(reported)
    for label, field in (("input", "prompt_eval"), ("output", "eval")):
        total = sum(c[field + "_count"] for c in reported)
        result[label + "Tokens"] = total
        result[label + "TokensPerSec"] = ratio(total * 10**9, sum(c[field + "_duration"] for c in reported))
    result["modelTokens"] = result["inputTokens"] + result["outputTokens"]
    ttft = [c["firstTokenMs"] for c in calls if c.get("firstTokenMs") != "" and c.get("firstTokenMs") is not None]
    result["medianFirstTokenMs"] = statistics.median(ttft) if ttft else None
    result["totalEstimate"] = sum(q["EstimatedInputTokens"] for q in admitted)
    result["maxEstimate"], result["p95Estimate"] = distribution(q["EstimatedInputTokens"] for q in admitted)
    result["maxActualInput"], result["p95ActualInput"] = distribution(c["prompt_eval_count"] for c in reported)
    schemas = [next((c for c in q.get("Components", []) if c["Component"] == "response_schema"), {}) for q in requests]
    for status, prefix in (("admitted", ""), ("rejected_before_dispatch", "refused")):
        selected = [s for q, s in zip(requests, schemas) if q["Admission"] == status]
        result[prefix + "MaxSchemaEstimate"], result[prefix + "P95SchemaEstimate"] = distribution(s.get("EstimatedTokens") for s in selected)
        result[prefix + "MaxSchemaBytes"] = max((s["SerializedBytes"] for s in selected if "SerializedBytes" in s), default=None)
        result[prefix + "SchemaSamples"] = sum(bool(s) for s in selected)
    transitions = row.get("transitions")
    if transitions:
        flags = [outcomes(changes) for changes in transitions]
        result["equivalentReadCheckpoints"] = sum(any("equivalent_read" in (c.get("Signals") or []) for c in changes or [])
                                                  for changes in transitions)
        result["effectivePatches"] = sum(patch for patch, *_ in flags)
        result["acceptedIntentCorrections"] = sum(intent for _, intent, *_ in flags)
        result["effectiveCorrections"] = sum(patch or intent for patch, intent, *_ in flags)
        result["nonproductiveCalls"] = sum(bool(changes) and changes[-1]["NonProductiveModelCalls"] > 0
                                           for changes in transitions)
    result["callsPerVerifiedTask"] = ratio(len(calls), int(row["traceSteps"])) if row.get("independentlyVerified") is True else None
    if requests and all("Reissued" in q for q in requests):
        result["reissuedCalls"] = sum(q["Reissued"] for q in admitted)
    result["allRepeatedBodies"] = len(calls) - len({c["sha256"] for c in calls})
    result.update(prepare["sampling"](row))
    return result


def requests(batch, row):
    index = 0
    profile = prepare["sampling"](row)
    for position, request in enumerate(row["requests"]):
        changes = (row.get("transitions") or [None] * len(row["requests"]))[position]
        patch, intent, consultation, checkpoint = outcomes(changes)
        admitted = request["Admission"] == "admitted"
        call = row["calls"][index] if admitted else {}
        schema = next((c for c in request.get("Components", []) if c["Component"] == "response_schema"), {})
        repeat = admitted and index > 0 and call["sha256"] == row["calls"][index-1]["sha256"]
        yield dict(batch=batch, case=row["case"], model=row["model"], start=row["start"],
                   call=index + 1 if admitted else None, phase=request["Phase"], admission=request["Admission"],
                   refusal=refusal(row, request), result=request.get("Result") or call.get("result"), estimate=request["EstimatedInputTokens"],
                   bytes=request.get("CompleteRequestBytes"), limit=request.get("InputLimit"),
                   localInput=request.get("LocalInputTokens"), schemaEstimate=schema.get("EstimatedTokens"), schemaBytes=schema.get("SerializedBytes"),
                   repeat=repeat, input=call.get("prompt_eval_count"), output=call.get("eval_count"),
                   firstTokenMs=call.get("firstTokenMs"), elapsedMs=call.get("elapsedMs"),
                   truncated=call.get("truncated"), schemaValid=call.get("schemaValid"),
                   visibleChars=call.get("visibleChars"), thinkingChars=call.get("thinkingChars"),
                   nativeBytes=call.get("nativeBytes"), generationNs=call.get("eval_duration"),
                   prefillNs=call.get("prompt_eval_duration"), outputReserve=request.get("IssuedOutputTokens"),
                   outputLimit=(call.get("options") or {}).get("num_predict"), effort=call.get("think"), reissued=request.get("Reissued"),
                   patchAccepted=patch, intentCorrected=intent, evidenceRead=consultation, checkpoint=checkpoint,
                   equivalentRead=any("equivalent_read" in (c.get("Signals") or []) for c in changes or []),
                   componentBytesAndTokens=components(request), **profile)
        index += admitted


def save(output, rows):
    fields = list(dict.fromkeys(k for row in rows for k in row))
    with output.open("w", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=fields, lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def export(root, batches, output, measured=False, phased=False, generic=False, thinking=False, inspect=False):
    holdouts = {}
    if generic:
        if not measured or phased or thinking:
            raise ValueError("Holdouts require a separate measured report with thinking off")
        holdouts = {case["case"]: case for case in prepare["manifest"](True)["cases"]}
    if (phased or thinking) and not measured:
        raise ValueError("Reasoning trials require a separate measured report")
    identities = [read(root / f"{tag}-native.jsonl")[0] for tag in ("q4", "q36")]
    digests = {item["model"]: item["digest"] for item in identities}
    if digests != BASELINE:
        raise ValueError("The installed deployments do not match the frozen baseline")
    for model in digests:
        loaded = [m for name in ("q4", "q36") for control in read(root / f"{name}-native.jsonl")
                  for m in control.get("loaded", []) if m["digest"] == digests[model]]
        if not loaded or any(m["context_length"] != 32768 for m in loaded):
            raise ValueError("Missing or conflicting native controls")
    data = list(historical())
    keys = {(r["case"], r["model"], r["start"]): r["promptHash"] for r in data}
    if len(keys) != 44:
        raise ValueError("Expected the original cold/warm pairs")
    rows = [metrics("baseline", r, digests[r["model"]]) for r in data]
    calls = [q for r in data for q in requests("baseline", r)]
    if measured:
        rows, calls = [], []
        irregular = {item["case"]: item for item in prepare["manifest"]()["cases"] if "changes" in item.get("oracle", {})}
        keys.update({(case, model, start): item["templateSha256"] for case, item in irregular.items()
                     for model in digests for start in ("warm", "cold")})
    sessions = set()
    for batch in batches:
        if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]*", batch) or batch == "baseline":
            raise ValueError("Use simple batch names directly under the run root")
        commit = (root / f"{batch}.sha").read_text().strip() if measured else None
        if measured and not re.fullmatch("[a-f0-9]{40}", commit):
            raise ValueError("Missing or invalid production commit")
        records = trials(root / batch, inspect)
        if any("repetition" in r for r in records):
            if not measured:
                raise ValueError("Use a separate measured report for controlled repetitions")
            prepare["check_repetitions"](records)
        for record in records:
            key = record["case"], record["model"], record["start"]
            if generic:
                prepare["validate_holdout"](record, holdouts[record["case"]])
            if (not generic and record["promptHash"] != keys[key]) or record["session"] in sessions:
                raise ValueError("Changed prompt or reused session")
            sessions.add(record["session"])
            if measured:
                if record["case"] in irregular:
                    prepare["score"](record, irregular[record["case"]])
                record = wire_receipts(record)
            trial = metrics(batch, record, digests[record["model"]], phased, thinking)
            if inspect:
                trial.update(record["inspectionCounts"])
            if generic:
                trial["independentPlanCheck"] = record["independentPlanCheck"]
                if record.get("clarificationCheck") is not None:
                    if type(record["clarificationCheck"]) is not bool or record["clarificationCheck"] and (
                            record["status"] != "clarification" or record["planGenerated"]):
                        raise ValueError("Invalid clarification check")
                    trial["clarificationCheck"] = record["clarificationCheck"]
            if commit:
                trial["productionCommit"] = commit
                if record.get("structuralMatch") is not None:
                    if type(record["structuralMatch"]) is not bool:
                        raise ValueError("Invalid draft check")
                    trial["structuralMatch"] = record["structuralMatch"]
                code = record.get("firstDiagnostic")
                if code and not re.fullmatch(r"[A-Z0-9_]+", code):
                    raise ValueError("Invalid diagnostic code")
                trial.update(firstDiagnostic=code, firstDiagnosticCall=record.get("firstDiagnosticCall"))
            rows.append(trial)
            calls.extend(requests(batch, record))
    save(output, rows)
    save(output.with_name(output.stem + "-calls.csv"), calls)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("batches", nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--measured", action="store_true", help="Export only named batches with commit sidecars")
    parser.add_argument("--thinking", action="store_true")
    parser.add_argument("--phased", action="store_true", help="Require a separate validated reasoning profile")
    parser.add_argument("--generic", action="store_true", help="Export the separate isolated planning holdouts")
    parser.add_argument("--inspection-counts", action="store_true", help="Require --inspect receipts and count selections, whitespace and periodic tails")
    args = parser.parse_args()
    export(args.root, args.batches, args.output, args.measured, args.phased, args.generic, args.thinking, args.inspection_counts)
