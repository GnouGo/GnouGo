"""Sample local macOS Ollama RSS and system counters without contacting a model."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import time


def read(*command):
    return subprocess.check_output(command, text=True, env=dict(os.environ, LC_ALL="C")).strip()


def snapshot(processes, swap, pressure):
    # ps reports KiB. Do not retain command lines or unrelated process names.
    rss = []
    for line in processes.splitlines():
        fields = line.split(maxsplit=1)
        if len(fields) == 2 and Path(fields[1]).name.lower() in ("ollama", "ollama_llama_server", "ollama_runner"):
            rss.append(int(fields[0]) * 1024)
    match = re.search(r"\bused\s*=\s*([0-9.]+)([KMGT]?)", swap)
    if not match:
        raise ValueError("Unrecognized macOS swap measurement")
    used = int(float(match[1]) * 1024 ** " KMGT".index(match[2] or " "))
    return dict(processes=len(rss), rssBytes=sum(rss) if rss else None,
                swapUsedBytes=used, pressureLevel=int(pressure))


def sample():
    return snapshot(read("ps", "-A", "-o", "rss=,comm="),
                    read("sysctl", "-n", "vm.swapusage"),
                    read("sysctl", "-n", "kern.memorystatus_vm_pressure_level"))


def record(seconds, interval):
    start = time.monotonic()
    peak = None
    highest_swap = 0
    levels = set()
    count = 0
    try:
        while True:
            row = sample()
            elapsed = time.monotonic() - start
            count += 1
            if row["rssBytes"] is not None:
                peak = max(peak or 0, row["rssBytes"])
            highest_swap = max(highest_swap, row["swapUsedBytes"])
            levels.add(row["pressureLevel"])
            print(json.dumps(dict(elapsedMs=round(elapsed * 1000), **row)), flush=True)
            if elapsed >= seconds:
                break
            time.sleep(min(interval, seconds - elapsed))
    except KeyboardInterrupt:
        if not count:
            raise
    print(json.dumps(dict(samples=count, peakMemoryBytes=peak, memoryPressure=sorted(levels),
                          swapPeakBytes=highest_swap)), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seconds", type=int, default=0, help="Stop after this many seconds, or sample once at zero")
    parser.add_argument("--interval", type=int, default=1)
    args = parser.parse_args()
    if args.interval <= 0 or args.seconds < 0:
        parser.error("Use a positive interval and a non-negative duration")
    record(args.seconds, args.interval)
