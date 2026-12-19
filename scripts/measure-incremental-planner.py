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


def distribution(values):
    ordered = sorted(values)
    return dict(total=sum(values), median=statistics.median(ordered),
                p95=ordered[math.ceil(0.95 * len(values)) - 1], maximum=ordered[-1])


def summary(rows):
    parts = {}
    for row in rows:
        for key, size in row["components"].items():
            parts[key] = parts.get(key, 0) + size
    return dict(calls=len(rows), administrative=sum(row["administrative"] for row in rows),
                estimatedInput=distribution([row["input"] for row in rows]),
                # The initial TRX captured bytes only. Use its original test's
                # payload-only conversion for those rows, excluding request overhead.
                estimatedOutput=distribution([row.get("output", (row["outputBytes"] + 2) // 3) for row in rows]),
                requestBytes=sum(row["bytes"] for row in rows),
                responseBytes=sum(row["outputBytes"] for row in rows),
                contextBytes=sum(v for k, v in parts.items() if k not in ("response_schema", "instructions", "envelope")),
                repeatedEvidenceValueBytes=sum(row["repeated"] for row in rows), components=parts)


def phases(rows):
    return {phase: summary([row for row in rows if row["phase"] == phase])
            for phase in sorted({row["phase"] for row in rows})}


def score(trx):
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
        if rows:
            details["total"] = summary(rows)
        if scale:
            if passed and (not outcome or len(rows) != len(scale["samples"])):
                raise ValueError(f"Incomplete measurement {name}")
            details.update(stop=scale["stop"], checkpoints=scale["checkpoints"],
                           finalReview=scale["status"], missingPredecessor=scale["missingPredecessor"])
            if passed and outcome:
                verified.extend(rows)
                details.update(falseCompletion=not outcome["verified"], falseStagnation=False,
                               unexpectedTermination=scale["stop"] is not None)
            drafts = [row for row in rows if row["phase"] == "construction_draft"]
            if len(drafts) > 1:
                details["continuations"] = summary(drafts[1:])
        scenarios[name] = details
        calls.extend(rows)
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
    if len(local) != 3 or len(navigation) != 3 or any(len(n) < 3 for n in navigation.values()):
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
    parser.add_argument("name", choices=("before", "after", "compare"))
    parser.add_argument("--summarize", action="store_true", help="use the saved TRX without executing tests")
    parser.add_argument("--probes", type=Path, help="detailed console log of the six separate presentation/navigation probes")
    parser.add_argument("--observations", type=Path, help="optional matched TRX with additional state observations")
    args = parser.parse_args()
    directory = Path("artifacts/local-planner")
    directory.mkdir(parents=True, exist_ok=True)
    if args.name == "compare":
        report = comparison(*(json.loads((directory / (name + ".json")).read_text(encoding="utf-8"))
                              for name in ("before", "after")))
        (directory / "comparison.json").write_text(json.dumps(report, separators=(",", ":")) + "\n", encoding="utf-8")
        raise SystemExit(0)
    trx = directory / (args.name + ".trx")
    if not args.summarize:
        subprocess.run(["dotnet", "test", "tests/GnOuGo.Flow.Planning.Tests", "-c", "Release", "-warnaserror",
                        "-m:1", "--filter", "|".join("FullyQualifiedName~" + case for case in CASES),
                        "--logger", "trx;LogFileName=" + trx.name, "--results-directory", str(directory)],
                       env=dict(os.environ, GNOUGO_OFFLINE_MEASURE="1"), check=True)
    report = score(trx)
    if args.observations:
        supplement(report, score(args.observations))
    if args.probes:
        report["probes"] = probes(args.probes)
    trx.with_suffix(".json").write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "scenarios"}, indent=2))
    raise SystemExit(1 if report["failures"] else 0)
