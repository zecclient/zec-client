"""Build the optional Windows proof editor from locally trusted compiler installations."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import tempfile

import check

APP = ("ZecPlayground.exe", "ZecPlayground.dll", "ZecPlayground.deps.json",
       "ZecPlayground.runtimeconfig.json")


def inputs():
    lean = ["lean", "+leanprover/lean4:v4.37.0"]
    prefix = Path(check.output(*lean, "--print-prefix"))
    if "version 4.37.0," not in check.output(*lean, "--version"):
        raise ValueError("Lean 4.37.0 required")
    files = {}
    for key, name, version in (("rattle", "rattlec", "rattlec 0.4.0"), ("z3", "z3", "Z3 version 5.1.0")):
        binary = Path(check.config(key) or shutil.which(name) or "").resolve(strict=True)
        if not binary.is_file() or check.output(binary, "--version").split()[:len(version.split())] != version.split():
            raise ValueError("expected " + version)
        files["bin/" + name + ".exe"] = binary
    for name in ("lean.exe", "libc++.dll", "libInit_shared.dll", "libleanshared.dll",
                 "libleanshared_1.dll", "libleanshared_2.dll", "libleanshared_3.dll", "zlib1.dll"):
        files["bin/" + name] = prefix / "bin" / name
    lib = prefix / "lib/lean"
    for module in ("Init", "Std"):
        for src in (*lib.glob(module + ".*"), *(lib / module).rglob("*")):
            if src.suffix in (".ir", ".sig", ".olean", ".private", ".server") and src.is_file():
                files[src.relative_to(prefix).as_posix()] = src
    return files


def fingerprint(files):
    digest = hashlib.sha256()
    for relative, src in sorted(files.items()):
        digest.update(relative.encode() + b"\0" + bytes.fromhex(check.digest(src)))
    return digest.hexdigest()


def stage(folder, files):
    digest = fingerprint(files)
    root = folder / "runtime"
    if not root.exists():
        with tempfile.TemporaryDirectory(dir=folder) as scratch:
            new = Path(scratch) / "runtime"
            new.mkdir()
            # Read access only on the fresh compiler copy. Never re-ACL a user's installation.
            sp.run(["icacls", new, "/grant", "*S-1-15-2-2:(OI)(CI)RX"], stdout=sp.PIPE, check=True)
            for relative, src in files.items():
                out = new / relative
                out.parent.mkdir(exist_ok=True, parents=True)
                shutil.copyfile(src, out)
            # Check the copy before the editor sees it. The editor checks again on first use.
            if fingerprint({name: new / name for name in files}) != digest:
                raise ValueError("staged compiler files changed")
            new.rename(root)
    return digest


def compile_app(source, folder, digest):
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
    sp.run(["dotnet", "build", "-c", "Release", "-v", "quiet", "--nologo",
            "-p:CompilerDigest=" + digest, "-o", folder], cwd=source / "playground",
           env=env, timeout=180, check=True)
    return {name: check.digest(folder / name) for name in APP}


def build(folder):
    folder.mkdir(exist_ok=True, parents=True)
    digest = stage(folder, inputs())
    return dict(runtime_sha256=digest, files=compile_app(check.ROOT, folder, digest))


def limits(metrics):
    mib = 1024 * 1024
    caps = dict(verify_ms=20_000, ready_ms=2500, ui_peak_bytes=200*mib, cancel_ms=1000)
    for i in range(3):
        caps[f"lean_{i}_ms"] = 3000 if i == 0 else 2000
        caps[f"lean_{i}_bytes"] = 600*mib
        caps[f"rattle_{i}_ms"] = 1000 if i == 0 else 500
        caps[f"rattle_{i}_bytes"] = 64*mib
    if set(metrics) != set(caps):
        raise ValueError("incomplete playground metrics")
    for name, cap in caps.items():
        if type(metrics[name]) is not int or not 0 < metrics[name] <= cap:
            raise ValueError(f"playground budget exceeded for {name}: {metrics[name]} / {cap}")


def verify(folder, preview=None):
    with tempfile.TemporaryDirectory() as d:
        scratch = Path(d)
        env = dict(os.environ, TMP=d, TEMP=d)
        env.pop("ZEC_PLAYGROUND_PREVIEW", None)
        def run(path):
            return sp.run([path / APP[0], "--check"], cwd=scratch, env=env,
                          capture_output=True, timeout=120)
        bad = scratch / "broken"
        (bad / "runtime").mkdir(parents=True)
        for name in APP:
            shutil.copyfile(folder / name, bad / name)
        (bad / "runtime/unexpected.txt").write_bytes(b"changed")
        result = run(bad)
        if result.returncode != 1 or b"Toolchain changed" not in result.stderr:
            raise ValueError("unexpected compiler tree did not fail closed")
        if preview is not None:
            env["ZEC_PLAYGROUND_PREVIEW"] = "1"
        result = run(folder)
        if result.returncode or not result.stdout.startswith(b"ready"):
            raise ValueError("playground checks failed: " + result.stderr.decode(errors="replace")[:700])
        metrics = json.loads(result.stdout.splitlines()[-1])
        limits(metrics)
        if list(scratch.glob("ZecProof-*")):
            raise ValueError("source directory left after run")
        if preview is not None:
            shutil.copyfile(scratch / "preview.png", preview)
        return dict(verdict="pass", metrics=metrics)


def gate(folder):
    report = build(folder)
    report.update(verify(folder, folder.parent / "playground.png"))
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="run the isolated checks and performance limits")
    args = parser.parse_args()
    os.chdir(check.ROOT)
    folder = check.ROOT / "target/ZecPlayground"
    build(folder)
    if args.check:
        print(verify(folder))
    print("Ready: target/ZecPlayground/ZecPlayground.exe")


if __name__ == "__main__":
    main()
