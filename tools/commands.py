"""Build and test the offline developer executable separately from the desktop."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import tempfile
import zipfile

from command_perf import BUDGET, measure


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def build(root, target, dest):
    env = dict(os.environ, CARGO_TARGET_DIR=str(target) + "-sdk")
    sp.run(["cargo", "build", "--release", "--locked", "--quiet", "-p", "zec-cli"],
           cwd=root / "testnet", env=env, check=True)
    dest.mkdir(parents=True, exist_ok=True)
    exe = dest / "zec.exe"
    shutil.copyfile(Path(env["CARGO_TARGET_DIR"]) / "release/zec.exe", exe)
    blob = exe.read_bytes().lower()
    for encoding in ("utf8", "utf-16-le"):
        if str(Path.home()).lower().encode(encoding) in blob:
            raise ValueError("builder profile in developer executable")
    return exe


def verify_archive(exe, archive, expected):
    def verify(digest, code):
        result = sp.run([exe, "verify", archive, digest, "--json"],
                        capture_output=True, timeout=10)
        if result.returncode != code or result.stderr:
            raise ValueError("archive verification exit code")
        return json.loads(result.stdout)
    if verify(expected, 0) != dict(ok=True, verified=True):
        raise ValueError("valid archive refused")
    wrong = ("0" if expected[0] != "0" else "1") + expected[1:]
    if verify(wrong, 1) != dict(ok=False, error="SHA-256 mismatch"):
        raise ValueError("mismatch accepted")
    if verify(expected[:-1], 2).get("ok") is not False:
        raise ValueError("truncated digest accepted")


def smoke(exe):
    with tempfile.TemporaryDirectory() as tmp:
        archive = Path(tmp) / "test archive.zip"
        with zipfile.ZipFile(archive, "w") as package:
            package.writestr("example", b"ZEC Client" * 9000)
        trusted = digest(archive)
        verify_archive(exe, archive, trusted)
        with archive.open("ab") as f:
            f.write(b"changed")
        invalid = sp.run([exe, "verify", archive, trusted], capture_output=True, timeout=10)
        if invalid.returncode != 1 or invalid.stdout or b"SHA-256 mismatch" not in invalid.stderr:
            raise ValueError("changed archive accepted")
        archive.unlink()
        missing = sp.run([exe, "verify", archive, trusted], capture_output=True, timeout=10)
        if missing.returncode != 2 or missing.stdout or b"Cannot open archive" not in missing.stderr:
            raise ValueError("missing archive accepted")
    def run(args, code, data=b""):
        result = sp.run([exe, *args], input=data, capture_output=True, timeout=10)
        if result.returncode != code:
            raise ValueError("unexpected command exit code")
        return result.stdout, result.stderr

    example, err = run(["example", "--json"], 0)
    if err or json.loads(example) != dict(ok=True, network="example", payment=2_000_000, fee=2000, change=998_000):
        raise ValueError("example approval")
    out, err = run(["example", "--reject"], 1)
    if out or b"Change amount or receiver" not in err:
        raise ValueError("missing human-readable rejection")
    marker = "private-input-sentinel"
    for args, data in [(["review", marker], b""), (["review"], marker.encode())]:
        out, err = run(args, 2, data)
        if out or not err or marker.encode() in err:
            raise ValueError("invalid input leaked")
    for args in (["--help"], ["--version"], ["example"]):
        out, err = run(args, 0)
        if not out or err:
            raise ValueError("missing command output")


def gate(root, target, cache, head, prev, git, case, exe):
    first = git("log", "--first-parent", "--reverse", "--diff-filter=A",
                "--format=%H", head, "--", "tools/command_perf.py").splitlines()[0]
    if git("diff", "--name-only", first, head, "--", "tools/command_perf.py"):
        raise ValueError("command workload changed, create a new version")
    refs = dict(fixed=first, previous=first if first == head else prev)
    if first != head and not git("ls-tree", prev, "tools/command_perf.py"):
        refs["previous"] = first
    trials = {}
    for ref in dict.fromkeys(refs.values()):
        with tempfile.TemporaryDirectory() as tmp:
            reference = exe
            if ref != head:
                # The first benchmark can also be reconstructed on a fresh checkout.
                folder = Path(tmp)
                src = folder / "src"
                sp.run(["git", "archive", "--format=zip", "-o", folder / "src.zip", ref],
                       check=True, cwd=root)
                with zipfile.ZipFile(folder / "src.zip") as archive:
                    archive.extractall(src)
                reference = build(src, target, folder / "bin")
                receipt = cache / (ref + ".json")
                if receipt.exists():
                    old = json.loads(receipt.read_text())
                    if old["verdict"] != "pass" or old["commands"]["sha256"] != digest(reference):
                        raise ValueError("changed command reference")
            trials[ref] = measure(exe, reference, case)
    for result in trials.values():
        print("Command review", result, flush=True)
        if result["verdict"] != "pass":
            raise ValueError("command performance failed or inconclusive")
    return dict(sha256=digest(exe), references=refs, trials=trials, limits=BUDGET, verdict="pass")
