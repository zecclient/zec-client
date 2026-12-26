"""Rebuild a tested revision from a source archive and compare unsigned outputs."""
import argparse
import json
import os
from pathlib import Path
import shutil
import tempfile
import zipfile

import check
import desktop
import commands
import playground


def require_matching(expected, actual):
    if set(expected)!=set(desktop.FILES) or expected!=actual:
        changed=sorted(n for n in set(desktop.FILES)|set(actual)|set(expected)
                       if n not in desktop.FILES or n not in expected or expected[n]!=actual.get(n))
        raise ValueError("missing or changed unsigned release file: "+", ".join(changed))


def release(destination):
    os.chdir(check.ROOT)
    head=check.clean()
    if head!=check.git("rev-parse","main"):
        raise ValueError("release only a tested main revision")
    cache=Path(check.git("rev-parse","--git-common-dir")).resolve()/"zec-gate"
    report=json.loads((cache/(head+".json")).read_text())
    if report["revision"]!=head or report["verdict"]!="pass":
        raise ValueError("gate receipt does not cover this revision")
    tested=cache/head/"package"
    expected=report["desktop"]["files"]
    require_matching(expected,{name:desktop.sha(tested/name) for name in desktop.FILES})
    tested_cli = cache / head / "tools" / "zec.exe"
    if report["commands"]["verdict"] != "pass" or desktop.sha(tested_cli) != report["commands"]["sha256"]:
        raise ValueError("untested developer executable")
    check.configure()
    editor = report["playground"]
    if editor["verdict"] != "pass":
        raise ValueError("missing playground checks")
    playground.limits(editor["metrics"])
    if playground.fingerprint(playground.inputs()) != editor["runtime_sha256"]:
        raise ValueError("local proof toolchain changed")
    if {name: desktop.sha(cache / head / "playground" / name) for name in playground.APP} != editor["files"]:
        raise ValueError("tested playground changed")
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp)
        source=root/"source"
        package=root/"build"
        archive=root/"src.zip"
        check.checked("git","archive","--format=zip","-o",archive,head)
        with zipfile.ZipFile(archive) as z:
            z.extractall(source)
        try:
            os.chdir(source)
            os.environ["CARGO_TARGET_DIR"]=str(root/"target")
            lab=check.build_cli(root/"target")
            check.build_testnet(source,root/"target")
            rebuilt=desktop.build(lab,package)
            require_matching(expected,rebuilt)
            desktop.run(package,root,"smoke")
            desktop.suite_test(package,root)
            desktop.terminal_test(package,root)
            desktop.testnet_test(package,root)
            desktop.mainnet_test(package,root)
            report["rebuilt_payment_replay"] = check.check_payment(source, root/"target", package)
            desktop.pack(package,root/"rebuilt.zip")
            desktop.pack(tested,root/"tested.zip")
            if desktop.sha(root/"tested.zip")!=desktop.sha(root/"rebuilt.zip"):
                raise ValueError("archive digests differ")
            cli = commands.build(source, root/"target", root/"developer")
            if desktop.sha(cli) != desktop.sha(tested_cli):
                raise ValueError("developer executables differ")
            commands.smoke(cli)
            commands.verify_archive(cli, root/"tested.zip", desktop.sha(root/"rebuilt.zip"))
            if playground.compile_app(source, root/"editor", editor["runtime_sha256"]) != editor["files"]:
                raise ValueError("playground executables differ")
        finally:
            os.chdir(check.ROOT)
        if check.clean()!=head:
            raise ValueError("source changed")
        destination.mkdir(parents=True,exist_ok=False)
        stem="ZecClient-"+desktop.VERSION+"-win-x64"
        asset=destination/(stem+".zip")
        shutil.copyfile(root/"tested.zip",asset)
        with zipfile.ZipFile(asset) as z:
            z.extractall(destination)
        require_matching(expected,{name:desktop.sha(destination/"ZecClient"/name) for name in desktop.FILES})
        report["rebuild"]=dict(archive_sha256=desktop.sha(asset),lock_sha256=desktop.sha(Path("Cargo.lock")),
                                testnet_lock_sha256=desktop.sha(Path("testnet/Cargo.lock")),
                                files=rebuilt,scope="same Windows host, new source and target directories")
        (destination/"evidence.json").write_text(json.dumps(report,indent=2)+"\n")
        tools = destination / "ZecTools"
        tools.mkdir()
        shutil.copyfile(cli, tools/"zec.exe")
        if desktop.sha(tools/"zec.exe") != report["commands"]["sha256"]:
            raise ValueError("developer executable changed")
        (destination/"SHA256SUMS.txt").write_text(
            desktop.sha(asset)+"  "+asset.name+"\n"+desktop.sha(cli)+"  ZecTools/zec.exe\n")
        shutil.copyfile(cache/head/"desktop-test/ready.png",destination/"Preview.png")
        shutil.copyfile(cache/head/"desktop-test/testnet-new.png",destination/"Testnet.png")
        shutil.copyfile(cache/head/"desktop-test/mainnet-new.png",destination/"Mainnet.png")
        shutil.copyfile(cache/head/"desktop-test/terminal-offline.png",destination/"Terminal.png")
        shutil.copyfile(cache/head/"playground.png",destination/"Playground.png")
        print(desktop.sha(asset),asset.name)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("new_directory",type=Path)
    release(parser.parse_args().new_directory.resolve())
