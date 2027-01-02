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
VALIDATION = ("obligations-plans", "obligations-controls", "obligations-thinking", "obligations-phased")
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
    if case.startswith(("sum-", "irregular-")):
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
            ("estimate", "input", "output", "outputLimit", "bytes", "schemaEstimate", "schemaBytes", "firstTokenMs", "elapsedMs")}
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
    if r.get("clarificationCheck"):
        return None
    if r["case"] in ("amazon", "deckcraft", "code-local"):
        return None
    return r["independentlyVerified" if r["case"].startswith(("sum-", "irregular-")) else "independentPlanCheck"] == "True"


def results(rows):
    checked = [(r, success(r)) for r in rows if success(r) is not None]
    successes = sum(ok for _, ok in checked)
    return dict(generated=rates([r["planGenerated"] == "True" for r in rows]),
        compiled=rates([r["compiled"] == "True" for r in rows]),
        finalReview=rates([r["finalReview"] == "True" for r in rows]),
        executed=rates([r["executed"] == "True" for r in rows if r["case"].startswith(("sum-", "irregular-"))]),
        independent=rates([ok for _, ok in checked]),
        clarification=rates([r["clarificationCheck"] == "True" for r in rows if r.get("clarificationCheck")]),
        approved=rates([r["approved"] == "True" for r in rows]),
        perSuccess={k: round(sum(int(r[k]) for r, _ in checked) / successes, 2) if successes else None
                    for k in ("planningCalls", "inputTokens", "outputTokens", "planningMs")},
        falseAccepted=sum(r["compiled"] == "True" and not ok for r, ok in checked if not r["case"].startswith(("sum-", "irregular-"))),
        compiledUnverified=sum(r["compiled"] == "True" and not ok for r, ok in checked if r["case"].startswith(("sum-", "irregular-"))),
        verifiedAfterChange=sum(ok and int(r["effectiveCorrections"] or 0) > 0 for r, ok in checked),
        totals={k: sum(int(r[k]) for r in rows) if all(r.get(k) for r in rows) else None for k in METRICS},
        distributions={k: stats(int(r[k]) for r in rows if r.get(k)) for k in
            ("planningMs", "executionMs", "cpuMs", "allocatedBytes", "peakMemoryBytes", "hostPeakBytes", "swapPeakBytes")})


def paired(before, after):
    def identify(rows):
        index = {(r["case"], r["start"], r["model"], r["digest"], r["profile"], r["expanded"],
                  r.get("temperature"), r.get("seed"), r.get("repetition"), r.get("effectiveContext"),
                  r.get("split"), r.get("variant")): r for r in rows}
        if len(index) != len(rows):
            raise ValueError("Duplicate paired condition")
        return index
    left, right = identify(before), identify(after)
    if left.keys() != right.keys():
        raise ValueError("Unmatched cases")
    def passed(r):
        if r.get("clarificationCheck"):
            return r["clarificationCheck"] == "True"
        return success(r) if success(r) is not None else r["compiled"] == "True"
    both = [key for key, r in left.items() if passed(r) and passed(right[key])]
    def delta(keys):
        return {k: sum(int(right[key][k]) - int(left[key][k]) for key in keys)
                for k in METRICS if keys and all(right[key].get(k) and left[key].get(k) for key in keys)}
    return dict(n=len(left), both=len(both), gain=sum(not passed(r) and passed(right[k]) for k, r in left.items()),
        loss=sum(passed(r) and not passed(right[k]) for k, r in left.items()),
        delta=delta(left.keys()), bothDelta=delta(both))


def receipts(files):
    """Resolve the exact local deployment within each evidence file, before pooling batches."""
    for path in files:
        def key(row):
            return tuple(row.get(k) for k in ("batch", "model", "case", "start", "repetition", "split", "variant"))
        trials = read(path)
        index = {key(t): t for t in trials}
        if len(index) != len(trials):
            raise ValueError("Ambiguous trial identity")
        counts = Counter()
        for row in read(path.with_name(path.stem + "-calls.csv")):
            trial = index.get(key(row))
            if not trial:
                raise ValueError("Unmatched deployment receipt")
            if any(row.get(k) != trial.get(k) for k in ("seed", "temperature")):
                raise ValueError("Changed sampling profile")
            if row["admission"] == "admitted":
                counts[key(row)] += 1
                if int(row["call"]) != counts[key(row)]:
                    raise ValueError("Nonsequential native call ledger")
            yield dict(row, digest=trial["digest"], effectiveContext=trial["effectiveContext"])
        if any(counts[k] != int(t["planningCalls"]) for k, t in index.items()):
            raise ValueError("Missing or duplicate native calls")


def basis(row):
    if row["admission"] != "admitted" or int(row.get("input") or 0) <= 0:
        return None
    schema = int(row.get("schemaEstimate") or 0)
    estimate = int(row.get("estimate") or 0)
    return estimate - schema if 0 < schema < estimate else None


def fit(rows):
    """Round the highest observed input/base ratio upward to a whole percent."""
    samples = defaultdict(list)
    for row in rows:
        if row.get("digest") and (base := basis(row)):
            key = row["model"], row["digest"], row["effectiveContext"]
            samples[key].append((base, int(row["input"])))
    models = {}
    for key, pairs in samples.items():
        percent = max((100 * actual + base - 1) // base for base, actual in pairs)
        if len(pairs) >= 100 and percent <= 100:
            models[key] = dict(percent=percent, samples=len(pairs), minimum=min(x for x, _ in pairs),
                               maximum=max(x for x, _ in pairs))
    return models


def shadow(row, models):
    """Offline projection only. Never extrapolate or consult this call's usage."""
    model = models.get((row["model"], row.get("digest"), row.get("effectiveContext")))
    estimate = int(row["estimate"])
    schema = int(row.get("schemaEstimate") or 0)
    base = estimate - schema
    if not model or schema <= 0 or not model["minimum"] <= base <= model["maximum"]:
        return estimate
    return (base * model["percent"] + 99) // 100


def refused_projection(rows, models):
    """Counterfactual only. A refusal has neither measured usage nor an observed outcome."""
    refused = [r for r in rows if r["admission"] == "rejected_before_dispatch" and r.get("refusal") == "input"]
    if any(r.get("input") or r.get("output") for r in refused):
        raise ValueError("Unsent request has native usage")
    known = [r for r in refused if r.get("estimate") and int(r.get("limit") or 0) > 0]
    projected = [(r, shadow(r, models)) for r in known]
    eligible = [(r, n) for r, n in projected if n != int(r["estimate"])]
    return dict(refused=len(refused), missing=len(refused) - len(known), fallback=len(known) - len(eligible),
                estimated=stats(int(r["estimate"]) for r in known), projected=stats(n for _, n in eligible),
                withinPhase=sum(n <= int(r["limit"]) for r, n in eligible),
                paddedWithinPhase=sum(min(int(r["estimate"]), (n * 9 + 7) // 8) <= int(r["limit"]) for r, n in eligible),
                withinPhaseByModel=dict(Counter(r["model"] for r, n in eligible if n <= int(r["limit"]))))


def evaluate(rows, models):
    admitted = [r for r in rows if r["admission"] == "admitted"]
    measured = [r for r in admitted if int(r["input"] or 0) > 0 and r["estimate"]]
    estimates = [shadow(r, models) for r in measured]
    actual = [int(r["input"]) for r in measured]
    errors = [e - a for e, a in zip(estimates, actual)]
    # Stress the frozen upper envelope with one additional eighth of headroom.
    # This sensitivity analysis never changes admission or the historical projection.
    padded = [min(int(r["estimate"]), (e * 9 + 7) // 8) for r, e in zip(measured, estimates)]
    return dict(historical=calibration(rows), measured=len(measured), refused=refused_projection(rows, models),
                paddedUndercounts=sum(n < a for n, a in zip(padded, actual)),
                fallback=sum(e == int(r["estimate"]) for e, r in zip(estimates, measured)),
                projected=stats(estimates), ratio=stats(e / a for e, a in zip(estimates, actual)),
                error=stats(errors), maxAbs=max(map(abs, errors), default=None),
                undercounts=sum(d < 0 for d in errors))


def stability(files):
    training = list(receipts(EVIDENCE / f"mac-{name}.csv" for name in HISTORY))
    models = fit(training)
    validation = list(receipts(EVIDENCE / f"mac-{name}.csv" for name in VALIDATION))
    fresh = list(receipts(files))
    result = dict(provider="ollama", models={"/".join(k): v for k, v in models.items()})
    for label, rows in (("validation", validation), ("fresh", fresh)):
        result[label] = {k: evaluate(v, models) for k, v in groups(rows, "model", "digest").items()}
    result["pairs"] = controlled_pairs([r for path in files for r in read(path)])
    return result


def controlled_pairs(trials):
    pairs = {}
    for condition, rows in groups(trials, "case", "model", "start", "profile", "expanded").items():
        sides = groups(rows, "batch")
        references = [name for name in sides if name.startswith("reference-")]
        if len(references) != 1 or len(sides) < 2:
            raise ValueError("Expected one reference and at least one comparison per condition")
        before = references[0]
        summary = {}
        for key, sample in sides.items():
            if key.partition("-")[2] != before.partition("-")[2]:
                raise ValueError("Unmatched measurement batches")
            if ({r.get("repetition") for r in sample} != {"1", "2", "3", "4", "5"} or
                    any(r.get("temperature") != "0" or r.get("seed") != "42" for r in sample) or
                    len({r["productionCommit"] for r in sample}) != 1):
                raise ValueError("Expected five controlled repetitions per build")
            checks = [success(r) for r in sample]
            summary[key] = dict(commit=sample[0]["productionCommit"],
                                successes=None if None in checks else sum(checks),
                                falseAccepted=sum(r["compiled"] == "True" and ok is False for r, ok in zip(sample, checks)),
                                calls=stats(int(r["planningCalls"]) for r in sample),
                                totalCalls=sum(int(r["planningCalls"]) for r in sample),
                                outcomes=dict(Counter(r["diagnostics"] or r["status"] for r in sample)))
        pairs[condition] = dict(samples=summary, comparisons={
            name: paired(sides[before], rows) for name, rows in sides.items() if name != before})
    return pairs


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


def matched(files):
    """Compare two complete runs. Fit the projection only on immutable, earlier observations."""
    if len(files) != 2:
        raise ValueError("Supply the reference and candidate trial exports")
    trials = [read(path) for path in files]
    ledgers = [list(receipts([path])) for path in files]
    models = fit(receipts(EVIDENCE / f"mac-{name}.csv" for name in HISTORY))
    report = {}
    for label, rows, calls in zip(("reference", "candidate"), trials, ledgers):
        commits = {r["productionCommit"] for r in rows}
        if len(commits) != 1:
            raise ValueError("Do not pool different code revisions")
        dimensions = ("model", "case", "split", "variant") if "variant" in rows[0] else ("model", "case")
        report[label] = dict(commit=commits.pop(),
            scenarios={key: results(v) for key, v in groups(rows, *dimensions).items()},
            scenarioCalls={key: calibration(v, True) for key, v in groups(calls, *dimensions).items()},
            deployments={key: dict(measured=calibration(v, True), projection=evaluate(v, models))
                         for key, v in groups(calls, "model").items()},
            phases={key: calibration(v, True) for key, v in groups(calls, "model", "phase").items()})
    report["paired"] = paired(*trials)
    return report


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
    parser.add_argument("--matched", action="store_true", help="Compare two measured files and evaluate the frozen projection")
    parser.add_argument("--stability", action="store_true", help="Fit on frozen history and evaluate controlled pairs")
    parser.add_argument("files", nargs="*", type=Path, help="Measured trial CSVs with sibling -calls.csv files")
    args = parser.parse_args()
    print(json.dumps((matched if args.matched else stability if args.stability else analyze)(args.files), indent=2, sort_keys=True))
