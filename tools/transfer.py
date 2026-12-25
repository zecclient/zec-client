"""Expensive transfer trials use paired batches rather than individual sign tests."""
from statistics import median
import ctypes as ct
import math
import time
from perf import capture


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
    raise TimeoutError("host busy for 60 s before transfer measurement")


def measure(exe, pair, side):
    idle = wait_for_idle()
    start = cpu_times()
    values = trial(exe)
    return dict(pair=pair, side=side, preflight_pct=idle,
                cpu_pct=round(busy(start, cpu_times()), 2), values=values)


def trial(exe):
    raw, peak = capture(exe)
    lines = raw.splitlines()
    if len(lines) != 2:
        raise ValueError("missing transfer data")
    result = {"peak_bytes": peak}
    for phase, line in zip(("cold", "warm"), lines):
        name, signing, setup, proof, verify, size = line.split()
        if phase != name or int(size) != 9188:
            raise ValueError("unexpected transfer fixture")
        if phase == "cold":
            result["key_us"] = int(setup)
        result[phase+"_sign_us"] = int(signing)
        result[phase+"_prove_us"] = int(proof)
        result[phase+"_check_us"] = int(verify)
        result[phase+"_ops_s"] = 1e6 / sum(map(int, (signing,setup,proof,verify)))
    if min(result.values()) <= 0:
        raise ValueError("invalid transfer reading")
    return result


def assess(pairs, limits):
    metrics = {}
    verdict = "pass"
    for key, ceiling in limits.items():
        above = key.endswith("_ops_s")
        cap = 0.95 if above else (1.10 if key == "peak_bytes" else 1.05)
        ratios = [c[key]/b[key] for b,c in pairs]
        if not all(math.isfinite(r) and r>0 for r in ratios):
            raise ValueError("invalid comparison")
        # Compare medians from both independent alternating halves. Both
        # must be inside the threshold, otherwise gather another paired batch.
        ratio = median(ratios)
        value = median(c[key] for _,c in pairs)
        halves = [median(part) for part in (ratios[:len(pairs)//2], ratios[len(pairs)//2:])]
        good = sum(x>=cap if above else x<=cap for x in halves)
        metrics[key] = dict(median=round(value,5),change_pct=round((ratio-1)*100,3),
                            halves_pct=[round((x-1)*100,3) for x in halves])
        if good == 0 or (value < ceiling if above else value > ceiling):
            verdict = "fail"
        elif good == 1 and verdict == "pass":
            verdict = "inconclusive"
    return dict(pairs=len(pairs), metrics=metrics, verdict=verdict)


def compare(reference, candidate, budget, records):
    pairs = []
    for count in (8, 16, 28):
        for i in range(len(pairs), count):
            pair = {}
            order = (("reference", reference), ("candidate", candidate))
            for side, exe in reversed(order) if i % 2 else order:
                record = measure(exe, i + 1, side)
                records.append(record)
                pair[side] = record["values"]
            pairs.append((pair["reference"], pair["candidate"]))
            print("Transfer pair",i+1,"complete",flush=True)
        result = assess(pairs,budget["limits"])
        if result["verdict"] == "pass" or (count >= 16 and result["verdict"] == "fail"):
            break
    return result
