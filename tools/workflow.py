"""Exercise the packaged protocol using only synthetic data in a fresh directory."""
import ctypes as ct
import hashlib
import json
import os
from pathlib import Path
import subprocess as sp
from time import perf_counter, sleep


def require(ok):
    if not ok:
        raise ValueError("unexpected offline lab result")


class Session:
    def __init__(self, exe, root):
        env = dict(os.environ, ZEC_LAB_HOME=str(root), RAYON_NUM_THREADS="4",
                   PATH=str(Path(os.environ["SystemRoot"]) / "System32"))
        self.process = sp.Popen([exe], stdin=sp.PIPE, stdout=sp.PIPE, text=True, env=env)
        self.errors = 0
        self.stages = []

    def send(self, command, event="status"):
        self.process.stdin.write(command+"\n")
        self.process.stdin.flush()
        self.stages = []
        for _ in range(6):
            message = json.loads(self.process.stdout.readline())
            if message["event"] == "progress":
                self.stages.append(message["stage"])
                continue
            require(message["event"] == event)
            if event == "error":
                self.errors += 1
            return message
        raise ValueError("no terminal reply")

    def __enter__(self):
        return self

    def __exit__(self, kind, *unused):
        try:
            self.process.stdin.close()
            code = self.process.wait(timeout=10)
            if kind is None:
                require(code == int(bool(self.errors)))
        finally:
            if self.process.poll() is None:
                self.process.kill()
                self.process.wait()
            self.process.stdout.close()


def cpu_seconds(child):
    ticks = [ct.c_ulonglong() for _ in range(4)]
    if not ct.windll.kernel32.GetProcessTimes(ct.c_void_p(int(child._handle)), *map(ct.byref,ticks)):
        raise ct.WinError()
    return (ticks[2].value+ticks[3].value)*1e-7


def exercise(exe, root):
    started = perf_counter()
    with Session(exe,root) as s:
        fresh = s.send("status")
        startup = (perf_counter()-started)*1000
        initial = cpu_seconds(s.process)
        sleep(0.5)
        idle = cpu_seconds(s.process)-initial
        require(startup <= 1000 and idle <= 0.016)
        require(fresh["alice"] == 3000000 and fresh["bob"] == 0 and fresh["state"] == "ready")
        require(s.send("review 0.02 1999","error")["reason"] == "Payment(Fee)")
        require(s.send("review 0.03","error")["reason"] == "Payment(Funding)")
        s.send("review 0.02&amount=2","error")
        r = s.send("review 0.02","review")
        s.send("cancel")
        s.send("approve "+r["txid"],"error")
        require(not s.stages)
        r = s.send("request zcash:"+fresh["recipient"]+"?amount=0.02","review")
        require([r[k] for k in ("amount","fee","change")] == [2000000,2000,998000])
        pending = s.send("approve "+r["txid"])
        require(s.stages == ["Signing","PreparingKey","Proving","Verifying","Saving"])
        require(pending["state"] == "pending" and pending["reserved"] == 3000000)
        require(pending["transfer"]["txid"] == r["txid"])
        pending["metrics"] = None
        s.send("approve "+r["txid"],"error")
        require(not s.stages)
    path = root/"1"
    transfer = path/"pending.tx"
    original = transfer.read_bytes()
    with Session(exe,root) as s:
        require(s.send("status") == pending)
        offline=s.send("outage")
        require(offline["source"]=="Waiting" and offline["light_checks"]==0)
        require(offline["transfer"]==pending["transfer"])
        s.send("confirm","error")
        s.send("allow other","error")
        require(s.send("wait")==offline and s.send("status")==offline)
        require(s.send("local")==pending)
        s.send("outage")
        remote=s.send("allow lab-light")
        require(remote["source"]=="Light" and remote["light_checks"]==1)
        require(remote["transfer"]==pending["transfer"] and transfer.read_bytes()==original)
    with Session(exe,root) as s:
        require(s.send("status")==pending)
        confirmed = s.send("confirm")
        require(confirmed["height"] == 10000000 and confirmed["alice"] == 998000 and
                confirmed["bob"] == 2000000 and confirmed["reserved"] == 0)
        require(s.send("rescan") == s.send("confirm") == confirmed)
        s.send("outage")
        marker=path/"block"
        saved=marker.read_bytes()
        marker.write_bytes(b"0"*64)
        require(s.send("allow lab-light","error")["reason"]=="Source(Fork)")
        require(s.send("status")["source"]=="Waiting")
        marker.write_bytes(saved)
        require(s.send("allow lab-light")["bob"] == 2000000)
        require(s.send("local")["alice"]==998000)
        require(transfer.read_bytes()==original)
    with Session(exe,root) as s:
        require(s.send("status") == confirmed)
        require(s.send("rollback") == pending)
        require(s.send("rescan") == pending)
        require(s.send("new")["state"] == "ready")
        require(s.send("open 1") == pending)
        require(s.send("confirm") == confirmed)
        s.send("review 0.01","error")
        require(transfer.read_bytes() == original)
    # Restore the synthetic session on its own without the active-session pointer.
    import shutil
    restored = root / "restore"
    shutil.copytree(path, restored/"1")
    with Session(exe,restored) as s:
        require(s.send("rescan") == confirmed)
    (restored/"1"/"block").write_bytes(b"wrong chain")
    with Session(exe,restored) as s:
        require(s.send("status","error")["reason"] == "InvalidBlock")
    disk = sum(f.stat().st_size for f in path.iterdir())
    require(disk <= 10000)
    return dict(first_status_ms=round(startup,2), idle_cpu_ms=round(idle*1000,2), bytes_on_disk=disk,
                fixture_sha256=hashlib.sha256(original).hexdigest(), verdict="pass")
