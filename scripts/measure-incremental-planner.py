"""Run only scripted coordinator tests, or summarize their saved TRX locally."""
import argparse
import json
import math
import os
from pathlib import Path
import re
import statistics
import subprocess
import xml.etree.ElementTree as ET


CASES = (
    "AdaptiveScale", "AdaptivePopulated", "AdaptiveCold", "FunctionalResponsibilityVariation",
    "GlobalFindingRepairsOnlyCited", "FreshSessionSelectsAndReviews", "PendingImplementationResumes",
    "PendingDraftRecovers", "ConvergenceLongChain", "ConvergenceOneDirectory",
    "DiscoveryCanSuspendForAMissingEffect", "RepeatedScopedPatchPresents", "TwoLocalCorrectionsRestore",
    "RejectedBehaviorSurvives", "ConvergenceSelectionAfter", "ResumedIntentIndexes",
)
EXECUTION_CASES = ("StrictScale", "RepairWrongProducer", "IndependentReadsWithRepair", "CrossBlockSuccessor", "ReviewedBranches")
SCALE_CASES = EXECUTION_CASES + ("CapturedScale", "LocalRequestWithIndependentCheckpoints",
               "DiverseReaders", "CompositionProjection", "NestedProjection", "FreshStrictAdmission",
               "IndependentBatches", "InMemoryScale", "RepairPositions",
               "AdaptiveScale", "GlobalFindingRepairsOnlyCited", "ConvergencePopulatedSearchAfterDirectoryReads",
               "FreshSessionSelectsAndReviews", "PendingDraftRecovers", "PendingImplementationResumes")


def distribution(values):
    ordered = sorted(values)
    return dict(total=sum(values), mean=statistics.mean(ordered), median=statistics.median(ordered),
                p95=ordered[math.ceil(0.95 * len(values)) - 1], maximum=ordered[-1])


def summary(rows):
    parts = {}
    for row in rows:
        for key, size in row["components"].items():
            parts[key] = parts.get(key, 0) + size
    administrative = sum(row["administrative"] for row in rows)
    return dict(calls=len(rows), administrative=administrative, nonAdministrative=len(rows) - administrative,
                consultations=sum(row["consultation"] for row in rows) if all("consultation" in row for row in rows) else None,
                estimatedInput=distribution([row["input"] for row in rows]),
                # The initial TRX captured bytes only. Use its original test's
                # payload-only conversion for those rows, excluding request overhead.
                estimatedOutput=distribution([row.get("output", (row["outputBytes"] + 2) // 3) for row in rows]),
                requestBytes=sum(row["bytes"] for row in rows),
                maxRequestBytes=max(row["bytes"] for row in rows),
                schemaBytes=parts.get("response_schema", 0), evidenceBytes=parts.get("evidence", 0),
                responseBytes=sum(row["outputBytes"] for row in rows),
                contextBytes=sum(v for k, v in parts.items() if k not in ("response_schema", "instructions", "envelope")),
                repeatedEvidenceValueBytes=sum(row["repeated"] for row in rows), components=parts)


def phases(rows):
    return {phase: summary([row for row in rows if row["phase"] == phase])
            for phase in sorted({row["phase"] for row in rows})}


def qualification(data):
    rows, projections, nested, windows, impacts, starts = [], [], [], [], [], []
    for name, case in data["scenarios"].items():
        kind = name.split("(")[0].split(".")[-1]
        if case["test"] != "Passed":
            raise ValueError(f"Unsuccessful case {name}")
        if "composition" in case:
            projections.append(case["composition"])
        if "nested" in case:
            nested.append(case["nested"])
        if "allSpans" in case:
            windows.append(case["allSpans"])
        if "impact" in case:
            impacts.append(case["impact"])
        if "wideSelection" in case:
            originals, outputs, size, maximum = case["wideSelection"]
            followup = case.get("wideFollowup")
            if size > maximum or (followup or 0) > maximum or (originals > 1 and not followup):
                raise ValueError(f"Incomplete or oversized selection pages {name}")
            starts.append([originals, outputs, size, followup, maximum])
        if kind not in EXECUTION_CASES + ("DiverseReaders", "IndependentBatches", "InMemoryScale",
                                           "RepairPositions", "LargeRepairPositions", "CapturedScale", "AdaptiveScale"):
            continue
        outcome = case["result"]
        if not outcome or not outcome["verified"] or outcome["status"] != "approved" or case["rejected"]:
            raise ValueError(f"Missing approved execution {name}")
        maxima = {p.removeprefix("construction_"): m["estimatedInput"]["maximum"] for p, m in case["phases"].items()}
        strict = kind not in ("AdaptiveScale", "CapturedScale")
        if any(n > 7999 for n in maxima.values()) or strict and any(n > (7999 if p in ("draft", "local_judge", "global_judge", "replan") else 4000)
                          for p, n in maxima.items()):
            raise ValueError(f"Exceeded strict maximum {name}")
        if not maxima.get("global_judge") or case["finalReview"] != "final_review":
            raise ValueError(f"No final review {name}")
        rows.append([kind, case["tasks"], case.get("distinct", 1), case.get("blocks", 1),
                     outcome.get("obligations", 1), outcome.get("boundOutputs", 1),
                     *[maxima.get(p) for p in ("intent", "select", "implementation", "discovery", "draft", "local_judge", "global_judge", "replan")],
                     case["total"]["estimatedInput"]["total"], case["total"]["calls"], round(case["cpuMs"]),
                     case["allocatedBytes"], case["processPeakBytes"], True, outcome["verified"],
                     "diagnostic" if case.get("diagnostic") else "strict" if strict else "default" if not case.get("ceiling") else "captured",
                     case.get("fresh", False), case.get("forcedRecovery", False), case.get("catalog", case.get("distinct")),
                     case.get("ceiling"), case.get("snapshotBytes"), case.get("checkpointWrites"),
                     outcome.get("changedTasks"), outcome.get("reusedAfterRepair"), outcome.get("invalidated"),
                     case.get("repairCalls"), case.get("repairInput")])
    if {r[2] for r in rows if r[0] == "DiverseReaders" and r[1] == 500 and not r[22]} != {20, 50, 100, 500}:
        raise ValueError("Incomplete operation diversity measurements")
    if not any(r[22] for r in rows) or not any(r[3] == 50 for r in rows) or not nested or not projections:
        raise ValueError("Missing discovery, multi-block execution or projection measurements")
    if not {(500, 50, 1, 0), (500, 1, 50, 0), (500, 1, 1, 50)} <= {tuple(row[:4]) for row in windows}:
        raise ValueError("Incomplete review span measurements")
    return dict(fields=("scenario tasks distinct blocks obligations outputs intent selection implementation discovery "
                        "draft local global repair input calls cpuMs allocatedBytes processPeakBytes finalReview execution "
                        "policy fresh forcedRecovery catalog inputCeiling snapshotBytes checkpointWrites changedTaskIndices "
                        "reusedPrefixSpans invalidatedCheckpoints callsFromFirstEdit inputFromFirstEdit").split(),
                rows=sorted(rows, key=lambda r: (r[0], r[1], r[2], str(r[25]), str(r[28]))),
                lastSpanFields="tasks distinct obligations outputs input".split(), lastSpans=sorted(projections),
                nestedFields="tasks groups maximumInput".split(), nested=sorted(nested),
                allSpanFields="tasks obligations outputs constraints maximumInput".split(), allSpans=sorted(windows),
                impactFields="tasks sharedSeedAffected firstBranchAffected".split(), impactProbes=sorted(impacts),
                wideSelectionFields="obligations outputs input maxFollowup maximum".split(), wideSelection=sorted(starts))


def resource_comparison(capture, *, require_projections):
    """Keep failed projections visible and require real execution for timing rows."""
    sparse, projections = [], []
    for name, row in capture["scenarios"].items():
        if "composition" in row:
            projections.append([*row["composition"], row["test"] == "Passed"])
        if not any(k in name for k in ("StrictScale(", "InMemoryScale(")) or row["tasks"] < 20:
            continue
        outcome = row["result"]
        if (row["test"] != "Passed" or row["rejected"] or not outcome or not outcome["verified"]
                or outcome["status"] != "approved" or row["finalReview"] != "final_review"):
            raise ValueError(f"Unverified resource measurement {name}")
        sparse.append([row["tasks"], row["forcedRecovery"], round(row["cpuMs"]), row["allocatedBytes"],
                       row["processPeakBytes"], row["snapshotBytes"], row["checkpointWrites"]])
    if sorted((r[0], r[1]) for r in sparse if r[0] not in (50, 100)) != [(n, f) for n in (20, 40, 80, 160, 250, 500) for f in (False, True)]:
        raise ValueError("Incomplete offline resource comparison")
    if require_projections and not projections:
        raise ValueError("Missing comparison probes")
    return dict(fields="tasks forcedRecovery cpuMs allocatedBytes processPeakBytes snapshotBytes checkpointWrites".split(),
                rows=sorted(sparse), lastSpanFields="tasks distinct obligations outputs input fit".split(),
                lastSpans=sorted(projections))


def scale_comparison(before, after, selection):
    """Keep admission stops in the baseline. Never infer execution from a verdict."""
    sizes = {1, 5, 10, 20, 40, 80, 160, 250, 500}

    def run(data, revised):
        cases = {}
        for name, row in data["scenarios"].items():
            case = name.split("(")[0].split(".")[-1]
            if case not in EXECUTION_CASES:
                continue
            result = row["result"] or {}
            verified = row["test"] == "Passed" and result.get("status") == "approved" and result.get("verified") is True
            if revised and (not verified or row["rejected"] or row["stop"] or row["missingPredecessor"]):
                raise ValueError(f"Unverified scale case {name}")
            phases = {}
            for phase, info in row["phases"].items():
                maximum = 4000 if phase in ("construction_select", "construction_implementation",
                    "construction_intent", "construction_discovery") else 7999
                if revised and info["estimatedInput"]["maximum"] > maximum:
                    raise ValueError(f"Over-limit request in {name}")
                phases[phase.removeprefix("construction_")] = [
                    info["calls"], info["administrative"], info["estimatedInput"]["median"],
                    info["estimatedInput"]["p95"], info["estimatedInput"]["maximum"], info["maxRequestBytes"],
                    info["estimatedInput"]["total"], info["estimatedOutput"]["total"],
                    info["schemaBytes"], info["contextBytes"], info["evidenceBytes"]]
            cases.setdefault(case, {})[row["tasks"]] = dict(phases=phases,
                totals=[row["blocks"], row["checkpoints"], result.get("contributions", row["checkpoints"]),
                        row["total"]["calls"], row["total"]["estimatedInput"]["total"], row["reviewEstimate"],
                        row["rejected"], row["closed"], verified, row["stop"], round(row["cpuMs"]),
                        row["allocatedBytes"], row["sessionBytes"], result.get("reusedAfterRepair"),
                        row["finalReview"] == "final_review" and not verified, row.get("falseStagnation")])
        if not sizes <= set(cases["StrictScale"]):
            raise ValueError("Missing scale case")
        if revised and (set(cases["RepairWrongProducer"]) != {20, 500} or set(cases["CrossBlockSuccessor"]) != {5, 500}
                        or set(cases["ReviewedBranches"]) != {20, 500}
                        or 500 not in cases["IndependentReadsWithRepair"]):
            raise ValueError("Missing repair or multi-block case")
        if revised:
            chain = cases["StrictScale"]
            if chain[500]["totals"][4] > 2.2 * chain[250]["totals"][4]:
                raise ValueError("Sparse chain input grew by more than twice plus 10%")
        return cases

    def probes(data):
        rows = {r["SELECT"]["tasks"]: [r["SELECT"]["input"], r["SELECT"]["requestBytes"],
                r["LOCAL"]["input"], r["LOCAL"]["requestBytes"]]
                for r in data["scenarios"].values() if "SELECT" in r}
        if not {5, 20, 80, 160, 500} <= rows.keys():
            raise ValueError("Missing selection probe")
        return rows

    current = probes(after)
    for i in (0, 2):
        if max(row[i] for row in current.values()) > current[5][i] + max(256, current[5][i] * .1):
            raise ValueError("Unrelated growth exceeded tolerance")
    return dict(units="Estimated full input tokens and bytes. CPU and allocations are process deltas including recovery where marked. Peak is process high-water working set. Verified requires compilation, approval, execution and trace checks.",
        phaseFields="calls administrative p50 p95 max maxBytes input output schemaBytes contextBytes evidenceBytes".split(),
        totalFields="blocks checkpoints productive calls input firstReviewEstimate rejected closed verified stop cpuMs allocatedBytes sessionBytes reusedSpans falseCompletion falseStagnation".split(),
        probeFields="selectionTokens selectionBytes implementationTokens implementationBytes".split(),
        before=run(before, False), after=run(after, True), probesBefore=probes(selection), probesAfter=current,
        qualification=qualification(after))


def matched_scale(baseline, current):
    """Match every baseline test by full name, preserving failures and admission stops."""
    def read(path):
        result = {}
        for test in ET.parse(path).iterfind(".//{*}UnitTestResult"):
            name = test.attrib["testName"]
            if name in result:
                raise ValueError(f"Duplicate trace {name}")
            lines = (test.findtext("./{*}Output/{*}StdOut") or "").splitlines()
            result[name] = (test.attrib["outcome"], lines)
        return result

    before, after = read(baseline), read(current)
    if not before or before.keys() - after.keys():
        raise ValueError("Missing baseline scenarios in the new run")

    def metrics(data):
        calls, failed, resources = [], [], []
        for name in sorted(before):
            outcome, lines = data[name]
            if outcome != "Passed":
                failed.append(name)
            for line in lines:
                if line.startswith("WIRE "):
                    calls.append(json.loads(line[5:]))
                elif line.startswith(("SCALE ", "DIVERSE ")):
                    resources.append(json.loads(line.split(" ", 1)[1]))
        return dict(total=summary(calls) if calls else None, failed=failed, resourceCases=len(resources),
                    **{key: sum(row.get(key) or 0 for row in resources)
                       for key in ("cpuMs", "allocatedBytes", "rejected")})

    return dict(matched=len(before), additional=len(after) - len(before), before=metrics(before), after=metrics(after))


def score(trx, probes_only=False):
    scenarios, calls, verified = {}, [], []
    for test in ET.parse(trx).iterfind(".//{*}UnitTestResult"):
        name = test.attrib["testName"].removeprefix("GnOuGo.Flow.Planning.Tests.")
        lines = (test.findtext("./{*}Output/{*}StdOut") or "").splitlines()
        def records(tag):
            return [json.loads(line[len(tag):]) for line in lines if line.startswith(tag)]
        rows = records("WIRE ")
        passed = test.attrib["outcome"] == "Passed"
        outcome = next(iter(records("VERIFIED ")), None)
        scale = next(iter(records("SCALE ")), {})
        if name in scenarios:
            raise ValueError(f"Duplicate trace {name}")
        observed = records("OBSERVED ")
        details = dict(test=test.attrib["outcome"], phases=phases(rows),
                       result=outcome or (observed[0] if len(observed) == 1 else observed or None))
        for line in lines:
            if line.startswith("PROBE ") and "CompositionProjection" in name:
                details["composition"] = list(map(int, line.split()[1:6]))
            if line.startswith("NESTED "):
                details["nested"] = list(map(int, line.split()[1:]))
            if line.startswith("ALLSPANS "):
                details["allSpans"] = list(map(int, line.split()[1:]))
            if line.startswith("IMPACT "):
                details["impact"] = list(map(int, line.split()[1:]))
            if line.startswith("WIDESELECTION "):
                details["wideSelection"] = list(map(int, line.split()[1:5]))
            if line.startswith("WIDEFOLLOWUP "):
                details["wideFollowup"] = int(line.split()[1])
            if line.startswith(("LOCAL ", "SELECT ")):
                kind, count, size, tokens = line.split()
                details[kind] = dict(tasks=int(count), requestBytes=int(size), input=int(tokens))
        if rows:
            details["total"] = summary(rows)
        if diverse := next(iter(records("DIVERSE ")), None):
            if len(rows) != diverse["ModelCalls"] or diverse["accepted"] != diverse["tasks"]:
                raise ValueError(f"Incomplete measurement {name}")
            details.update(diverse, finalReview=diverse["Status"], processPeakBytes=diverse["peakBytes"])
        if scale:
            if passed and (not outcome or len(rows) != len(scale["samples"])):
                raise ValueError(f"Incomplete measurement {name}")
            details.update(stop=scale["stop"], checkpoints=scale["checkpoints"],
                           finalReview=scale["status"], missingPredecessor=scale["missingPredecessor"])
            details.update({key: value for key, value in scale.items() if key not in ("samples", "detail")})
            if passed and outcome:
                verified.extend(rows)
                details.update(falseCompletion=not outcome["verified"], falseStagnation=False,
                               unexpectedTermination=scale["stop"] is not None)
                if outcome.get("changedTasks"):
                    first = next(i for i, row in enumerate(rows) if row["phase"] == "replan")
                    details.update(repairCalls=len(rows) - first, repairInput=sum(row["input"] for row in rows[first:]))
            drafts = [row for row in rows if row["phase"] == "construction_draft"]
            if len(drafts) > 1:
                details["continuations"] = summary(drafts[1:])
        scenarios[name] = details
        calls.extend(rows)
    if probes_only:
        return dict(scenarios=scenarios)
    if not calls or not scenarios:
        raise ValueError("Missing scripted call measurements")
    return dict(tests=len(scenarios), failures=sum(row["test"] != "Passed" for row in scenarios.values()),
                verifiedScalePhases=phases(verified), phases=phases(calls), total=summary(calls),
                scenarios=scenarios)


def probes(log):
    """Keep local projection and navigation-only cases outside the execution population."""
    local, navigation, calls = {}, {}, []
    current = None
    for line in log.read_text(encoding="utf-8-sig").splitlines():
        line = line.strip()
        if line.startswith("LOCAL "):
            _, size, size_bytes, tokens = line.split()
            local[size] = dict(requestBytes=int(size_bytes), estimatedInput=int(tokens))
        if line.startswith(("Passed ", "Failed ")):
            match = re.search(r'ConvergencePopulatedSearchAfterDirectoryReads\((.+?)\)', line)
            if match and line.startswith("Failed "):
                raise ValueError(f"Failed navigation probe {line}")
            current = navigation.setdefault(match[1], []) if match else None
        if current is not None and line.startswith("WIRE "):
            current.append(json.loads(line[5:]))
            calls.append(current[-1])
    if not {"5", "50", "500"} <= local.keys() or len(navigation) != 3 or any(len(n) < 3 for n in navigation.values()):
        raise ValueError(f"Incomplete probe log {log}")
    return dict(local=local, navigation={key: dict(total=summary(rows), phases=phases(rows),
                status="operation_selected", verified=None, contributions=0, boundOutputs=0, obligations=0)
                for key, rows in navigation.items()}, navigationTotal=summary(calls))


def supplement(report, observations):
    # Older captures lack OBSERVED. Only attach results from exactly matching
    # pre-change scenarios. Keep the original calls and byte measurements.
    if observations["failures"]:
        raise ValueError("Supplemental test failure")
    for name, row in observations["scenarios"].items():
        target = report["scenarios"][name]
        if row["phases"] != target["phases"]:
            raise ValueError(f"Unmatched supplemental trace {name}")
        if target["result"] is None:
            target["result"] = row["result"]


def comparison(before, after):
    if before["failures"] or after["failures"] or before["scenarios"].keys() != after["scenarios"].keys():
        raise ValueError("Both runs must pass the same scenarios")
    if ("probes" in before) != ("probes" in after):
        raise ValueError("Include probe logs for both runs or neither")
    if "probes" in before and before["probes"]["navigation"].keys() != after["probes"]["navigation"].keys():
        raise ValueError("Unmatched navigation probes")
    for name, row in before["scenarios"].items():
        original = row["result"]
        revised = after["scenarios"][name]["result"]
        if isinstance(original, dict) and original.get("verified") and not (
                isinstance(revised, dict) and revised.get("verified")):
            raise ValueError(f"Lost verified outcome {name}")

    def compact(row):
        sizes = row["components"]
        return [row["calls"], row["administrative"], row["requestBytes"], sizes["response_schema"],
                row["contextBytes"], row["repeatedEvidenceValueBytes"],
                *[row[key][metric] for key in ("estimatedInput", "estimatedOutput")
                  for metric in ("total", "median", "p95", "maximum")]]

    def run(data):
        scale = []
        for case in data["scenarios"].values():
            if "finalReview" not in case:
                continue
            result = case["result"]
            if not result or not result["verified"] or result["status"] != "approved" or case["stop"] or \
                    case["finalReview"] != "final_review" or result["obligations"] != 1 or result["boundOutputs"] != 1:
                raise ValueError("Cannot count an undelivered chain as verified")
            total = case["total"]
            drafts = case["phases"]["construction_draft"]
            review = case["phases"]["construction_global_judge"]
            scale.append([result[key] for key in ("tasks", "catalogSize", "ceiling", "outputLimit", "contributions")] +
                         [total["calls"], total["estimatedInput"]["total"], total["requestBytes"],
                          drafts["estimatedInput"]["maximum"], review["estimatedInput"]["maximum"],
                          case.get("continuations", {}).get("estimatedInput", {}).get("maximum")])
        if not scale:
            raise ValueError("Missing verified chain measurements")
        result = dict(tests=data["tests"], total=compact(data["total"]),
                      phases={k: compact(v) for k, v in data["phases"].items()},
                      approvedAndVerified=sorted(scale))
        observed = [row["result"] for row in data["scenarios"].values() if isinstance(row["result"], dict)]
        result["verifiedExecutions"] = sum(row.get("verified") is True for row in observed)
        result["chainTotals"] = {key: sum(case["result"][key] for case in data["scenarios"].values()
                                          if "finalReview" in case)
                                 for key in ("obligations", "boundOutputs", "repairs", "rejectedRepairs", "invalidated",
                                             "reusedAfterRepair", "admissionFailures")}
        result["chainTotals"]["maxWithoutProgress"] = max(case["result"]["longestWithoutProgress"]
                                                         for case in data["scenarios"].values() if "finalReview" in case)
        for key in ("falseCompletion", "falseStagnation", "unexpectedTermination"):
            result["chainTotals"][key] = sum(case[key] for case in data["scenarios"].values() if "finalReview" in case)
        if "probes" in data:
            result.update(local=data["probes"]["local"], selectedOnly=compact(data["probes"]["navigationTotal"]))
        return result
    return dict(units="Complete serialized bytes. Token counts are estimates. Zero ceiling means default.",
                fields=["calls", "administrative", "bytes", "schemaBytes", "contextBytes", "repeatedEvidenceValueBytes",
                        "inputTotal", "inputMedian", "inputP95", "inputMax", "outputTotal", "outputMedian", "outputP95", "outputMax"],
                chainFields=["tasks", "catalog", "inputCeiling", "outputCeiling", "contributions", "calls",
                             "inputTotal", "bytes", "draftMax", "globalMax", "continuationMax"],
                before=run(before), after=run(after))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", choices=("before", "after", "compare", "scale", "compare-scale"))
    parser.add_argument("--directory", type=Path, default=Path("artifacts/local-planner"), help="Keep comparisons in a separate capture directory")
    parser.add_argument("--baseline", type=Path, help="Match every case of a previous scale TRX")
    parser.add_argument("--summarize", action="store_true", help="use the saved TRX without executing tests")
    parser.add_argument("--probes", type=Path, help="detailed console log of the six separate presentation/navigation probes")
    parser.add_argument("--observations", type=Path, help="optional matched TRX with additional state observations")
    args = parser.parse_args()
    directory = args.directory
    directory.mkdir(parents=True, exist_ok=True)
    if args.name == "compare-scale":
        captures = [score(directory / (name + ".trx")) for name in ("initial500", "scale")]
        # A standalone probe TRX contains no dispatched calls.
        captures.append(score(directory / "selectionBefore.trx", probes_only=True))
        report = scale_comparison(*captures)
        baseline = directory / "div-baseline.trx"
        if baseline.exists():
            report["qualification"]["before"] = resource_comparison(score(baseline), require_projections=True)
        if args.observations:
            report["qualification"]["repeat"] = resource_comparison(score(args.observations), require_projections=False)
        (directory / "scale-comparison.json").write_text(json.dumps(report, separators=(",", ":")) + "\n", encoding="utf-8")
        raise SystemExit(0)
    if args.name == "compare":
        report = comparison(*(json.loads((directory / (name + ".json")).read_text(encoding="utf-8"))
                              for name in ("before", "after")))
        (directory / "comparison.json").write_text(json.dumps(report, separators=(",", ":")) + "\n", encoding="utf-8")
        raise SystemExit(0)
    trx = directory / (args.name + ".trx")
    if not args.summarize:
        previous = trx.stat().st_mtime_ns if trx.exists() else None
        cases = SCALE_CASES if args.name == "scale" else CASES
        run = subprocess.run(["dotnet", "test", "tests/GnOuGo.Flow.Planning.Tests", "-c", "Release", "-warnaserror",
                        "-m:1", "--filter", "|".join("FullyQualifiedName~" + case for case in cases),
                        "--logger", "trx;LogFileName=" + trx.name, "--results-directory", str(directory)],
                       env=dict(os.environ, GNOUGO_OFFLINE_MEASURE="1"), check=False)
        if not trx.exists() or trx.stat().st_mtime_ns == previous:
            raise RuntimeError("Test execution did not produce a fresh TRX")
    report = score(trx)
    if args.baseline:
        report["matchedScale"] = matched_scale(args.baseline, trx)
    if args.name == "scale" and not report["failures"] and (not args.summarize or args.baseline):
        if report["total"]["estimatedInput"]["maximum"] > 7999 or report["total"]["maxRequestBytes"] > 23229:
            raise ValueError("Oversized serialized planner request")
        report["qualification"] = qualification(report)
        for profile in ("default", "diagnostic", "strict"):
            sizes = {row[1] for row in report["qualification"]["rows"]
                     if row[0] in ("CapturedScale", "StrictScale") and row[21] == profile}
            if not {1, 5, 10, 20, 50, 100, 250, 500} <= sizes:
                raise ValueError(f"Incomplete scale profile {profile}")
    if args.observations:
        supplement(report, score(args.observations))
    if args.probes:
        report["probes"] = probes(args.probes)
    trx.with_suffix(".json").write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "scenarios"}, indent=2))
    raise SystemExit(1 if report["failures"] or not args.summarize and run.returncode else 0)
