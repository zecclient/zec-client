"""Time fresh CLI processes, including both pipes and a complete synthetic review."""
import json
import time

import perf

BUDGET = dict(samples=20, p95_ns=125_000_000, ops_s=25, peak_bytes=36 * 1024 * 1024)


def measure(candidate, reference, case):
    request = json.dumps(case["input"])
    wallet = case["expected"]
    expected = dict(ok=True, network="main", payment=wallet["amount"],
                    fee=wallet["fee"], change=wallet["change"])

    def trial(exe, samples):
        times, peak = [], 0
        for _ in range(samples):
            start = time.perf_counter_ns()
            raw, memory = perf.capture(exe, ("review", "--json"), request)
            times.append(time.perf_counter_ns() - start)
            if json.loads(raw) != expected:
                raise ValueError("timed review differs from wallet")
            peak = max(peak, memory)
        return perf.valid(dict(p95_ns=sorted(times)[18], ops_s=samples * 1e9 / sum(times), peak_bytes=peak))

    return perf.compare(reference, candidate, BUDGET, runner=trial)
