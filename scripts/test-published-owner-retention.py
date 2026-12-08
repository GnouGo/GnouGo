"""Verify cold retention across three invocations of the published Agent.Server."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def verify(server, root):
    tenant = "retention-smoke"
    cutoff = "2026-04-03T08:00:00Z"
    env = {
        **os.environ,
        "OpenTelemetry__TenantId": tenant,
        "KeyVault__DatabasePath": str(root / "vault.db"),
        "Agent__DatabasePath": str(root / "agent.db"),
        "TypedWorkflowPlanning__DatabasePath": str(root / "write-planning.db"),
        "Flow__Execution__IndexPath": str(root / "write-runs.db"),
        "Flow__Execution__OwnerPath": str(root / "owners"),
        "Flow__Planning__OwnerPath": str(root / "planning-leases"),
        "Files__StorageRootPath": str(root / "Files"),
        "Files__DatabasePath": str(root / "files.db"),
    }
    subprocess.run([server, "--owner-retention-smoke", "write", root], env=env, check=True)
    preview = subprocess.run(
        [server, "--inspect-retention", cutoff], env=env, check=True, stdout=subprocess.PIPE,
        text=True, encoding="utf-8",
    )
    rows = [json.loads(line) for line in preview.stdout.splitlines() if line.startswith("{")]
    print(json.dumps(rows), flush=True)
    if len(rows) != 2 or any(row["tenant"] != tenant or row["reason"] != "eligible" for row in rows):
        raise ValueError("Expected exactly the two eligible scratch owners at the captured cutoff.")
    indexed = {(row["kind"], row["id"]): row for row in rows}
    run = indexed["Execution", "split"]
    plan = indexed["Planning", "plan"]
    if (run["fileCount"] != 1 or run["reclaimableFileBytes"] <= 0
            or run["reclaimableFileBytes"] != run["exclusiveFileBytes"]
            or plan["fileCount"] != 0 or plan["reclaimableFileBytes"] != 0):
        raise ValueError("The preview did not attribute the exclusively held file to its execution.")
    subprocess.run([server, "--owner-retention-smoke", "verify", root], env=env, check=True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="gnougo-owner-retention-") as directory:
        verify(Path(sys.argv[1]).resolve(strict=True), Path(directory))
