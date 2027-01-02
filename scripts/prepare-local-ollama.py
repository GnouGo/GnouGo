"""Prepare paired Ollama runs or score exported records. No network or provider access."""
import argparse
import hashlib
import json
import math
import re
from pathlib import Path
import runpy
import statistics

natural = runpy.run_path(str(Path(__file__).with_name("prepare-planner-qualification.py")))
MODELS = ("qwen4:35b-a3b-nvfp4", "qwen3.6:35b")
STABLE = dict(seed=42, temperature=0)
REPETITIONS = 5
SIZES = (1, 5, 10, 20, 50, 100, 250, 500)
COUNTS = ("obligationsSatisfied", "publicResults", "tasks", "corrections", "rollbacks", "consultations",
          "planningMs", "executionMs", "peakMemoryBytes", "swapPeakBytes")
CALL_METRICS = ("prompt_eval_count", "prompt_eval_duration", "eval_count", "eval_duration", "firstTokenMs")
CHECKS = ("planGenerated", "approved", "executed", "independentlyVerified")


def fingerprint(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def synthetic(n):
    prompt = (f"Start with integer zero. Perform exactly {n} successive additions. "
              "At step i, starting at 1, add i to the immediately preceding result. "
              "Keep each addition as a distinct auditable task. Return the final integer as total. "
              "Use only deterministic local computations. No files, tools, services or model calls during execution.")
    return dict(case=f"sum-{n}", naturalTemplate=prompt, templateSha256=natural["digest"](prompt.encode()),
                verification=["Check each operand and predecessor in the trace and the independent closed-form result."],
                oracle=dict(tasks=n, total=n * (n + 1) // 2))


def irregular():
    path = Path(__file__).resolve().parents[1] / "tests/GnOuGo.Agent.Planning.Benchmark/LocalIrregular.json"
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != "7a1418f63fec18372bbbb35826a75050944c6a2cc85baa4a71c46b8db179e7a0":
        raise ValueError("Frozen irregular operations changed")
    for item in json.loads(data):
        prompt = item["prompt"]
        terms = prompt.splitlines()[1].split()
        if not all(re.fullmatch(r"[+-][1-9][0-9]*", t) for t in terms):
            raise ValueError("Expected explicit operations")
        steps = list(map(int, terms))
        if item["case"] != f"irregular-{len(steps)}" or sum(steps) != item["total"]:
            raise ValueError("Invalid fixture")
        yield dict(case=item["case"], naturalTemplate=prompt, templateSha256=natural["digest"](prompt.encode()),
                   oracle=dict(tasks=len(steps), changes=steps, total=item["total"]))


def verify_operations(record, case):
    if record.get("promptHash") != case["templateSha256"] or not record.get("compiled"):
        raise ValueError("Unbound operation evidence")
    operations = record.get("operations")
    if type(operations) is not list or len(operations) != case["oracle"]["tasks"]:
        raise ValueError("Incomplete operations")
    expected, ids, previous, total = [], set(), None, 0
    for op, delta in zip(operations, case["oracle"]["changes"]):
        if (not isinstance(op.get("id"), str) or not op["id"] or op["id"] in ids or
                op["operator"] != ("add" if delta > 0 else "subtract") or
                type(op["operand"]) is not int or op["operand"] != abs(delta) or op["from"] != previous or
                (previous is None and (type(op["seed"]) is not int or op["seed"] != 0 or op["port"] is not None)) or
                (previous is not None and (op["seed"] is not None or op["port"] != "result"))):
            raise ValueError("Unexpected operation or binding")
        previous = op["id"]
        ids.add(previous)
        total += delta
        expected.append(total)
    return expected


def holdouts():
    source = Path(__file__).resolve().parents[1] / "tests/GnOuGo.Agent.Planning.Benchmark/LocalGeneralization.json"
    data = source.read_bytes()
    if hashlib.sha256(data).hexdigest() != "334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2":
        raise ValueError("Frozen holdouts changed")
    composition = source.with_name("LocalComposition.json").read_bytes()
    if hashlib.sha256(composition).hexdigest() != "d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259":
        raise ValueError("Frozen composition cases changed")
    transfer = source.with_name("LocalTransfer.json").read_bytes()
    if hashlib.sha256(transfer).hexdigest() != "b43f822743fc43433c750040e34d638d17dcd7f412f0d34eeba5981f9a77f28f":
        raise ValueError("Frozen transfer cases changed")
    chains = source.with_name("LocalReadChains.json").read_bytes()
    if hashlib.sha256(chains).hexdigest() != "3eac0faf4de351daa1e19da2b82155541e301e8ccd36964114bc1eaa7f755bf1":
        raise ValueError("Frozen read chains changed")
    keys = source.with_name("LocalReadKeys.json").read_bytes()
    if hashlib.sha256(keys).hexdigest() != "3366167b2f5019e62c82809b3d5d026955d3d3de54ffb3ea90ef2ea5cf371806":
        raise ValueError("Frozen read keys changed")
    alternatives = source.with_name("LocalReadAlternatives.json").read_bytes()
    if hashlib.sha256(alternatives).hexdigest() != "c46c365f8ac10e292fe1686d31a72feb42dfe37fef402259dc1b02ca14e4f9c6":
        raise ValueError("Frozen read alternatives changed")
    workflows = source.with_name("LocalWorkflowTrials.json").read_bytes()
    if hashlib.sha256(workflows).hexdigest() != "fe119f66dc06983b4e16d1cd3e7f274aa21e30d586ae8a889658afda5477c5e1":
        raise ValueError("Frozen workflow tests changed")
    reserved = source.with_name("LocalReservedWorkflows.json").read_bytes()
    if hashlib.sha256(reserved).hexdigest() != "ffac73fd74d037a6a86ce4453fbbb38a0a2d103acb40d3c0ad9f1eb8dc447228":
        raise ValueError("Frozen reserved workflows changed")
    sealed = source.with_name("LocalSealedWorkflows.json").read_bytes()
    if hashlib.sha256(sealed).hexdigest() != "1eb7f6ac9bf664fd4d78837f13aa7b967f94899b874148a607e887e65e4fef9c":
        raise ValueError("Frozen sealed workflows changed")
    return [dict(case=item["case"], naturalTemplate=item["prompt"], templateSha256=natural["digest"](item["prompt"].encode()),
                 fixtureHash=fingerprint(item), planningOnly=True) for item in [*json.loads(data), *json.loads(composition), *json.loads(transfer), *json.loads(chains), *json.loads(keys), *json.loads(alternatives), *json.loads(workflows), *json.loads(reserved), *json.loads(sealed)]]


def manifest(generic=False):
    if generic:
        cases = holdouts()
    else:
        cases = natural["prepare"](json.loads(natural["CASES"].read_text(encoding="utf-8")))["cases"]
        cases.extend(synthetic(n) for n in SIZES)
        cases.extend(irregular())
    for case in cases:
        case["caseHash"] = fingerprint(case)
    phases = {name: dict(Reasoning=effort, TargetInputTokens=target, MaxInputTokens=ceiling, OutputTokens=output)
              for name, effort, target, ceiling, output in (
                  ("Navigation", "none", 3000, 6000, 8192), ("Draft", "low", 6000, 7999, 8192),
                  ("Review", "low", 4000, 7999, 2048))}
    phases.update(ReplanReasoning="high", GlobalReviewReasoning="high")
    return dict(dispatch=False, endpoint="http://127.0.0.1:11434", cloud=False, parallel=1, loadedModels=1,
                requestedContext=32768, plannerMaxEstimatedInput=7999, models=MODELS,
                proposedSettings=dict(TypedWorkflowPlanning=dict(PhasePolicy=phases)),
                unverifiedOverrides={"ollama/" + model: dict(Id=model, ContextWindowTokens=None,
                    MaxInputTokens=None, MaxOutputTokens=None, Capabilities=dict(SupportsStructuredOutput=None,
                    SupportsTools=None, SupportsStreaming=None, SupportsReasoningEffort=None,
                    SupportedReasoningEfforts=None), Pricing=None) for model in MODELS},
                cases=cases, runOrder=[dict(case=case["case"], caseHash=case["caseHash"], model=model, start=start)
                                     for i, case in enumerate(cases) for model in MODELS[::1 if i % 2 == 0 else -1]
                                     for start in ("cold", "warm")])


def number(value):
    if type(value) not in (int, float) or not math.isfinite(value) or value < 0:
        raise ValueError(f"Expected a non-negative measurement, received {value!r}")
    return value


def validate_holdout(record, case):
    if (record.get("caseHash") != case["caseHash"] or record.get("promptHash") != case["templateSha256"] or
            any(record.get(field) is not False for field in ("approved", "executed", "independentlyVerified", "expanded")) or
            record.get("executionCalls") != 0 or any(call["stage"] != "planning" for call in record["calls"]) or
            type(record.get("independentPlanCheck")) is not bool or
            record["independentPlanCheck"] and not all(record.get(field) is True for field in ("planGenerated", "finalReview", "compiled"))):
        raise ValueError("Invalid planning-only holdout")


def score(record, case):
    if case.get("planningOnly"):
        validate_holdout(record, case)
    if record["caseHash"] != case["caseHash"]:
        raise ValueError("Case identity mismatch")
    result = {key: record[key] for key in ("case", "caseHash", "model", "start", "memoryPressure", *CHECKS)}
    if any(type(result[key]) is not bool for key in CHECKS):
        raise ValueError("Explicit Boolean outcomes required")
    if result["independentlyVerified"] and not all(result[key] for key in CHECKS):
        raise ValueError("Verification requires plan, approval and execution")
    if result["executed"] and not (result["planGenerated"] and result["approved"]):
        raise ValueError("Execution without an approved plan")
    for key in COUNTS:
        result[key] = number(record[key]) if record.get(key) is not None else None
    calls = record["calls"]
    if not isinstance(calls, list) or any(row["stage"] not in ("planning", "execution") for row in calls):
        raise ValueError("Expected calls with a planning or execution stage")
    for stage in ("planning", "execution"):
        result[stage + "Calls"] = sum(row["stage"] == stage for row in calls)
    if "oracle" in case and result["independentlyVerified"]:
        expected = (verify_operations(record, case) if "changes" in case["oracle"] else
                    [i * (i + 1) // 2 for i in range(1, case["oracle"]["tasks"] + 1)])
        if (record.get("trace") != expected or any(type(v) is not int for v in record["trace"]) or
                result["tasks"] != case["oracle"]["tasks"] or result["executionCalls"] or
                type(record.get("total")) is not int or record["total"] != case["oracle"]["total"]):
            raise ValueError("Synthetic trace or output mismatch")
    for row in calls:
        for key in CALL_METRICS:
            if row.get(key) is not None:
                number(row[key])
        if any(row.get(k) is not None and type(row[k]) is not bool for k in ("schemaValid", "truncated")):
            raise ValueError("Expected Boolean response checks")

    def total(key):
        if not calls or any(row.get(key) is None for row in calls):
            return None
        return sum(row[key] for row in calls)

    for prefix, label in (("prompt_eval", "prefill"), ("eval", "generation")):
        tokens = total(prefix + "_count")
        duration = total(prefix + "_duration")
        result[label + "Tokens"] = tokens
        result[label + "TokensPerSecond"] = tokens * 1e9 / duration if tokens is not None and duration else None
    result["tokens"] = (result["prefillTokens"] + result["generationTokens"]
                        if None not in (result["prefillTokens"], result["generationTokens"]) else None)
    first = [row["firstTokenMs"] for row in calls if row.get("firstTokenMs") is not None]
    checked = [row["schemaValid"] for row in calls if row.get("schemaValid") is not None]
    result.update(medianFirstTokenMs=statistics.median(first) if first else None, firstTokenSamples=len(first),
                  schemaChecks=len(checked), schemaCompliance=sum(checked) / len(checked) if checked else None,
                  truncated=total("truncated"))
    return result


def sampling(record):
    """Only credit the controlled profile if every native dispatch matches it."""
    if not any(k in record for k in (*STABLE, "repetition")):
        if any("seed" in (c.get("options") or {}) for c in record["calls"]):
            raise ValueError("Missing controlled trial metadata")
        return {}
    repetition = record.get("repetition")
    if type(repetition) is not int or not 1 <= repetition <= REPETITIONS or not record.get("calls"):
        raise ValueError("Invalid controlled repetition")
    for row in [record, *(c.get("options") or {} for c in record["calls"])]:
        if any(type(row.get(k)) is not int or row[k] != v for k, v in STABLE.items()):
            raise ValueError("Unmatched native sampling options")
    return dict(repetition=repetition, **STABLE)


def check_repetitions(records):
    seen = {}
    for row in records:
        profile = sampling(row)
        key = row["case"], row["model"], row["start"]
        repeats = seen.setdefault(key, set())
        if not profile or profile["repetition"] in repeats:
            raise ValueError("Duplicate or uncontrolled repetition")
        repeats.add(profile["repetition"])
    if any(len(repeats) != REPETITIONS for repeats in seen.values()):
        raise ValueError("Incomplete controlled repetitions")


def compare(plan, records):
    cases = {case["case"]: case for case in plan["cases"]}
    records = list(records)
    stable = any("repetition" in r for r in records)

    def key(row):
        return (row["case"], row["model"], row["start"]) + ((row["repetition"],) if stable else ())

    missing = {key(dict(row, repetition=i)) for row in plan["runOrder"]
               for i in range(1, (REPETITIONS if stable else 1) + 1)}
    rows = []
    for record in records:
        profile = sampling(record)
        if stable != bool(profile) or key(record) not in missing:
            raise ValueError("Duplicate or unknown run")
        missing.remove(key(record))
        rows.append(dict(score(record, cases[record["case"]]), **profile))
    return dict(dispatch=False, measured=sorted(rows, key=key), missing=sorted(missing))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--records", type=Path, help="Local JSONL records, one per model, case and start mode")
    parser.add_argument("--generic", action="store_true", help="Use the separate planning-only holdout manifest")
    args = parser.parse_args()
    plan = manifest(args.generic)
    if args.records:
        with args.records.open(encoding="utf-8") as lines:
            plan = compare(plan, (json.loads(line) for line in lines if line.strip()))
    print(json.dumps(plan, indent=2, ensure_ascii=False, allow_nan=False))
