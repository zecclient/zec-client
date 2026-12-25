"""Development-only checks of the checked-in model, never a wallet subprocess."""
from pathlib import Path
import os
import hashlib
import shutil
import subprocess as sp
import tempfile


def rust_examples(rows):
    # Use the canonical payee/change order for Rattle's arithmetic comparison.
    # Lean separately checks every row, including reordered and foreign outputs.
    amounts = {}
    for line in rows.splitlines():
        f, a, c, k, p, x, q, y, ok = map(int, line.split())
        if (p, x, q, y) == (1, a, 2, max(0, f - a - k)):
            amounts[f, a, c, k] = y if ok else 0
    if len(amounts) != 1500:
        raise ValueError("missing Rust amount decisions")
    limit, high = 2_100_000_000_000_000, (1 << 64) - 1
    examples = [
        (funds, 2_000_000, 2000, 2000)
        for funds in (0, 2_001_999, 2_002_000, 2_002_001, 3_000_000, limit, limit + 1, high)
    ] + [
        (3_000_000, 2_000_000, cap, fee)
        for cap, fee in ((2000, 0), (2000, 1), (1999, 2000), (2000, 2001), (high, high))
    ] + [(limit, a, 1, 1) for a in (0, 1, high)]
    return [(args, amounts[args]) for args in examples]


def cross_check(run, lean, compiler, src, folder):
    rows = run("cargo", "run", "--quiet", "--locked", "--release", "-p", "zec-core",
               "--example", "policy_cases")
    if len(rows.splitlines()) != 10500:
        raise ValueError("incomplete payment policy matrix")
    compared = sp.check_output([*lean, "-DwarningAsError=true", "--run", "proofs/Review.lean", "--compare"],
                               text=True, input=rows, stderr=sp.STDOUT, timeout=60)
    if "10500 payment cases matched" not in compared or "sorryAx" in compared:
        raise ValueError("Rust and Lean disagree")
    # Force the first (zero funds) decision to 'accept'. A skipped comparison must fail.
    first, rest = rows.split("\n", 1)
    wrong = first.rsplit(" ", 1)[0] + " 1\n" + rest
    rejected = sp.run([*lean, "-DwarningAsError=true", "--run", "proofs/Review.lean", "--compare"],
                      text=True, input=wrong, capture_output=True, timeout=60)
    if not rejected.returncode or "payment mismatch on row 1" not in rejected.stdout + rejected.stderr:
        raise ValueError("Lean missed a changed decision")
    cases = rust_examples(rows)
    code = src.read_text()
    for i, (args, expected) in enumerate(cases):
        call = ", ".join(map(str, args))
        code += (f"\nfn rust_case_{i}(seed: u64) -> u64\n"
                 f"    ensures matches_rust_{i} {{ result == {expected} }}\n"
                 f"{{ reviewed({call}) }}\n")
    sample = folder / "matrix.rt"
    sample.write_text(code)
    evidence = run(compiler, "build", sample, "-o", folder / "matrix.so",
                   "--require-proofs", "--deny-assumptions")
    for i in range(len(cases)):
        if f"ensures matches_rust_{i} " not in evidence:
            raise ValueError("Rattle skipped a Rust boundary case")
    return dict(lean_rows=10500, rattle_rows=len(cases))


def check_proofs(config):
    tools = {}
    for name in ("rattlec", "z3"):
        path = Path(config("rattle" if name == "rattlec" else name) or shutil.which(name) or "")
        if not path.is_file():
            raise ValueError("missing " + name)
        tools[name] = path
    env = dict(os.environ)
    env["PATH"] = str(tools["z3"].parent) + os.pathsep + env["PATH"]

    def run(*args):
        return sp.check_output(args, env=env, text=True, stderr=sp.STDOUT, timeout=120)

    lean = ["lean", "+leanprover/lean4:v4.37.0"]
    version = run(*lean, "--version").strip()
    compiler = run(tools["rattlec"], "--version").strip()
    solver = run(tools["z3"], "--version").strip()
    if "version 4.37.0," not in version or compiler != "rattlec 0.4.0" or "5.1.0 " not in solver:
        raise ValueError("unexpected proof tool versions")
    lean_result = run(*lean, "-DwarningAsError=true", "--run", "proofs/Review.lean")
    if "sorryAx" in lean_result or "15 payment cases matched" not in lean_result or (
            "'conserved' depends on axioms: [propext, Classical.choice, Quot.sound]" not in lean_result):
        raise ValueError("unexpected Lean result")
    with tempfile.TemporaryDirectory() as d:
        src = Path("proofs/change.rt")
        evidence = run(tools["rattlec"], "build", src, "-o", Path(d)/"check.so",
                       "--require-proofs", "--deny-assumptions")
        if "13 source obligations checked with Z3 5.1.0" not in evidence:
            raise ValueError("incomplete Rattle proof")
        compared = cross_check(run, lean, tools["rattlec"], src, Path(d))
        bad = Path(d) / "bad.rt"
        bad.write_text(src.read_text().replace("funds - payment - fee", "funds - payment"))
        test = sp.run([tools["rattlec"], "prove", bad], env=env, capture_output=True, timeout=60)
        if test.returncode == 0 or b"counterexample" not in test.stdout + test.stderr:
            raise ValueError("expected a counterexample to incorrect fee subtraction")
    print("Lean: 15 fixtures and conservation. Rattle: 13 obligations and a negative control.",
          "Rust comparisons", compared, flush=True)
    return dict(lean=version, rattle=compiler, z3=solver, cases=15, obligations=13, **compared,
                binaries={k:hashlib.sha256(v.read_bytes()).hexdigest() for k,v in tools.items()})
