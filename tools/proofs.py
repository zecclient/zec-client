"""Development-only checks of the checked-in model, never a wallet subprocess."""
from pathlib import Path
import os
import hashlib
import shutil
import subprocess as sp
import tempfile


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
        if "7 source obligations checked with Z3 5.1.0" not in evidence:
            raise ValueError("incomplete Rattle proof")
        bad = Path(d) / "bad.rt"
        bad.write_text(src.read_text().replace("funds - payment - fee", "funds - payment"))
        test = sp.run([tools["rattlec"], "prove", bad], env=env, capture_output=True, timeout=60)
        if test.returncode == 0 or b"counterexample" not in test.stdout + test.stderr:
            raise ValueError("expected a counterexample to incorrect fee subtraction")
    print("Lean: 15 cases and conservation. Rattle: 7 obligations and a negative control.")
    return dict(lean=version, rattle=compiler, z3=solver, cases=15, obligations=7,
                binaries={k:hashlib.sha256(v.read_bytes()).hexdigest() for k,v in tools.items()})
