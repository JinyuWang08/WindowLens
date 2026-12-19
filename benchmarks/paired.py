"""Read-only live DeepSeek comparison. Never enters or submits a question."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import threading
import time


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", required=True, type=Path, help="WindowLens 2.0 executable")
    parser.add_argument("--candidate", type=Path, help="WindowLens 2.1 executable",
                        default=Path(__file__).resolve().parents[1] / "WindowLens.exe")
    parser.add_argument("--hwnd", required=True, type=int)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--anchor", required=True, help="Exact latest single-line test question")
    parser.add_argument("--trial", required=True, type=int, help="Positive run number")
    parser.add_argument("--out", required=True, type=Path, help="Directory for trial-N.json")
    args = parser.parse_args()
    if min(args.hwnd, args.pid, args.trial) < 1:
        parser.error("Use positive numbers for hwnd, pid and trial.")
    if not args.anchor.strip() or len(args.anchor.splitlines()) != 1 or len(args.anchor) > 256:
        parser.error("Use one nonempty line of at most 256 characters.")
    if os.name != "nt":
        parser.error("Live sampling requires Windows.")
    if not all(p.is_file() and p.suffix.lower() == ".exe" for p in (args.baseline, args.candidate)):
        parser.error("Specify both Windows executables.")
    if args.baseline.samefile(args.candidate):
        parser.error("Specify two different builds.")
    return args


class Sampler:
    def __init__(self, args):
        import win32process
        self.api = win32process
        self.paths = (args.baseline.resolve(), args.candidate.resolve())
        self.common = ["--hwnd", str(args.hwnd), "--pid", str(args.pid),
                       "--document", "DeepSeek", "--anchor", args.anchor,
                       "--marker", "@deepseek", "--max-chars", "8000",
                       "--owner", str(os.getpid())]
        self.active = {}
        self.lock = threading.Lock()
        self.peak = [0, 0]
        self.detail = [[], []]

    def sample(self):
        with self.lock:
            total = [0, 0]
            for h, version in self.active.items():
                total[version] += self.api.GetProcessMemoryInfo(h)["WorkingSetSize"]
            for v in (0, 1):
                self.peak[v] = max(self.peak[v], total[v])

    def start(self, v, command, *extra):
        proc = subprocess.Popen([str(self.paths[v]), command, *self.common, *extra],
                                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        with self.lock:
            self.active[int(proc._handle)] = v
        return proc, command

    def finish(self, item):
        proc, command = item
        handle = int(proc._handle)
        try:
            out, _ = proc.communicate(timeout=115)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()
            with self.lock:
                v = self.active.pop(handle)
        if proc.returncode:
            raise RuntimeError(f"{command} failed (exit code {proc.returncode})")
        times = self.api.GetProcessTimes(handle)
        peak = self.api.GetProcessMemoryInfo(handle)["PeakWorkingSetSize"]
        obj = json.loads(out)
        with self.lock:
            self.peak[v] = max(peak, self.peak[v])
            self.detail[v].append({
                "command": command, "status": obj["status"],
                "cpu_ms": (times["UserTime"] + times["KernelTime"]) / 10000,
                "peak_mib": round(peak / 2**20, 3),
            })
        return obj

    def run(self, trial):
        self.t0 = time.perf_counter()
        elapsed = lambda: round(time.perf_counter() - self.t0, 3)
        text, cursor, resets = "", "", 0

        def wait_for(item):
            return self.finish(item), elapsed()

        def read20():
            nonlocal cursor, text, resets
            if cursor:
                result = self.finish(self.start(0, "incremental", "--cursor", cursor))
                if result["status"] == "reset_required":
                    resets += 1
                    cursor = text = ""
            if not cursor:
                result = self.finish(self.start(0, "document"))
            if result["status"] == "ok":
                text += result["text"]
                cursor = result["cursor"]
            return result

        def sample_until_stopped(stop):
            while not stop.is_set():
                self.sample()
                stop.wait(0.025)

        # Alternate start order. The two waiters see the same live response.
        stop = threading.Event()
        with ThreadPoolExecutor(max_workers=3) as pool:
            sampler = pool.submit(sample_until_stopped, stop)
            try:
                jobs = {}
                for v in ((0, 1) if trial % 2 else (1, 0)):
                    item = self.start(v, ("complete", "collect")[v],
                                      "--timeout", "100000", "--stable", "1400")
                    jobs[v] = pool.submit(wait_for, item)
                while not jobs[0].done():
                    next_read = time.perf_counter() + 2.2
                    while not jobs[0].done() and time.perf_counter() < next_read:
                        time.sleep(0.025)
                    if not jobs[0].done():
                        read20()
                base = jobs[0].result()
                read20()
                ref = self.finish(self.start(0, "document"))
                finished = elapsed()
                candidate = jobs[1].result()
            finally:
                stop.set()
            sampler.result()

        report = dict(trial=trial, length=len(text), logicalCpus=os.cpu_count())
        for v, (response, detected) in enumerate((base, candidate)):
            detail = self.detail[v]
            report[("v20", "v21")[v]] = dict(
                workers=len(detail), cpu_ms=sum(job["cpu_ms"] for job in detail),
                peak_mib=round(self.peak[v] / 2**20, 2), detect_s=detected,
                elapsed_s=detected if v else finished, checks=response["checks"],
                events=response["events"], status=response["status"],
                rewrites=response.get("rewrites", resets), updates=response.get("updates"),
                detail=detail,
            )
        a, b = base[0], candidate[0]
        report["matched"] = bool(
            text and a["status"] == b["status"] == "completed" and b["verified"]
            and ref.get("markerFound") and not ref.get("more") and not b["result"]["more"]
            and text == ref["text"] == b["result"]["text"] and not self.active
        )
        return report


def main():
    args = parse_args()
    args.out.mkdir(exist_ok=True, parents=True)
    path = args.out / f"trial-{args.trial}.json"
    if path.exists():
        raise SystemExit("Output exists. Choose a different trial number or directory.")
    report = Sampler(args).run(args.trial)
    with path.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, indent=2)
    print(f"Trial {args.trial} matched: {report['matched']}. Saved metrics to {path.name}")
    if not report["matched"] or report["v21"]["workers"] != 1:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
