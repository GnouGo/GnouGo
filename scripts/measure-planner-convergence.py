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


def paired_totals(arms):
    """Compare like requests only, including non-consultation phases."""
    records = {
        arm: {(run, row["originalRequestHash"]): row for run in RUNS
              for row in replay_rows(Path(f"{prefix}-{run}-fresh19.json"))}
        for arm, prefix in arms.items()
    }
    if not records:
        return
    fields = ("regeneratedRequestBytes", "regeneratedEstimatedInputTokens",
              "regenerationMs", "regenerationThreadAllocatedBytes", "regeneratedSchemaFindings")
    paired = set.intersection(*(set(index) for index in records.values()))
    for suffix in ("69ee178e", ""):
        keys = sorted(key for key in paired if key[0].endswith(suffix))
        for arm, index in records.items():
            print(suffix or "all", arm, len(keys),
                  {key: round(sum(index[k][key] for k in keys), 2) for key in fields})


def assessment(row, result):
    """Separate identifiable data from the intent to use it."""
    if not result:
        return dict(prior_projection="unknown", retrieval="unscored", grouping="unknown", reasoning="unknown")
    count = row["addresses"]
    shown = result["regeneratedDisplayedReads"]
    resolved = result["resolvedReads"]
    history = row["information"].startswith("page:retained-")
    return dict(
        prior_projection="all" if shown == count else "partial" if shown else "unproven",
        retrieval="exact" if resolved == count else "partial" if resolved else "unscored",
        grouping="already shown" if shown == count else "shared batch" if count > 1
        else "history page" if history else "needs target",
        reasoning="lookup redundant" if shown == count else "choose comparison" if history else "choose target")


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
        seen = set()
        same_state = collections.defaultdict(set)
        for ordinal, call in enumerate(calls, 1):
            if not call["consult"]:
                continue
            assert int(call["id"]) == ordinal
            families = collections.Counter(map(family, call["requests"]))
            requests = call["requests"]
            # The export reduces task, schema and other non-page addresses
            # to their family. Two such strings do not prove a repeat.
            pages = [key for key in requests if key.startswith("page:")]
            state = call["useful"]
            row = dict(run=name, call=ordinal, phase=call["phase"].removeprefix("construction_"),
                       information=" ".join(f"{k}*{n}" if n > 1 else k for k, n in sorted(families.items())),
                       addresses=len(requests), pages=len(pages), previous_page=sum(key in seen for key in pages),
                       same_useful_page=sum(key in same_state[state] for key in pages) if state else "",
                       measured_in=call["in"], measured_out=call["out"])
            seen.update(pages)
            same_state[state].update(pages)
            for arm, matched in comparisons.items():
                result = matched.get(ordinal)
                if result and (result["phase"] != call["phase"] or result["requestedReads"] != row["addresses"]):
                    raise ValueError(f"{run}: inconsistent receipt at {ordinal}")
                for key in ("resolvedReads", "originalDisplayedReads", "regeneratedDisplayedReads"):
                    row[arm + "_" + key] = result[key] if result else ""
            if "new" in comparisons:
                row.update(assessment(row, comparisons["new"].get(ordinal)))
            yield row


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("metrics", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--arm", action="append", default=[], metavar="NAME=PATH_PREFIX")
    args = parser.parse_args()
    arms = dict(pair.split("=", 1) for pair in args.arm)
    data = list(census(args.metrics, arms))
    paired_totals(arms)
    common = [row for row in data if row["run"].endswith("69ee178e")]
    assert len(common) == 53 and sum(row["addresses"] for row in common) == 184
    with args.output.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=data[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(data)
