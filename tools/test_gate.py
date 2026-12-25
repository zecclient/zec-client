import subprocess as sp
import sys
import unittest
from perf import decision, valid
from check import audit, checked, require_pass

BASE = dict(p95_ns=100, ops_s=10000, peak_bytes=10000)
BUDGET = dict(p95_ns=150, ops_s=5000, peak_bytes=15000)


class GateTests(unittest.TestCase):
    def test_playground_checks_every_sample(self):
        from playground import limits
        row = dict(verify_ms=900, ready_ms=620, cancel_ms=40, ui_peak_bytes=140000000)
        for i in range(3):
            for language in ("lean", "rattle"):
                row[f"{language}_{i}_ms"] = 123
                row[f"{language}_{i}_bytes"] = 27000000
        limits(row)
        for name in row:
            with self.subTest(name=name):
                for value in (None, 0, -1, 1 << 40):
                    with self.assertRaises(ValueError):
                        limits({**row, name: value})
                with self.assertRaises(ValueError):
                    limits({k: v for k, v in row.items() if k != name})

    def test_wallet_policy_uses_the_same_library(self):
        from pathlib import Path
        root = Path(__file__).resolve().parents[1]
        adapter = root / "testnet/policy/Cargo.toml"
        wallet = adapter.read_text(encoding="utf8")
        source = (root / "core/Cargo.toml").read_text(encoding="utf8")
        self.assertEqual(wallet.split("[dependencies]")[1].strip(),
                         source.split("[dependencies]")[1].strip())
        self.assertIn('path = "../../core/src/lib.rs"',wallet)
        self.assertIn('zec-core = {path = "../policy"}',
                      (root / "testnet/sdk/Cargo.toml").read_text(encoding="utf8"))
        self.assertIn('zec-client-sdk = { path = "sdk" }',
                      (root / "testnet/Cargo.toml").read_text(encoding="utf8"))
        self.assertEqual((adapter.parent / "../../core/src/lib.rs").resolve(),
                         (root / "core/src/lib.rs").resolve())

    def compare(self, change):
        return decision([(BASE, {**BASE, **change})] * 9, BUDGET)

    def test_exact_limit(self):
        require_pass(self.compare(dict(p95_ns=105, ops_s=9500, peak_bytes=11000)))

    def test_regressions(self):
        for fault in [dict(p95_ns=106), dict(ops_s=9400), dict(peak_bytes=11100)]:
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                require_pass(self.compare(fault))

    def test_creep(self):
        new = dict(BASE, p95_ns=106)
        require_pass(decision([({**BASE, "p95_ns": 103}, new)] * 9, BUDGET))
        with self.assertRaises(ValueError):
            require_pass(self.compare(new))

    def test_missing_or_noisy(self):
        for bad in [None, {}, {"ops_s":1}, dict(BASE, ops_s=float("nan"))]:
            with self.assertRaises(ValueError):
                valid(bad)
        for bad in [None, {}, decision([(BASE,dict(BASE,p95_ns=100+i)) for i in range(9)], BUDGET)]:
            with self.assertRaises(ValueError):
                require_pass(bad)

    def test_failed_command(self):
        with self.assertRaises(sp.CalledProcessError):
            checked(sys.executable, "-c", "raise SystemExit(1)")

    def test_cli_rate_floor_blocks_promotion(self):
        from command_perf import BUDGET as cli
        sample = dict(p95_ns=44_499_700, ops_s=24.82, peak_bytes=8_171_520)
        result = decision([(sample, sample)] * 17, cli)
        self.assertEqual(result["verdict"], "fail")
        with self.assertRaises(ValueError):
            require_pass(result)

    def test_paired_trials_wait_before_both_sides(self):
        from perf import compare
        from unittest.mock import patch
        events = []

        def run(exe, samples):
            events.append(exe)
            return BASE

        with patch("perf.wait_for_idle", side_effect=lambda: events.append("idle")):
            result = compare("A", "B", BUDGET, run)
        require_pass(result)
        self.assertEqual(events, ["idle", "A", "idle", "B", "idle", "B", "idle", "A"] * 4
                         + ["idle", "A", "idle", "B"])
        with patch("perf.wait_for_idle", side_effect=TimeoutError):
            with self.assertRaises(TimeoutError):
                compare("A", "B", BUDGET, run)
        self.assertEqual(len(events), 36)

    def test_expensive_workload(self):
        from transfer import assess
        bounds = {"cold_sign_us":500, "peak_bytes":3000, "warm_ops_s":0.1}
        base = {"cold_sign_us":100, "peak_bytes":1000, "warm_ops_s":1.0}
        ok = [(base,base)] * 3
        bad = [(base,dict(base,cold_sign_us=106))] * 3
        require_pass(assess(ok+ok,bounds),bounds)
        self.assertEqual(assess(ok+bad,bounds)["verdict"],"inconclusive")
        self.assertEqual(assess(bad+bad,bounds)["verdict"],"fail")

    def test_busy_host_cannot_start_a_trial(self):
        from perf import wait_for_idle
        from unittest.mock import patch
        with patch("perf.time.sleep"):
            with patch("perf.cpu_times", side_effect=[(0, 0), (95, 100), (125, 200),
                                                        (215, 300), (310, 400)]) as sample:
                self.assertEqual(wait_for_idle(), [10.0, 5.0])
                self.assertEqual(sample.call_count, 5)
            with patch("perf.cpu_times", side_effect=[(0, i) for i in range(121)]):
                with self.assertRaises(TimeoutError):
                    wait_for_idle()

    def test_transfer_keeps_all_trials_in_order(self):
        from unittest.mock import patch
        from transfer import compare
        base = {"cold_sign_us": 100, "peak_bytes": 1000, "warm_ops_s": 1.0}
        limits = {"cold_sign_us": 500, "peak_bytes": 3000, "warm_ops_s": 0.1}
        for change in (dict(cold_sign_us=106), dict(peak_bytes=1101), dict(warm_ops_s=0.94)):
            with self.subTest(change=change), patch("transfer.wait_for_idle", return_value=[5, 6]) as wait, \
                    patch("transfer.cpu_times", side_effect=[(0, 0), (2, 10)] * 32), \
                    patch("transfer.trial", side_effect=lambda name: base if name == "A" else dict(base, **change)), \
                    patch("builtins.print"):
                records = []
                result = compare("A", "B", {"limits": limits}, records)
                self.assertEqual(result["verdict"], "fail")
                self.assertEqual(wait.call_count, 32)
                self.assertEqual([r["side"] for r in records], ["reference", "candidate",
                                                                "candidate", "reference"] * 8)
                self.assertTrue(all(r["cpu_pct"] == 80 for r in records))
                self.assertEqual(records[1]["values"], dict(base, **change))

    def test_extended_runs_keep_the_same_limits(self):
        from perf import ROUNDS
        for n in ROUNDS:
            with self.subTest(pairs=n):
                failed=decision([(BASE,dict(BASE,p95_ns=106))]*n,BUDGET)
                self.assertEqual(failed["verdict"],"fail")
                mixed=[(BASE,dict(BASE,p95_ns=100+10*(i%2))) for i in range(n)]
                self.assertEqual(decision(mixed,BUDGET)["verdict"],"inconclusive")

    def test_release_does_not_enable_example_dependencies(self):
        from pathlib import Path
        from unittest.mock import patch
        from check import build_cli
        with patch("check.checked") as call:
            self.assertEqual(build_cli(Path("out")),Path("out/release/zec-lab.exe"))
        call.assert_called_once_with("cargo","build","--locked","--release",
                                     "--workspace","--bins","--quiet")

    def test_incomplete_rebuild(self):
        from release import require_matching
        from desktop import FILES
        expected={k:"same" for k in FILES}
        require_matching(expected,dict(expected))
        for wrong in [{},dict(expected,**{"ZecClient.exe":"changed"}),{"ZecClient.exe":"same"}]:
            with self.assertRaises(ValueError):
                require_matching(expected,wrong)

    def test_private_file(self):
        audit(["desktop/Wallet.xaml"])
        for name in ["wallet.xaml","cache/wallet.db", "target/temp.rs", "docs/.env", "vault/seed.txt",
                     "core/key.pem", "wallet.dat", "private/words.md", "build/zec.exe"]:
            with self.assertRaises(ValueError):
                audit([name])
