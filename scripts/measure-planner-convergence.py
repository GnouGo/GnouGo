"""Join redacted fresh19 metrics to offline decision-replay --all-revisions output.

The requests are regenerated before CompareReads looks at the response. Never
use the historical address list to prepare a request or simulate a new decision.
"""
import argparse
import collections
import csv
import json
from pathlib import Path

RUNS = ("amazon-69ee178e", "code-69ee178e", "deckcraft-69ee178e",
        "deckcraft-4a14927b", "amazon-96f879e6", "amazon-7aa9dc34")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def family(address):
    parts = address.split(":")
    return ":".join(parts[:2]) if parts[0] == "page" else parts[0]


def replay_rows(path):
    replay = read(path)
    if replay["providerCalls"] != 0:
        raise ValueError("Offline regeneration only")
    decisions = {}
    for row in sorted(replay["decisions"], key=lambda item: item["revision"]):
        if "originalRequestHash" in row:
            decisions.setdefault(row["originalRequestHash"], row)
    return list(decisions.values())


def census(metrics, arms):
    for name in RUNS:
        run = name + "-fresh19"
        history = read(metrics / (run + "-metrics.json"))
        calls = history["bycall"]
        assert history["run"] == run and len(calls) == history["count"]
        if name == "deckcraft-69ee178e":
            tail = calls[62:]
            assert len(tail) == 27 and len({c["useful"] for c in tail}) == 1
            assert all(c["tr"].startswith("administrative") for c in tail)
        comparisons = {}
        for arm, prefix in arms.items():
            rows = replay_rows(Path(f"{prefix}-{run}.json"))
            # Never zip incomplete timelines by position. New replay exports
            # carry the journal ordinal, including gaps and excluded phases.
            matched = {r["logicalCall"]: r for r in rows if r.get("logicalCall") is not None}
            if len(matched) != len(rows):
                raise ValueError(f"{run}: missing or duplicate journal ordinals")
            comparisons[arm] = matched
        for ordinal, call in enumerate(calls, 1):
            if not call["consult"]:
                continue
            assert int(call["id"]) == ordinal
            families = collections.Counter(map(family, call["requests"]))
            row = dict(run=name, call=ordinal, phase=call["phase"].removeprefix("construction_"),
                       information=" ".join(f"{k}*{n}" if n > 1 else k for k, n in sorted(families.items())),
                       addresses=len(call["requests"]), measured_in=call["in"], measured_out=call["out"])
            for arm, matched in comparisons.items():
                result = matched.get(ordinal)
                if result and (result["phase"] != call["phase"] or result["requestedReads"] != row["addresses"]):
                    raise ValueError(f"{run}: inconsistent receipt at {ordinal}")
                for key in ("resolvedReads", "originalDisplayedReads", "regeneratedDisplayedReads"):
                    row[arm + "_" + key] = result[key] if result else ""
            yield row


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("metrics", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--arm", action="append", default=[], metavar="NAME=PATH_PREFIX")
    args = parser.parse_args()
    data = list(census(args.metrics, dict(pair.split("=", 1) for pair in args.arm)))
    common = [row for row in data if row["run"].endswith("69ee178e")]
    assert len(common) == 53 and sum(row["addresses"] for row in common) == 184
    with args.output.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=data[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(data)
