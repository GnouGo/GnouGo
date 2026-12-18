"""Print a frozen offline comparison manifest. No campaign, provider or ledger access."""

import hashlib
import json
from pathlib import Path

BENCHMARK = Path(__file__).resolve().parents[1] / "tests" / "GnOuGo.Agent.Planning.Benchmark"
CASES = BENCHMARK / "Profiles" / "convergence-natural.json"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def prepare(cases):
    expected = {"amazon", "deckcraft", "code-local"}
    if len(cases) != len(expected) or {row["case"] for row in cases} != expected:
        raise ValueError("Supply each comparison case exactly once.")
    result = []
    for row in cases:
        if row["technical"] or not row["verification"] or not row["sources"]:
            raise ValueError("Natural cases require independent checks and no technical recipe.")
        parts = [row[key] for key in ("request", "environment", "interface")]
        if "data" in row:
            parts.append(row["data"])
        if any(not part.strip() for part in parts):
            raise ValueError("Empty request, scope, contract or data.")
        prompt = "\n\n".join(parts)
        sources = {}
        for name in [row["historical"], *row["sources"]]:
            path = (BENCHMARK / name).resolve()
            if not path.is_relative_to(BENCHMARK):
                raise ValueError("Expected a benchmark source.")
            sources[name] = digest(path.read_bytes().replace(b"\r\n", b"\n"))
        result.append({
            "case": row["case"],
            "naturalTemplate": prompt,
            "templateSha256": digest(prompt.encode()),
            "historicalSource": row["historical"],
            "sourceSha256": sources,
            "verification": row["verification"],
        })
    return {"dispatch": False, "cases": result}


if __name__ == "__main__":
    print(json.dumps(prepare(json.loads(CASES.read_text(encoding="utf-8"))), indent=2))
