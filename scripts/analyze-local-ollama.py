"""Recompute calibration and matched outcomes from allowlisted public CSVs only."""
import argparse
from collections import Counter, defaultdict
import csv
import json
import math
from pathlib import Path
import statistics

EVIDENCE = Path(__file__).resolve().parents[1] / "docs/evidence/planner-convergence"
HISTORY = ("incremental", "generic", "generic-holdouts", "decisions", "decisions-reason",
           "composition", "composition-controls", "provenance", "provenance-controls")
METRICS = """admittedDecisions planningCalls inputTokens outputTokens totalEstimate corrections effectiveCorrections
refusals inputRefusals schemaRefusals truncated invalidSchemas repeatedStrategies allRepeatedBodies
boundOperations repeatedBoundOperations linkedDrafts equivalentReadCheckpoints truncatedVisibleChars truncatedWhitespaceChars
reviewOk reviewNeedsChange reviewNeedsContext
planningMs executionMs cpuMs allocatedBytes""".split()


def read(path):
    with path.open(newline="", encoding="utf-8") as stream:
        return list(csv.DictReader(stream))


def stats(series):
    data = sorted(series)
    if not data:
        return None
    def percentile(p):
        return round(data[math.ceil(p * len(data) / 100) - 1], 4)
    return dict(n=len(data), p05=percentile(5), median=round(statistics.median(data), 4),
                p95=percentile(95), p99=percentile(99), maximum=percentile(100))


def groups(rows, *columns):
    grouped = defaultdict(list)
    for row in rows:
        grouped["/".join(row[c] for c in columns)].append(row)
    return grouped


def family(case):
    if case.startswith("sum-"):
        return "arithmetic"
    if case in ("amazon", "deckcraft", "code-local"):
        return "business"
    return "composition" if case.startswith(("relay-", "dev-", "blind-")) else "other"


def calibration(rows, detail=False):
    sent = [r for r in rows if r["admission"] == "admitted"]
    measured = [r for r in sent if r["estimate"] and int(r["input"] or 0) > 0]
    complete = [r for r in measured if r["schemaEstimate"]]
    result = dict(admissions=dict(Counter(r["admission"] for r in rows)), missing=len(sent) - len(measured))
    def summarize(data, shadow=False):
        actual = [int(r["input"]) for r in data]
        estimates = [int(r["estimate"]) - (int(r["schemaEstimate"]) if shadow else 0) for r in data]
        errors = [e - a for e, a in zip(estimates, actual)]
        return dict(ratio=stats(e / a for e, a in zip(estimates, actual)), error=stats(errors),
                    undercounts=sum(d < 0 for d in errors), maxAbs=max(map(abs, errors), default=None))
    result["original"] = summarize(measured)
    result["shadow"] = summarize(complete, True)
    schema = sum(int(r["schemaEstimate"]) for r in complete)
    for key, data in (("lowerBoundShare", measured), ("measuredShare", complete)):
        total = sum(int(r["estimate"]) for r in data)
        result[key] = round(schema / total, 6) if total else None
    if detail:
        result["complete"] = summarize(complete)
        result["distributions"] = {key: stats(int(r[key]) for r in sent if r.get(key)) for key in
            ("estimate", "input", "output", "bytes", "schemaEstimate", "schemaBytes", "firstTokenMs", "elapsedMs")}
        parts = [json.loads(r["componentBytesAndTokens"]) for r in measured if r.get("componentBytesAndTokens")]
        result["componentRows"] = len(parts)
        result["components"] = {name: dict(bytes=stats(p[name][0] for p in parts if name in p),
            estimate=stats(p[name][1] for p in parts if name in p)) for name in sorted(set().union(*parts))}
        result["promptBytes"] = stats(sum(pair[0] for name, pair in p.items()
            if name not in ("response_schema", "envelope")) for p in parts)
        lengths = [r for r in sent if r.get("truncated") == "True"]
        result["lengthStops"] = dict(calls=len(lengths), tokens=sum(int(r["output"] or 0) for r in lengths),
            total=sum(int(r["output"] or 0) for r in sent))
        result["rejections"] = dict(Counter(r["phase"] for r in rows if r["admission"] == "rejected_before_dispatch"))
        result["overLimit"] = sum(int(r["estimate"]) > min(7999, int(r.get("limit") or 7999)) for r in sent)
    return result


def rates(outcomes):
    n, k = len(outcomes), sum(outcomes)
    if not n:
        return None
    p, z = k / n, 1.959964
    center = p + z*z / (2*n)
    radius = z * math.sqrt((p * (1-p) + z*z / (4*n)) / n)
    return dict(successes=k, trials=n, wilson95=[round((center + d) / (1 + z*z/n), 4) for d in (-radius, radius)])


def success(r):
    if r["case"] in ("amazon", "deckcraft", "code-local"):
        return None
    return r["independentlyVerified" if r["case"].startswith("sum-") else "independentPlanCheck"] == "True"


def results(rows):
    checked = [(r, success(r)) for r in rows if success(r) is not None]
    return dict(generated=rates([r["planGenerated"] == "True" for r in rows]),
        compiled=rates([r["compiled"] == "True" for r in rows]),
        finalReview=rates([r["finalReview"] == "True" for r in rows]),
        executed=rates([r["executed"] == "True" for r in rows if r["case"].startswith("sum-")]),
        independent=rates([ok for _, ok in checked]),
        falseAccepted=sum(r["compiled"] == "True" and not ok for r, ok in checked),
        verifiedAfterChange=sum(ok and int(r["effectiveCorrections"] or 0) > 0 for r, ok in checked),
        totals={k: sum(int(r[k]) for r in rows) if all(r.get(k) for r in rows) else None for k in METRICS},
        distributions={k: stats(int(r[k]) for r in rows if r.get(k)) for k in
            ("planningMs", "executionMs", "cpuMs", "allocatedBytes", "peakMemoryBytes", "hostPeakBytes", "swapPeakBytes")})


def paired(before, after):
    def identify(rows):
        index = {(r["case"], r["start"], r["model"], r["digest"], r["profile"], r["expanded"]): r for r in rows}
        if len(index) != len(rows):
            raise ValueError("Duplicate paired condition")
        return index
    left, right = identify(before), identify(after)
    if left.keys() != right.keys():
        raise ValueError("Unmatched cases")
    def passed(r):
        return success(r) if success(r) is not None else r["compiled"] == "True"
    both = [key for key, r in left.items() if passed(r) and passed(right[key])]
    def delta(keys):
        return {k: sum(int(right[key][k]) - int(left[key][k]) for key in keys)
                for k in METRICS if keys and all(right[key].get(k) and left[key].get(k) for key in keys)}
    return dict(n=len(left), both=len(both), gain=sum(not passed(r) and passed(right[k]) for k, r in left.items()),
        loss=sum(passed(r) and not passed(right[k]) for k, r in left.items()),
        delta=delta(left.keys()), bothDelta=delta(both))


def provenance():
    rows, calls = [], []
    for stem in ("mac-provenance", "mac-provenance-controls"):
        rows.extend(read(EVIDENCE / (stem + ".csv")))
        calls.extend(read(EVIDENCE / (stem + "-calls.csv")))
    final = {r["batch"] for r in rows if r["productionCommit"].startswith("96d1e98b")}
    selected = [r for r in calls if r["batch"] in final]
    return dict(last=calibration(selected, True),
        globalReview=stats(int(r["estimate"]) for r in selected
            if r["phase"] == "construction_global_judge" and r["admission"] == "admitted"),
        rejectedRepairs=[[int(r["estimate"]), int(r["schemaEstimate"])] for r in selected
            if r["phase"] == "replan" and r["admission"] == "rejected_before_dispatch"],
        byBuildAndBatch={k: results(v) for k, v in groups(rows, "productionCommit", "batch").items()},
        attempts=sum(int(r["corrections"]) for r in rows),
        effective=sum(int(r["effectiveCorrections"]) for r in rows),
        compiledAfterChange=sum(int(r["effectiveCorrections"]) > 0 and r["compiled"] == "True" for r in rows))


def analyze(files):
    historical = [r for stem in HISTORY for r in read(EVIDENCE / ("mac-" + stem + "-calls.csv"))]
    for row in historical:
        row["family"] = family(row["case"])
    report = dict(provider="ollama", history=calibration(historical, True), provenance=provenance(),
        historyByModel={k: calibration(v, True) for k, v in groups(historical, "model").items()},
        historyByPhaseAndFamily={k: calibration(v) for k, v in groups(historical, "model", "phase", "family").items()})
    if not files:
        return report
    trials = [r for path in files for r in read(path)]
    calls = [r for path in files for r in read(path.with_name(path.stem + "-calls.csv"))]
    batches = groups(trials, "batch", "model")
    ledgers = groups(calls, "batch", "model")
    report["trials"] = {}
    report["pairs"] = {}
    for key, rows in batches.items():
        commits = {r["productionCommit"] for r in rows}
        if len(commits) != 1:
            raise ValueError("Do not pool different code revisions")
        report["trials"][key] = dict(commit=commits.pop(), **results(rows),
            measurements=calibration(ledgers[key], True))
        revision, _, tag = key.partition("-")
        if revision in ("candidate", "grounded") and not tag.startswith("blind/"):
            prior = ("frozen-" if tag.startswith(("dev/", "thinking/", "phased/")) else "baseline-") + tag
            report["pairs"][key] = paired(batches[prior], rows)
    report["phases"] = {k: calibration(v) for k, v in groups(calls, "batch", "model", "phase").items()}
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files", nargs="*", type=Path, help="Measured trial CSVs with sibling -calls.csv files")
    args = parser.parse_args()
    print(json.dumps(analyze(args.files), indent=2, sort_keys=True))
