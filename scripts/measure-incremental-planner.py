"""Run only scripted coordinator tests, or summarize their saved TRX locally."""
import argparse
import json
import math
import os
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET


CASES = (
    "AdaptiveScale", "AdaptivePopulated", "AdaptiveCold", "FunctionalResponsibilityVariation",
    "GlobalFindingRepairsOnlyCited", "FreshSessionSelectsAndReviews", "PendingImplementationResumes",
    "PendingDraftRecovers", "ConvergenceLongChain", "ConvergenceOneDirectory",
    "DiscoveryCanSuspendForAMissingEffect", "RepeatedScopedPatchPresents", "TwoLocalCorrectionsRestore",
    "RejectedBehaviorSurvives", "ConvergenceSelectionAfter", "ResumedIntentIndexes", "ConvergencePopulated",
)


def distribution(values):
    ordered = sorted(values)
    return dict(total=sum(values), median=ordered[(len(values) - 1) // 2],
                p95=ordered[math.ceil(0.95 * len(values)) - 1], maximum=ordered[-1])


def summary(rows):
    parts = {}
    for row in rows:
        for key, size in row["components"].items():
            parts[key] = parts.get(key, 0) + size
    return dict(calls=len(rows), administrative=sum(row["administrative"] for row in rows),
                estimatedInput=distribution([row["input"] for row in rows]),
                estimatedOutput=distribution([(row["outputBytes"] + 2) // 3 for row in rows]),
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
        details = dict(test=test.attrib["outcome"], phases=phases(rows),
                       result=outcome or next(iter(records("OBSERVED ")), None))
        if rows:
            details["total"] = summary(rows)
        if scale:
            if passed and (not outcome or len(rows) != len(scale["samples"])):
                raise ValueError(f"Incomplete measurement {name}")
            details.update(stop=scale["stop"], checkpoints=scale["checkpoints"],
                           finalReview=scale["status"], missingPredecessor=scale["missingPredecessor"])
            if passed and outcome:
                verified.extend(rows)
        scenarios[name] = details
        calls.extend(rows)
    if not calls or not scenarios:
        raise ValueError("Missing scripted call measurements")
    return dict(tests=len(scenarios), failures=sum(row["test"] != "Passed" for row in scenarios.values()),
                verifiedScalePhases=phases(verified), phases=phases(calls), total=summary(calls),
                scenarios=scenarios)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", choices=("before", "after"))
    parser.add_argument("--summarize", action="store_true", help="use the saved TRX without executing tests")
    args = parser.parse_args()
    directory = Path("artifacts/local-planner")
    directory.mkdir(parents=True, exist_ok=True)
    trx = directory / (args.name + ".trx")
    if not args.summarize:
        subprocess.run(["dotnet", "test", "tests/GnOuGo.Flow.Planning.Tests", "-c", "Release", "-warnaserror",
                        "-m:1", "--filter", "|".join("FullyQualifiedName~" + case for case in CASES),
                        "--logger", "trx;LogFileName=" + trx.name, "--results-directory", str(directory)],
                       env=dict(os.environ, GNOUGO_OFFLINE_MEASURE="1"), check=True)
    report = score(trx)
    trx.with_suffix(".json").write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "scenarios"}, indent=2))
    raise SystemExit(1 if report["failures"] else 0)
