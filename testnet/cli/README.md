# ZEC command line

Use `zec.exe` for offline payment review and archive checks. It runs separately from the desktop wallet. The executable has no profile selection, passphrase, signing or submission command.

## Build and try it

Run these PowerShell commands from a [configured checkout](../../README.md#build-and-run).

```powershell
python tools/build.py --tools
$zec = (Resolve-Path .\target\ZecTools\zec.exe).Path
& $zec example
& $zec example --reject --json
$LASTEXITCODE
```

The first command checks an example with 2,000,000 zatoshis paid, a 2,000-zatoshi fee and 998,000 zatoshis returned as change. The second reduces the change by one zatoshi. It prints `{"error":"Change","ok":false}` and exits with code 1. This example exercises the output policy only.

## Review a V7 payment

Pipe one [SDK request](../sdk/README.md#check-a-proposal) into `zec review --json`. Use `main` for mainnet or `test` for testnet. Supply the expected values independently of the proposal. Include only the real selected notes. The SDK rejects padding in the expected input list. The command reads up to 512 KiB from stdin and waits for the pipe to close. Keep sensitive input in memory and out of shell history.

```python
import json
import subprocess

def check_payment(trusted_request):
    result = subprocess.run(
        [r"target\ZecTools\zec.exe", "review", "--json"],
        input=json.dumps(trusted_request).encode(),
        capture_output=True,
        timeout=10,
    )
    reply = json.loads(result.stdout)
    if result.returncode or reply.get("ok") is not True:
        raise ValueError(reply.get("error", "Review failed"))
    return reply
```

Success reports the network, payment, fee and change. The output omits the address, transaction ID, note identifiers and PCZT. Use the SDK when you need the full review for a separate approval step. The command does not authorize spending or prove that a payment is mined.

## Verify a download

Run `zec verify <archive-path> <expected-sha256>` with a trusted 64-digit hexadecimal digest. Use a digest from a source you trust independently of the file. The command reads the file in 64 KiB chunks. It checks byte integrity only. It cannot verify the identity of a publisher. The [rebuild procedure](../../docs/verification.md#rebuild-the-package) separately checks the binaries and archive against a clean build.

## Exit codes

| Code | Result |
| --- | --- |
| 0 | Check passed |
| 1 | Policy rejected the proposal or the digest differed |
| 2 | Invalid input, argument or file error |

Append `--json` to a check for one JSON result on standard output. Without it, errors go to standard error. Treat a crash, timeout or malformed reply as a failure.
