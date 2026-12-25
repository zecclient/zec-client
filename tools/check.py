"""Run the Windows x64 release gate on a clean, committed topic branch."""
import ctypes as ct
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess as sp
import sys
import tempfile
import zipfile
from perf import compare, LIMITS
from proofs import check_proofs
import transfer
import workflow
import desktop
import sdk
import commands

ROOT = Path(__file__).resolve().parents[1]


def checked(*cmd, **kw):
    return sp.run(cmd, check=True, **kw)


def output(*cmd):
    return sp.check_output(cmd, text=True).strip()


def git(*args):
    return output("git", *args)


def config(key):
    return sp.run(["git", "config", "--get", "zec." + key], text=True,
                  stdout=sp.PIPE).stdout.strip()


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def configure():
    if sys.platform != "win32" or ct.sizeof(ct.c_void_p) != 8:
        raise ValueError("Windows x64 required for the peak working set probe")
    if config("cargoHome"):
        os.environ["CARGO_HOME"] = config("cargoHome")
    if config("target"):
        os.environ["CARGO_TARGET_DIR"] = config("target")
    os.environ["CARGO_NET_OFFLINE"] = "true"
    os.environ["PYTHONDONTWRITEBYTECODE"] = "1"
    if not os.environ.get("LIB"):
        # Allow machines with a partial newer VS installation to use a complete CRT.
        roots = [Path(os.environ[v]) for v in ("ProgramFiles", "ProgramFiles(x86)")]
        crt = sorted(p for base in roots for p in base.glob(
            "Microsoft Visual Studio/*/*/VC/Tools/MSVC/*/lib/x64/msvcrt.lib"))[-1]
        sdk = sorted(roots[1].glob("Windows Kits/10/Lib/*/um/x64/kernel32.lib"))[-1]
        os.environ["LIB"] = os.pathsep.join(map(str, (
            crt.parent, sdk.parent, sdk.parents[2] / "ucrt/x64")))
        msvc = crt.parents[2]
        inc = sdk.parents[4] / "Include" / sdk.parents[2].name
        os.environ.setdefault("CC", str(msvc / "bin/Hostx64/x64/cl.exe"))
        os.environ.setdefault("INCLUDE", os.pathsep.join(map(str, (
            msvc / "include", inc / "ucrt", inc / "shared", inc / "um"))))
    # Avoid leaking each builder's profile directory in dependency panic locations.
    home=Path(os.environ.get("CARGO_HOME",Path.home()/".cargo")).resolve()
    os.environ["CARGO_ENCODED_RUSTFLAGS"]=chr(31).join((
        f"--remap-path-prefix={home}=/cargo", "-Clink-arg=/Brepro"))
    rust = output("rustc", "-Vv")
    cargo = output("cargo", "-V")
    if not rust.startswith("rustc 1.100.1 ") or not cargo.startswith("cargo 1.100.1 "):
        raise ValueError("select Rust and Cargo 1.100.1")
    return dict(cpu=output("reg", "query", r"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                           "/v", "ProcessorNameString").split("REG_SZ")[-1].strip(),
                logical_cores=os.cpu_count(), system=platform.platform(),
                power=output("powercfg", "/getactivescheme"), rust=rust, cargo=cargo,
                python=platform.python_version(), build_flags=["remap Cargo home", "/Brepro"],
                dotnet=sp.check_output(["dotnet","--version"],cwd="desktop",text=True).strip())


def audit(files):
    forbidden = {"target", "build", "reports", "data", "secrets", "private", ".git", "wallet",
                 "artifacts", "node_modules", "obj", "backup", "backups"}
    for name in files:
        p = Path(name.lower())
        if (set(p.parts) & forbidden or p.name.startswith(".env") or
                (p.stem in {"seed", "mnemonic", "wallet", "password", "credentials", "secret"}
                 and name != "desktop/Wallet.xaml") or
                p.suffix not in {".rs", ".toml", ".lock", ".py", ".txt", ".md", ".json",
                                 ".lean", ".rt", ".csv", ".cs", ".csproj", ".ico", ".svg", ".xaml"} and
                p.name not in {".gitignore", ".gitattributes"} and
                name not in {"desktop/Assets/Ghost.png", "desktop/Assets/Skyline.png",
                             "docs/mainnet.png", "docs/terminal.png", "docs/playground.png"}):
            raise ValueError("unexpected tracked file: " + name)


def require_pass(report, expected=LIMITS):
    if not report or report.get("verdict") != "pass" or not report.get("pairs") or (
            set(report.get("metrics", {})) != set(expected)):
        raise ValueError("missing, inconclusive or failing gate")


def clean():
    if git("status", "--porcelain", "--untracked-files=all"):
        raise ValueError("commit the candidate on a topic branch before testing")
    audit(git("ls-files").splitlines())
    return git("rev-parse", "HEAD")


def build_cli(target):
    # Including examples here would unify dev-dependency features into the CLI.
    checked("cargo","build","--locked","--release","--workspace","--bins","--quiet")
    return target/"release"/"zec-lab.exe"


def testnet_cargo(folder, target, *args):
    env = dict(os.environ, CARGO_TARGET_DIR=str(target)+"-testnet")
    checked("cargo", *args, cwd=folder/"testnet", env=env)


def build_testnet(folder, target):
    testnet_cargo(folder,target,"build","--locked","--release","--bins","--quiet")
    shutil.copyfile(Path(str(target)+"-testnet")/"release/zec-wallet.exe",
                    target/"release/zec-wallet.exe")


def check_payment(folder, target, package):
    import payment_replay
    testnet_cargo(folder, target, "build", "--quiet", "--locked", "--release", "--example", "synthetic")
    generator = Path(str(target) + "-testnet") / "release/examples/synthetic.exe"
    result = payment_replay.exercise(package, generator)
    print("Synthetic mainnet payment", result, flush=True)
    return result


def build(folder, target):
    checked("cargo", "build", "--quiet", "--locked", "--release", "--workspace",
            "--examples", cwd=folder)
    return target / "release/examples"


def binaries(rev, head, cache, target):
    dest = cache / rev
    stamp = dest / "checksums.json"
    if head != rev and stamp.exists():
        for name, sha in json.loads(stamp.read_text()).items():
            if digest(dest / name) != sha:
                raise ValueError("baseline binary changed")
        return dest
    dest.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=cache) as temp:
        path = Path(temp)
        if rev != head:
            archive = path / "source.zip"
            checked("git", "archive", "--format=zip", "-o", archive, rev)
            with zipfile.ZipFile(archive) as z:
                z.extractall(path)
        else:
            path = ROOT
        compiled = build(path, target)
        if (path/"testnet").exists():
            testnet_cargo(path,target,"build","--quiet","--release","--locked","--example","sync")
            shutil.copyfile(Path(str(target)+"-testnet")/"release/examples/sync.exe",compiled/"sync.exe")
        if (path/"testnet/examples/sdk_review.rs").exists():
            testnet_cargo(path,target,"build","--quiet","--release","--locked","--example","sdk_review")
            shutil.copyfile(Path(str(target)+"-testnet")/"release/examples/sdk_review.exe",compiled/"sdk_review.exe")
        checksums = {}
        for name in json.loads((path / "tools/budgets.json").read_text()):
            file = name + ".exe"
            shutil.copyfile(compiled / file, dest / file)
            checksums[file] = digest(dest / file)
        stamp.write_text(json.dumps(checksums))
    return dest


def gate(report, cache, scratch):
    report["machine"] = configure()
    checked(sys.executable, "-m", "unittest", "discover", "-s", "tools")
    checked("cargo", "fmt", "--all", "--", "--check")
    checked("cargo", "clippy", "--quiet", "--locked", "--release", "--workspace",
            "--all-targets", "--", "-D", "warnings")
    checked("cargo", "test", "--locked", "--release", "--workspace", "--quiet")
    report["proofs"] = check_proofs(config)
    import playground
    report["playground"] = playground.gate(cache / report["revision"] / "playground")
    print("Playground", report["playground"]["metrics"], flush=True)
    head = report["revision"]
    target = Path(output("cargo", "locate-project", "--workspace", "--message-format", "plain")).parent
    target = Path(os.environ.get("CARGO_TARGET_DIR", target / "target")).resolve()
    lab=build_cli(target)
    testnet_cargo(ROOT,target,"fmt","--all","--","--check")
    testnet_cargo(ROOT,target,"clippy","--quiet","--locked","--release","--workspace","--all-targets","--","-D","warnings")
    build_testnet(ROOT,target)
    report["session"]=workflow.exercise(lab, scratch)
    os.environ["ZEC_SCAN_FIXTURE"]=str(scratch/"1")
    main = "refs/heads/main"
    if sp.run(["git","show-ref","--verify","--quiet",main]).returncode:
        if git("rev-list","--count",head) != "1":
            raise ValueError("missing main history")
        main = head
    prev = git("rev-parse", main)
    if prev == head and git("rev-list", "--count", head) != "1":
        prev = git("rev-parse", head + "^1")
    checked("git","merge-base","--is-ancestor",prev,head)
    cli = commands.build(ROOT, target, cache / head / "tools")
    commands.smoke(cli)
    def measure_cli(case):
        report["commands"] = commands.gate(ROOT, target, cache, head, prev, git, case, cli)
        # Keep the results for both references even when promotion is blocked.
        for ref in report["commands"]["references"].values():
            require_pass(report["commands"]["trials"].get(ref))
    report["sdk"] = sdk.verify(ROOT, target, cli, measure_cli)
    report["desktop"] = desktop.verify(lab,cache,head,prev,git)
    report["payment_replay"] = check_payment(ROOT, target, cache / head / "package")
    budgets = json.loads(Path("tools/budgets.json").read_text())
    old = json.loads(git("show", prev + ":tools/budgets.json"))
    if not budgets or any(budgets.get(k) != v for k,v in old.items()):
        raise ValueError("lost workload or changed fixed budget")
    workloads = report["workloads"] = {}
    bins = {head:binaries(head, head, cache, target)}
    for name, bounds in budgets.items():
        path = bounds.get("crate","core") + "/examples/" + name + ".rs"
        base = git("log","--first-parent","--reverse","--diff-filter=A","--format=%H",
                   head,"--",path).splitlines()[0]
        fixture = "fixtures/" + bounds["fixture"]
        support = ["testnet/tests/common"] if name in ("sync", "sdk_review") else ["core/benches/support"]
        if name == "sdk_review":
            support.append("testnet/tests/support/blocks.rs")
        if git("diff","--name-only",base,head,"--",fixture,*support,path):
            raise ValueError("workload changed, create a new version")
        refs = {"fixed":base, "previous":prev if name in old else base}
        workloads[name] = dict(fixture_sha256=digest(Path(fixture)), bounds=bounds,
                               references=refs, trials={}, samples_per_run=bounds.get("samples",5001))
        for rev in set(refs.values()) - bins.keys():
            bins[rev] = binaries(rev, head, cache, target)
    # Keep paired work on the same logical processor. No system settings change.
    for name, row in workloads.items():
        if not ct.windll.kernel32.SetProcessAffinityMask(ct.c_void_p(-1), 1 << (min(7, os.cpu_count())-1)):
            raise ct.WinError()
        exe = name + ".exe"
        if name == "transfer":
            # Use one hardware thread on each physical core for proof generation.
            mask = sum(1 << i for i in range(0,min(8, os.cpu_count()),2))
            if not ct.windll.kernel32.SetProcessAffinityMask(ct.c_void_p(-1), mask):
                raise ct.WinError()
        for rev in dict.fromkeys(row["references"].values()):
            args = (bins[rev] / exe, bins[head] / exe, budgets[name])
            if name == "transfer":
                records = row.setdefault("measurements", {})[rev] = []
                row["affinity_mask"] = mask
                result = transfer.compare(*args, records)
            else:
                result = compare(*args)
            row["trials"][rev] = result
            print(name, rev[:9], result, flush=True)
            require_pass(result, budgets[name].get("limits", LIMITS))
    if clean() != head:
        raise ValueError("source changed during gate")
    report["verdict"] = "pass"


def main():
    os.chdir(ROOT)
    head = clean()
    cache = Path(git("rev-parse", "--git-common-dir")).resolve() / "zec-gate"
    cache.mkdir(exist_ok=True)
    report = dict(revision=head, verdict="fail")
    try:
        with tempfile.TemporaryDirectory() as scratch:
            gate(report, cache, Path(scratch))
    finally:
        dest = cache / (head + ".json")
        dest.write_text(json.dumps(report, indent=2))
        print(report["verdict"], dest)


if __name__ == "__main__":
    main()
