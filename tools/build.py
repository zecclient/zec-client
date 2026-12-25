"""Build the complete Windows preview with no proof toolchain or wallet data."""
import os
from pathlib import Path
import subprocess as sp
import tempfile

import check
import desktop


def main():
    root = check.ROOT
    os.chdir(root)
    # Fetch only versions pinned by the two lockfiles before going offline.
    for folder in (root, root / "testnet"):
        sp.run(["cargo", "fetch", "--locked"], cwd=folder, check=True)
    check.configure()
    target = root / "target"
    os.environ["CARGO_TARGET_DIR"] = str(target)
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
