"""Build an independent Rust consumer and compare its decisions with the wallet."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import tempfile


def external_example(root, target, scratch):
    project = scratch / "consumer"
    project.mkdir()
    src = root / "testnet" / "sdk"
    # The consumer must build without wallet-only dependency features.
    manifest = f"""[package]
name = "review-example"
version = "0.1.0"
edition = "2024"
publish = false

[workspace]

[dependencies]
zec-client-sdk = {{path = {json.dumps(src.as_posix())}, features = ["json"]}}
serde_json = "=1.0.157"

[[bin]]
name = "review-example"
path = "main.rs"
"""
    (project / "Cargo.toml").write_text(manifest, encoding="utf8")
    shutil.copyfile(src / "examples/review.rs", project / "main.rs")
    lock = root / "testnet/Cargo.lock"
    shutil.copyfile(lock, project / "Cargo.lock")
    dest = Path(str(target) + "-sdk")
    env = dict(os.environ, CARGO_TARGET_DIR=str(dest))
    sp.run(["cargo", "metadata", "--offline", "--format-version", "1", "--filter-platform",
            "x86_64-pc-windows-msvc"], cwd=project, env=env, check=True, stdout=sp.DEVNULL)
    def checksums(path):
        return set(re.findall(r'^checksum = "([a-f0-9]{64})"$', path.read_text(), re.M))
    selected = checksums(project / "Cargo.lock")
    if not selected or not selected <= checksums(lock):
        raise ValueError("unexpected SDK dependency")
    sp.run(["cargo", "build", "--locked", "--offline", "--release", "--quiet"],
           cwd=project, env=env, check=True)
    return dest / "release/review-example.exe"


def check_consumer(exe, cases, cli=None):
    count = 0
    for network in ("main", "test"):
        case = json.loads((cases / (network + ".json")).read_bytes())
        expected = case["expected"]
        original = case["input"]
        if expected["network"] != network or original["network"] != network:
            raise ValueError("SDK fixture network mismatch")

        def run(input_bytes, code, error=b""):
            nonlocal count
            response = sp.run([exe], input=input_bytes, capture_output=True, timeout=10)
            if (response.returncode != code or response.stderr.strip() != error or
                    (code != 0 and response.stdout)):
                raise ValueError("unexpected SDK example result on case " + str(count + 1))
            if cli is not None:
                answer = sp.run([cli, "review", "--json"], input=input_bytes, capture_output=True, timeout=10)
                wanted = (dict(ok=False, error=error.decode()) if code else
                          dict(ok=True, network=network, **json.loads(response.stdout)))
                if answer.returncode != code or answer.stderr or json.loads(answer.stdout) != wanted:
                    raise ValueError("command differs from SDK on case " + str(count + 1))
            count += 1
            return response.stdout

        def encode(**changes):
            return json.dumps(dict(original, **changes)).encode()

        amounts = dict(payment=expected["amount"], fee=expected["fee"], change=expected["change"])
        if (amounts != dict(payment=2_000_000, fee=2000, change=2_998_000) or
                json.loads(run(encode(), 0)) != amounts):
            raise ValueError("SDK amounts differ from wallet")
        run(encode(network="test" if network == "main" else "main"), 1, b"Network")
        run(encode(pczt=case["other"]), 1, b"Amount")
        run(encode(amount=original["amount"] + 1), 1, b"Amount")
        run(encode(fee=original["fee"] + 1), 1, b"Fee")
        run(encode(max_fee=original["fee"] - 1), 1, b"Fee")
        run(encode(change_receiver="00" * 43), 1, b"Change")
        run(encode(recipient="invalid"), 1, b"Receiver")
        run(encode(nullifiers=[]), 1, b"WrongInput")
        run(encode(nullifiers=original["nullifiers"] * 2), 1, b"WrongInput")
        run(encode(nullifiers=[case["padding"]]), 1, b"WrongInput")
        run(encode(nullifiers=original["nullifiers"] + [case["padding"]]), 1, b"WrongInput")
        run(encode(anchor=[0] * 32), 1, b"WrongInput")
        run(encode(target=original["target"] + 1), 1, b"Expired")
        run(encode(pczt="0001"), 1, b"InvalidProposal")
        run(encode(unexpected=True), 2, b"Invalid input")
        run(b" " * (512 * 1024 + 1), 2, b"Invalid input size")
    return dict(verdict="pass", cases=count, networks=["main", "test"])


def verify(root, target, cli=None, benchmark=None):
    with tempfile.TemporaryDirectory() as folder:
        scratch = Path(folder).resolve()
        cases = scratch / "cases"
        cases.mkdir()
        env = dict(os.environ, CARGO_TARGET_DIR=str(target) + "-testnet", ZEC_REVIEW_CASES=str(cases))
        sp.run(["cargo", "test", "--quiet", "--locked", "--release", "--workspace"],
               env=env, cwd=root / "testnet", check=True)
        exe = external_example(root, target, scratch)
        result = check_consumer(exe, cases, cli)
        print("External SDK consumer", result, flush=True)
        if benchmark is not None:
            benchmark(json.loads((cases / "main.json").read_bytes()))
        return result


if __name__ == "__main__":
    import check
    os.chdir(check.ROOT)
    check.configure()
    verify(check.ROOT, Path(os.environ.get("CARGO_TARGET_DIR", check.ROOT / "target")).resolve())
