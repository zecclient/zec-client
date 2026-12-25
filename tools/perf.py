"""Compare paired release builds. Never average a failure away across metrics."""
import ctypes as ct
import math
import os
from pathlib import Path
import statistics as stats
import subprocess as sp
import time

# Required wins out of n for a one-sided sign test against the limit (p < .05).
ROUNDS = {9: 8, 17: 13, 31: 21, 61: 38, 121: 71}
LIMITS = {"p95_ns": 1.05, "ops_s": 0.95, "peak_bytes": 1.10}


def cpu_times():
    idle, kernel, user = ct.c_ulonglong(), ct.c_ulonglong(), ct.c_ulonglong()
    if not ct.windll.kernel32.GetSystemTimes(ct.byref(idle), ct.byref(kernel), ct.byref(user)):
        raise ct.WinError()
    return idle.value, kernel.value + user.value


def busy(start, end):
    idle = end[0] - start[0]
    total = end[1] - start[1]
    if not 0 <= idle <= total or total == 0:
        raise ValueError("invalid system CPU counters")
    return 100 * (total - idle) / total


def wait_for_idle():
    quiet = []
    start = cpu_times()
    for _ in range(120):
        time.sleep(0.5)
        end = cpu_times()
        load = busy(start, end)
        start = end
        if load > 12.5:
            quiet.clear()
            continue
        quiet.append(round(load, 2))
        if len(quiet) == 2:
            return quiet
    raise TimeoutError("host busy for 60 s before measurement")


def valid(row):
    if not row or set(row) != set(LIMITS) or any(
        not math.isfinite(x) or x <= 0 for x in row.values()
    ):
        raise ValueError("missing or invalid measurement")
    return row


def capture(exe, args=(), request=None):
    # The wallet must run independently of every proof-development tool.
    env = dict(os.environ, PATH=str(Path(os.environ["SystemRoot"])/"System32"),
               RAYON_NUM_THREADS="4")
    with sp.Popen([exe, *args], env=env, creationflags=sp.ABOVE_NORMAL_PRIORITY_CLASS,
                  stdin=sp.PIPE if request is not None else None,
                  stdout=sp.PIPE, text=True) as child:
        try:
            data, _ = child.communicate(request, timeout=90)
        except sp.TimeoutExpired:
            child.kill()
            raise
        if child.returncode:
            raise sp.CalledProcessError(child.returncode, exe)
        # PROCESS_MEMORY_COUNTERS starts with two DWORDs followed by eight SIZE_Ts.
        counters = (ct.c_size_t * 9)()
        size = ct.sizeof(counters)
        counters[0] = size
        if not ct.windll.psapi.GetProcessMemoryInfo(
            ct.c_void_p(int(child._handle)), ct.byref(counters), size
        ):
            raise ct.WinError()
        return data, counters[1]


def trial(exe, samples=5001):
    data, peak = capture(exe)
    latency, rate, count = data.split()
    if int(count) != samples:
        raise ValueError("unexpected warm sample count")
    return valid(dict(p95_ns=float(latency), ops_s=float(rate), peak_bytes=peak))


def decision(pairs, bounds):
    n = len(pairs)
    required = ROUNDS[n]
    verdict = "pass"
    changes = {}
    for key, limit in LIMITS.items():
        ratios = [valid(c)[key] / valid(b)[key] for b, c in pairs]
        median = stats.median(c[key] for _, c in pairs)
        above = key == "ops_s"
        ok = sum(r >= limit if above else r <= limit for r in ratios)
        absolute = median >= bounds[key] if above else median <= bounds[key]
        changes[key] = {"median": median, "change_pct": round(100*(stats.median(ratios)-1), 3),
                        "pairs_in_budget": ok}
        if not absolute or n - ok >= required:
            verdict = "fail"
        elif ok < required and verdict == "pass":
            verdict = "inconclusive"
    return dict(pairs=n, metrics=changes, verdict=verdict)


def compare(reference, candidate, budget, runner=trial):
    pairs = []
    for i in range(max(ROUNDS)):
        # Alternate AB, BA to avoid awarding the candidate a warm CPU every time.
        pair = []
        for exe in ((candidate, reference) if i % 2 else (reference, candidate)):
            # Keep the idle check outside every timed region, including CLI launch.
            wait_for_idle()
            pair.append(runner(exe, budget.get("samples", 5001)))
        pairs.append(pair[::-1] if i % 2 else pair)
        if len(pairs) in ROUNDS:
            result = decision(pairs, budget)
            if result["verdict"] != "inconclusive":
                break
    return result
