"""Inline pure references to leaf definitions in the paired qualification probe."""
import json
import sys
from pathlib import Path


def expanded(node, leaves):
    if isinstance(node, dict):
        if set(node) == {"$ref"} and node["$ref"] in leaves:
            return leaves[node["$ref"]]
        return {key: expanded(value, leaves) for key, value in node.items()}
    if isinstance(node, list):
        return [expanded(value, leaves) for value in node]
    return node


if __name__ == "__main__":
    fixture = json.loads(Path(sys.argv[1]).read_bytes())
    definitions = fixture["schema"]["$defs"]
    leaves = {"#/$defs/" + key: value for key, value in definitions.items()
              if '"$ref"' not in json.dumps(value)}
    fixture = expanded(fixture, leaves)
    for reference in leaves:
        del fixture["schema"]["$defs"][reference.removeprefix("#/$defs/")]
    Path(sys.argv[2]).write_text(json.dumps(fixture, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
