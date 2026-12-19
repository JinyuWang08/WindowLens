"""Check paired trial data and reproduce published aggregate numbers. Standard library only."""
import argparse
import json
from math import isclose, isfinite
from pathlib import Path


def number(x):
    return type(x) in (int, float) and isfinite(x) and x >= 0


def load(path):
    trial = json.loads(path.read_text(encoding="utf-8-sig"))

    def require(condition, message):
        if not condition:
            raise ValueError(f"{path.name}: {message}")

    require(trial["matched"] is True and trial["length"] > 0, "unmatched or empty reply")
    require(path.name == f"trial-{trial['trial']}.json", "trial number mismatch")
    for key, command in (("v20", "complete"), ("v21", "collect")):
        row = trial[key]
        jobs = row["detail"]
        require(row["workers"] == len(jobs), "worker count mismatch")
        require(sum(j["command"] == command for j in jobs) == 1, "expected one waiter")
        require(row["status"] == "completed", "wait did not complete")
        require(all(number(row[k]) for k in ("cpu_ms", "peak_mib", "elapsed_s", "detect_s")),
                "invalid measurement")
        require(row["detect_s"] <= row["elapsed_s"], "invalid timing")
        require(all(number(j["cpu_ms"]) and number(j["peak_mib"]) for j in jobs),
                "invalid worker measurement")
        require(isclose(row["cpu_ms"], sum(j["cpu_ms"] for j in jobs)), "CPU total mismatch")
        require(row["peak_mib"] + 0.006 >= max(j["peak_mib"] for j in jobs),
                "peak lower than an individual worker peak")
    require(trial["v21"]["workers"] == 1, "expected a single 2.1 worker")
    return trial


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", nargs="?", type=Path, default=Path(__file__).with_name("data"))
    files = list(parser.parse_args().directory.glob("trial-*.json"))
    if not files:
        parser.error("No trial-*.json files found.")
    try:
        trials = sorted((load(p) for p in files), key=lambda t: t["trial"])
    except (ValueError, KeyError, TypeError, OSError) as error:
        parser.error(str(error))
    print(f"{len(trials)} paired trials passed consistency checks.")
    print(f"{'Metric':<24} {'2.0':>12} {'2.1':>12} {'Reduction':>12}")
    for field, title in (("workers", "Worker starts"), ("cpu_ms", "Total CPU (ms)"),
                         ("peak_mib", "Mean peak WS (MiB)"), ("elapsed_s", "Total wall time (s)")):
        divisor = len(trials) if field == "peak_mib" else 1
        x, y = (sum(t[v][field] for t in trials) / divisor for v in ("v20", "v21"))
        delta = f"{1-y/x:.1%}" if x else "n/a"
        print(f"{title:<24} {x:12.3f} {y:12.3f} {delta:>12}")


if __name__ == "__main__":
    main()
