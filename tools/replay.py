"""Offline lightwalletd replay. This server only binds to a random loopback port."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import json
import os
from pathlib import Path
import secrets
import subprocess as sp
import tempfile
import time

import grpc

TIP = 4781052


def varint(n):
    return bytes([n]) if n < 128 else bytes([128 + n % 128]) + varint(n >> 7)


def block_id(height):
    return b"\x08" + varint(height)


def block_range(first, last):
    start, end = block_id(first), block_id(last)
    return b"\x0a" + varint(len(start)) + start + b"\x12" + varint(len(end)) + end


class Replay:
    def __init__(self, mainnet=False):
        fixture = json.loads(Path("fixtures/testnet.json").read_text())
        self.before = bytes.fromhex(fixture["before"])
        self.after = bytes.fromhex(fixture["after"])
        self.blocks = [bytes.fromhex(b) for b in fixture["blocks"]]
        self.mode = "ok"
        self.tip = TIP
        self.calls = 0
        self.delay = 0
        self.mainnet = mainnet
        if mainnet:
            self.before = self.before.replace(b"\x0a\x04test", b"\x0a\x04main", 1)
            self.after = self.after.replace(b"\x0a\x04test", b"\x0a\x04main", 1)

    def info(self, request, context):
        self.calls += 1
        if self.delay:
            time.sleep(self.delay)
        tip = self.tip - 1 if self.mode == "behind" else self.tip
        network = b"main" if self.mainnet != (self.mode == "wrong") else b"test"
        # LightdInfo fields 4 through 7. No addresses or identity data are needed.
        return b"\x22\x04" + network + b"\x28" + varint(419200 if self.mainnet else 280000) + b"\x32\x0842e13092\x38" + varint(tip)

    def tree(self, request, context):
        if request == block_id(TIP - 64):
            return self.before
        if request != block_id(TIP):
            context.abort(grpc.StatusCode.OUT_OF_RANGE, "unexpected checkpoint")
        if self.mode in ("fork", "break"):
            old = self.blocks[-1].split(b"\x1a\x20", 1)[1][:32][::-1].hex().encode()
            if old not in self.after:
                raise ValueError("fixture hash missing")
            return self.after.replace(old, b"01" * 32, 1)
        return self.after

    def blocks_in_order(self, request, context):
        if request != block_range(TIP - 63, TIP):
            context.abort(grpc.StatusCode.OUT_OF_RANGE, "unexpected range")
        yield from self.blocks[:-1]
        if self.mode == "break":
            context.abort(grpc.StatusCode.UNAVAILABLE, "simulated interruption")
        last = self.blocks[-1]
        if self.mode == "fork":
            head, tail = last.split(b"\x1a\x20", 1)
            last = head + b"\x1a\x20" + b"\x01"*32 + tail[32:]
        yield last


@contextmanager
def serve(mainnet=False, *, source=None):
    if source is None:
        source = Replay(mainnet)
    with ThreadPoolExecutor(max_workers=2) as pool:
        server = grpc.server(pool)
        methods = {
            "GetLightdInfo": grpc.unary_unary_rpc_method_handler(source.info),
            "GetTreeState": grpc.unary_unary_rpc_method_handler(source.tree),
            "GetBlockRange": grpc.unary_stream_rpc_method_handler(source.blocks_in_order)
        }
        if hasattr(source, "transaction"):
            methods["GetTransaction"] = grpc.unary_unary_rpc_method_handler(source.transaction)
        if hasattr(source, "submit"):
            methods["SendTransaction"] = grpc.unary_unary_rpc_method_handler(source.submit)
        handler = grpc.method_handlers_generic_handler("cash.z.wallet.sdk.rpc.CompactTxStreamer", methods)
        server.add_generic_rpc_handlers((handler,))
        source.port = server.add_insecure_port("127.0.0.1:0")
        if not 1024 <= source.port <= 65535:
            raise ValueError("cannot bind loopback server")
        server.start()
        try:
            yield source
        finally:
            server.stop(0).wait()


def test_worker(package, source):
    with tempfile.TemporaryDirectory() as root:
        secret = secrets.token_hex(24)
        env = dict(os.environ, ZEC_TESTNET_HOME=root)

        def call(op, profile="first", fail=None, **data):
            req = dict(op=op, profile=profile, port=source.port, **data)
            p = sp.run([package/"zec-wallet.exe"], env=env, input=json.dumps(req).encode(),
                       capture_output=True, timeout=30, check=True)
            if secret.encode() in p.stdout + p.stderr:
                raise ValueError("passphrase leaked")
            r = json.loads(p.stdout)
            if r["ok"] != (fail is None) or r.get("error") != fail:
                raise ValueError("unexpected result for "+op+" / "+str(r.get("error")))
            return r

        call("sync", "../bad", "use 1 to 32 letters, digits, dashes or underscores")
        call("create", password=secret, allowOnce="untrusted", fail="invalid source permission")
        if source.calls:
            raise ValueError("unauthorized source connection")
        source.mode = "wrong"
        call("create", password=secret, fail="unexpected network or upgrade")
        source.mode = "ok"
        saved = call("create", password=secret)["wallet"]
        call("create", password=secret, fail="profile already exists")
        before = source.calls
        call("open", fail="passphrase required")
        call("open", password=secret+"!", fail="cannot unlock testnet backup")
        if saved != call("open", password=secret)["wallet"] or source.calls != before:
            raise ValueError("offline reopen changed the view or contacted a source")
        encrypted = call("export")["backup"]
        call("create", "other", password=secret)
        foreign = Path(root)/"profile-other"/"recovery.age"
        foreign.write_bytes(bytes.fromhex(encrypted))
        call("open", "other", "wrong wallet backup", password=secret)
        call("restore", "bad", "cannot unlock testnet backup", password=secret+"!", backup=encrypted)
        call("restore", "bad", "cannot unlock testnet backup", password=secret, backup=encrypted[:-2]+"00" if encrypted[-2:]!="00" else encrypted[:-2]+"11")
        if (Path(root)/"profile-bad").exists():
            raise ValueError("failed restore left a profile")
        source.mode = "behind"
        call("sync", fail="source is behind")
        source.mode = "break"
        call("sync", fail="source disagrees with saved chain")
        call("repair", fail="block stream interrupted")
        if saved != call("status")["wallet"]:
            raise ValueError("failed sync mutated the wallet")
        source.mode = "fork"
        if call("repair")["blocks"] != 64 or call("sync")["blocks"]:
            raise ValueError("repair did not reconcile once")
        source.mode = "ok"
        call("sync", fail="source disagrees with saved chain")
        if call("repair")["wallet"] != saved:
            raise ValueError("failed to restore original branch")
        for path in Path(root).rglob("*"):
            if path.is_file() and secret.encode() in path.read_bytes():
                raise ValueError("passphrase persisted")
