"""Exercise the packaged mainnet worker with disposable accounts and a synthetic chain."""
from contextlib import closing
import json
import os
from pathlib import Path
import secrets
import sqlite3
import subprocess as sp
import tempfile
import threading
import time

import grpc

from replay import Replay, TIP, block_id, block_range, serve, varint


def require(condition, step):
    if not condition:
        raise ValueError("mainnet replay failed at " + step)


class PaymentChain(Replay):
    def __init__(self, generator):
        super().__init__(mainnet=True)
        self.generator = generator
        self.start = TIP - len(self.blocks)
        self.trees = {self.start: self.before, TIP: self.after}
        self.received = []

    def advance(self, address, transaction=None):
        data = address + "\n"
        if transaction is not None:
            data += transaction.hex() + "\n"
        step = json.loads(sp.check_output([self.generator], input=data.encode(), timeout=10))
        self.blocks.extend(bytes.fromhex(b) for b in step["blocks"])
        self.tip = self.start + len(self.blocks)
        require(self.tip == step["height"], "synthetic checkpoint")
        self.trees[self.tip] = bytes.fromhex(step["end"])

    def tree(self, request, context):
        for height, tree in self.trees.items():
            if request == block_id(height):
                return tree
        context.abort(grpc.StatusCode.OUT_OF_RANGE, "unexpected checkpoint")

    def blocks_in_order(self, request, context):
        for height in self.trees:
            if request == block_range(height + 1, self.tip):
                yield from self.blocks[height - self.start:]
                return
        context.abort(grpc.StatusCode.OUT_OF_RANGE, "unexpected range")

    def transaction(self, request, context):
        if request != b"\x1a\x20" + bytes.fromhex(self.expected_id)[::-1]:
            context.abort(grpc.StatusCode.INVALID_ARGUMENT, "wrong transaction")
        return self.received[0] + b"\x10" + varint(self.reply_height)

    def submit(self, request, context):
        self.received.append(request)
        if len(self.received) == 1:
            context.abort(grpc.StatusCode.UNAVAILABLE, "lost reply")
        if len(self.received) != 2 or request != self.received[0]:
            context.abort(grpc.StatusCode.INVALID_ARGUMENT, "different or duplicate transaction")
        return b""


def session(command, env, request, password, target, alter=False):
    with sp.Popen([*command, "--session"], env=env, stdin=sp.PIPE, stdout=sp.PIPE, stderr=sp.PIPE) as proc:
        deadline = threading.Timer(90, proc.kill)
        deadline.start()
        try:
            proc.stdin.write(json.dumps(request).encode() + b"\n")
            proc.stdin.flush()
            review = json.loads(proc.stdout.readline())["review"]
            require(review["network"] == "main" and review["recipient"] == request["recipient"] and
                    review["amount"] == 2_000_000 and review["fee"] == 2_000 and
                    review["change"] == 2_998_000 and review["target"] == target, "review")
            require(review.get("purchase") == request.get("purchase"), "checkout context")
            if alter == "deadline":
                review["purchase"]["expires"] += 1
            elif alter:
                review["fee"] += 1
            approval = dict(op="approve", review=review, password=password)
            out, err = proc.communicate(json.dumps(approval).encode() + b"\n")
            require(proc.returncode == 0 and password.encode() not in out + err, "session output")
            response = json.loads(out)
            if alter:
                require(not response["ok"] and response["error"] == "approval changed", "changed review")
            else:
                require(response["ok"] and response["payment"]["state"] == "signed" and
                        response["payment"]["review"] == review, "signed approval")
            return review["txid"]
        finally:
            deadline.cancel()
            if proc.poll() is None:
                proc.kill()


def verify_corruption(root, retry):
    for path in root.glob("outgoing-*.sqlite3"):
        with closing(sqlite3.connect(path)) as db:
            row = db.execute("SELECT bytes FROM payments").fetchone()
            if row is None:
                continue
            original = row[0]
            altered = original[:-1] + bytes([original[-1] ^ 1])
            with db:
                db.execute("UPDATE payments SET bytes=?", (altered,))
            retry()
            with db:
                db.execute("UPDATE payments SET bytes=?", (original,))
            return
    raise ValueError("missing pending payment")


def exercise(package, generator):
    start = time.monotonic()
    with tempfile.TemporaryDirectory() as tmp, serve(source=PaymentChain(generator)) as chain:
        root = Path(tmp).resolve()
        env = dict(os.environ, ZEC_MAINNET_HOME=str(root / "main"), ZEC_TESTNET_HOME=str(root / "test"))
        command = [package / "zec-wallet.exe", "--mainnet"]
        password = secrets.token_hex(24)

        def call(profile, op, error=None, **fields):
            require("allowOnce" not in fields, "loopback only")
            data = dict(op=op, profile=profile, port=chain.port, **fields)
            p = sp.run(command, input=json.dumps(data).encode(), env=env,
                       capture_output=True, timeout=60, check=True)
            require(password.encode() not in p.stdout + p.stderr, "worker output")
            result = json.loads(p.stdout)
            require(result["ok"] == (error is None) and result.get("error") == error, op)
            if result["ok"]:
                require(result["network"] == "main" and result["profile"] == profile, "identity")
                if result["source"] is not None:
                    require(result["source"] == f"127.0.0.1:{chain.port}", "loopback source")
            return result

        payer = call("payer", "create", password=password)["wallet"]["address"]
        payee = call("payee", "create", password=secrets.token_hex(24))["wallet"]["address"]
        # Exercise the packaged checkout-to-wallet pipe without opening a profile.
        sp.run([package / "ZecClient.exe", "--suite-test"], cwd=root, check=True, timeout=35,
               env=dict(env, ZEC_DESKTOP_TEST="1", ZEC_TEST_RECEIVER=payee))
        chain.advance(payer)
        require(call("payer", "sync")["wallet"]["spendable"] == 5_000_000, "funding")
        require(call("payee", "sync")["wallet"]["total"] == 0, "empty recipient")

        request = dict(op="review", profile="payer", recipient=payee, amount=2_000_000)
        before = chain.calls
        session(command, env, request, password, chain.tip + 1, alter=True)
        require(call("payer", "status")["payment"] is None, "no reservation on refusal")
        order = dict(item=42, listing=12, expires=int(time.time()) - 30)
        call("payer", "review", "invalid order or too little time left to pay",
             recipient=payee, amount=2_000_000, purchase=order)
        order["expires"] += 1800
        request["purchase"] = order
        session(command, env, request, password, chain.tip + 1, alter="deadline")
        require(call("payer", "status")["payment"] is None, "changed order refused")
        txid = session(command, env, request, password, chain.tip + 1)
        require(call("payer", "status")["payment"]["state"] == "signed", "restart")
        call("payer", "broadcast", "wrong payment ID", txid="0" * 64)
        require(not chain.received and chain.calls == before, "offline signing")

        call("payer", "broadcast", "submission uncertain, sync before retry", txid=txid)
        require(call("payer", "sync")["payment"]["state"] == "uncertain", "lost reply")
        duplicate = "payment is finalized or requires explicit retry"
        call("payer", "broadcast", duplicate, txid=txid)
        saved = call("payer", "export")["backup"]
        call("restored", "restore", password=password, backup=saved)
        restored = call("restored", "sync")
        require(restored["wallet"]["spendable"] == 0 and
                restored["payment"]["state"] == "uncertain", "restored reservation")
        call("restored", "review", "a payment is still pending, sync before another send",
             recipient=payee, amount=2_000_000)
        verify_corruption(root / "main", lambda: call("payer", "retry", "saved payment verification failed", txid=txid))
        require(len(chain.received) == 1, "no automatic retry")
        require(call("payer", "retry", txid=txid)["payment"]["state"] == "submitted", "retry")
        require(len(chain.received) == 2 and chain.received[0] == chain.received[1], "identical bytes")

        chain.advance(payer, chain.received[0])
        for profile in ("payer", "payee", "restored"):
            result = call(profile, "sync")
            item = result["history"][0]
            incoming = profile == "payee"
            require(result["wallet"]["total"] == (2_000_000 if incoming else 2_998_000), "balance")
            require(item["txid"] == txid and item["delta"] == (2_000_000 if incoming else -2_002_000)
                    and item["confirmations"] == 1, "mined activity")
            if not incoming:
                require(result["payment"]["state"] == "mined", "settlement")
        chain.expected_id = txid
        call("payer", "memo", "choose a recent incoming transaction", txid=txid)
        chain.reply_height = chain.tip - 1
        call("payee", "memo", "transaction does not match the scan", txid=txid)
        chain.reply_height = chain.tip
        require(call("payee", "memo", txid=txid)["memos"] == [], "empty memo")
        call("payer", "retry", duplicate, txid=txid)
        require(len(chain.received) == 2 and not (root / "test").exists(), "finality and isolation")
    elapsed = round((time.monotonic() - start) * 1000, 2)
    require(elapsed <= 60000, "process workflow budget")
    return dict(verdict="pass", workflow_ms=elapsed, submissions=2, unique_transactions=1)
