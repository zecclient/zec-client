"""Build the unsigned Windows package, run its UI workflow and check offline startup."""
import ctypes as ct
import hashlib
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess as sp
import time
import tempfile
import zipfile

from perf import ROUNDS

CHECKOUT = ("ZecCheckout.exe", "ZecCheckout.dll", "ZecCheckout.deps.json", "ZecCheckout.runtimeconfig.json",
            "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.Wpf.dll",
            "WebView2Loader.dll", "WebView2-LICENSE.txt", "WebView2-NOTICE.txt")
FILES = CHECKOUT + ("ZecClient.exe","ZecClient.dll","ZecClient.deps.json","ZecClient.runtimeconfig.json",
         "zec-lab.exe","zec-inspect.exe","zec-wallet.exe","FIRST-RUN.md")
VERSION = "0.1.0-beta.9"
WALLET_VERSION = "0.1.0-beta.9"
LAB_VERSION = "0.1.0-beta.3"


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def build(lab, package):
    package.mkdir(parents=True,exist_ok=True)
    env=dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
             DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
    sp.run(["dotnet","build","-c","Release","--nologo","-v","quiet","-o",package],
           cwd="desktop",env=env,check=True,timeout=180)
    with tempfile.TemporaryDirectory() as output:
        sp.run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "quiet", "-o", output,
                "-p:RestoreLockedMode=true", "-p:NuGetAudit=false", "-p:RestoreSources=" + output],
               cwd="checkout", env=env, check=True, timeout=120)
        for name in CHECKOUT:
            shutil.copyfile(Path(output) / name, package / name)
    shutil.copyfile(lab,package/"zec-lab.exe")
    shutil.copyfile(lab.with_name("zec-inspect.exe"),package/"zec-inspect.exe")
    shutil.copyfile(lab.with_name("zec-wallet.exe"),package/"zec-wallet.exe")
    if sp.check_output([package/"zec-wallet.exe","--version"],text=True).strip()!="zec-wallet "+WALLET_VERSION:
        raise ValueError("wrong wallet version")
    shutil.copyfile("FIRST-RUN.md",package/"FIRST-RUN.md")
    if set(p.name for p in package.iterdir()) != set(FILES):
        raise ValueError("unexpected package contents")
    if sp.check_output([package/"zec-lab.exe","--version"],text=True).strip()!="zec-lab "+LAB_VERSION:
        raise ValueError("wrong lab version")
    for name in FILES:
        blob=(package/name).read_bytes().lower()
        for enc in ("utf-8","utf-16-le"):
            if str(Path.home()).lower().encode(enc) in blob:
                raise ValueError("local profile in "+name)
    return {name:sha(package/name) for name in FILES}


def run(package, folder, mode, port=None):
    env=dict(os.environ,PATH=str(Path(os.environ["SystemRoot"])/"System32"),ZEC_DESKTOP_TEST="1",
             DOTNET_CLI_TELEMETRY_OPTOUT="1")
    if port is not None:
        env["ZEC_REPLAY_PORT"]=str(port)
    marker=folder/"desktop-pass.txt"
    marker.unlink(missing_ok=True)
    start=time.perf_counter()
    with sp.Popen([package/"ZecClient.exe","--"+mode],cwd=folder,env=env,
                  creationflags=sp.CREATE_NO_WINDOW) as child:
        try:
            code=child.wait(timeout=120)
        except sp.TimeoutExpired:
            child.kill()
            raise
        ms=(time.perf_counter()-start)*1000
        if code or not marker.exists():
            raise ValueError("desktop "+mode+" failed")
        counters=(ct.c_size_t*9)()
        counters[0]=ct.sizeof(counters)
        if not ct.windll.psapi.GetProcessMemoryInfo(ct.c_void_p(int(child._handle)),ct.byref(counters),ct.sizeof(counters)):
            raise ct.WinError()
        peak=counters[1]
    if not 0 < peak <= 220*1024*1024 or (mode=="probe" and ms>2500):
        raise ValueError("UI process exceeded absolute budget")
    return ms,peak,marker.read_text()


def measure(reference, candidate, folder):
    # Include engine spawn, first status, initial layout and orderly shutdown.
    pairs=[]
    for i in range(max(ROUNDS)):
        a,b=(candidate,reference) if i%2 else (reference,candidate)
        x,y=run(a,folder,"probe")[:2],run(b,folder,"probe")[:2]
        pairs.append((y,x) if i%2 else (x,y))
        n=len(pairs)
        if n not in ROUNDS:
            continue
        result={"pairs":n}
        passed=True
        for k,key,limit in ((0,"launch_cycle_ms",1.05),(1,"peak_bytes",1.10)):
            ratios=[c[k]/r[k] for r,c in pairs]
            wins=sum(v<=limit for v in ratios)
            result[key]=dict(median=round(statistics.median(c[k] for _,c in pairs),2),
                             change_pct=round(100*(statistics.median(ratios)-1),3),pairs_in_budget=wins)
            if n-wins>=ROUNDS[n]:
                raise ValueError("desktop regression: "+str(result))
            passed=passed and wins>=ROUNDS[n]
        if passed:
            return result
    raise ValueError("inconclusive desktop comparison: "+str(result))


def verify(lab, cache, head, prev, git):
    package=cache/head/"package"
    hashes=build(lab,package)
    frames=cache/head/"desktop-test"
    frames.mkdir(exist_ok=True)
    _,peak,values=run(package,frames,"smoke")
    ticks,stall=map(int,values.split())
    suite=suite_test(package,frames)
    terminal=terminal_test(package,frames)
    testnet=testnet_test(package,frames)
    mainnet=mainnet_test(package,frames)
    first=git("log","--reverse","--first-parent","--diff-filter=A","--format=%H",
              head,"--","desktop/ZecClient.csproj").splitlines()[0]
    refs={"fixed":first,"previous":first if head==first else prev}
    trials={}
    for ref in dict.fromkeys(refs.values()):
        ref_dir=cache/ref/"package"
        if ref!=head:
            old=json.loads((cache/(ref+".json")).read_text())
            if old["verdict"]!="pass" or any(sha(ref_dir/k)!=v for k,v in old["desktop"]["files"].items()):
                raise ValueError("missing or changed desktop baseline")
        trials[ref]=measure(ref_dir,package,frames)
        print("Desktop",ref[:9],trials[ref],flush=True)
    return dict(files=hashes,references=refs,trials=trials,ui_ticks=ticks,suite=suite,terminal=terminal,testnet=testnet,mainnet=mainnet,
                peak_during_smoke=peak,max_ui_stall_ms=stall,verdict="pass")


def suite_test(package, folder):
    elapsed, peak, value = run(package, folder, "suite-test")
    if value != "verified" or elapsed > 6500 or peak > 190*1024*1024:
        raise ValueError("suite workflow failed or exceeded budget")
    return dict(peak_bytes=peak, workflow_ms=round(elapsed, 2), verdict="pass")


def terminal_test(package,folder):
    shutil.copyfile("fixtures/dry.json",folder/"dry.json")
    sp.run([package / "ZecCheckout.exe", "--checkout-test"], cwd=folder,
           env=dict(os.environ, ZEC_DESKTOP_TEST="1"), timeout=8, check=True)
    elapsed,peak,value=run(package,folder,"terminal-test")
    if value!="verified" or elapsed>8000 or peak>170*1024*1024:
        raise ValueError("terminal workflow failed or exceeded budget")
    return dict(peak_bytes=peak,workflow_ms=round(elapsed,2),verdict="pass")


def testnet_test(package,folder):
    import replay
    with replay.serve() as server:
        replay.test_worker(package,server)
        server.delay = 0.4
        elapsed,peak,value=run(package,folder,"testnet-test",server.port)
    result, stall = value.split()
    if result!="verified" or elapsed>15000 or peak>170*1024*1024 or not 0 < int(stall) <= 250:
        raise ValueError("testnet workflow failed or exceeded budget")
    return dict(peak_bytes=peak,workflow_ms=round(elapsed,2),max_ui_stall_ms=int(stall),verdict="pass")


def mainnet_test(package, folder):
    import replay
    launch, startup_peak, marker = run(package, folder, "mainnet-probe")
    if marker != "verified" or launch > 2500 or startup_peak > 170*1024*1024:
        raise ValueError("mainnet startup exceeded budget")
    with replay.serve(mainnet=True) as server:
        server.delay = 0.4
        elapsed, peak, marker = run(package, folder, "mainnet-test", server.port)
    value, stall = marker.split()
    if value != "verified" or elapsed > 15000 or peak > 170*1024*1024 or not 0 < int(stall) <= 250:
        raise ValueError("mainnet replay exceeded budget")
    return dict(launch_ms=round(launch,2), peak_bytes=peak, workflow_ms=round(elapsed,2),
                max_ui_stall_ms=int(stall), verdict="pass")


def pack(package,archive):
    with zipfile.ZipFile(archive,"w",compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for name in sorted(FILES):
            item=zipfile.ZipInfo("ZecClient/"+name,(1980,1,1,0,0,0))
            z.writestr(item,(package/name).read_bytes(),compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
