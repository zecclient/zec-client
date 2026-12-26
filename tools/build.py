"""Build the complete Windows preview with no proof toolchain or wallet data."""
import argparse
import os
from pathlib import Path
import subprocess as sp
import tempfile

import check
import desktop


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tools", action="store_true", help="build only the offline developer CLI")
    args = parser.parse_args()
    root = check.ROOT
    os.chdir(root)
    # Fetch only versions pinned by the two lockfiles before going offline.
    for folder in ([root / "testnet"] if args.tools else [root, root / "testnet"]):
        sp.run(["cargo", "fetch", "--locked"], cwd=folder, check=True)
    if not args.tools:
        sp.run(["dotnet", "restore", "--locked-mode", "-p:NuGetAudit=true"], cwd="checkout", check=True)
    check.configure()
    target = root / "target"
    os.environ["CARGO_TARGET_DIR"] = str(target)
    if args.tools:
        import commands
        exe = commands.build(root, target, target / "ZecTools")
        commands.smoke(exe)
        print("Ready: target/ZecTools/zec.exe")
        return
    lab = check.build_cli(target)
    check.build_testnet(root, target)
    with tempfile.TemporaryDirectory(dir=target) as tmp:
        package = Path(tmp) / "ZecClient"
        desktop.build(lab, package)
        out = target / "ZecClient"
        out.mkdir(exist_ok=True)
        for name in desktop.FILES:
            os.replace(package / name, out / name)
    print("Ready: target/ZecClient/ZecClient.exe")


if __name__ == "__main__":
    main()
