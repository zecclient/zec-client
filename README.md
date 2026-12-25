<p align="center">
  <img src="desktop/Assets/Ghost.png" width="80" height="80" alt="ZEC Client ghost">
</p>
<h1 align="center">ZEC Client</h1>
<p align="center">
  A performance-first Zcash client with market charts, mainnet analytics and a shielded payment lab.
</p>
<p align="center">
  <a href="#build-and-run">Build</a> ·
  <a href="#explore-the-terminal">Terminal</a> ·
  <a href="#verify-a-payment-offline">Payment lab</a> ·
  <a href="#privacy-model">Privacy</a> ·
  <a href="#performance">Performance</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="LICENSE.md">MIT</a>
</p>

> [!IMPORTANT]
> **Developer preview · 0.1.0-beta.3 · Windows x64**
> The wallet receives Zcash testnet coins. The lab signs and proves synthetic payments offline. This release cannot spend real ZEC. Never import a production seed or send funds to an example address.

![ZEC Client testnet setup with local and one-time public sync controls](docs/testnet.png)

ZEC Client downloads compact blocks and checks them for payments on your machine. Bring your own local indexer or authorize the named public server for one action. If your local server goes down, the wallet pauses. It keeps the last committed checkpoint and waits for your decision.

## Build and run

Install [Git](https://git-scm.com/downloads/win), [Python](https://www.python.org/downloads/windows/) 3.9 or newer, [Rust](https://rustup.rs/) 1.100.1 with the x64 MSVC toolchain, the [Windows SDK and MSVC C++ build tools](https://visualstudio.microsoft.com/visual-cpp-build-tools/), and the [x64 .NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) **9.0.305**. The SDK version is pinned in [global.json](desktop/global.json).

Run these commands in PowerShell.

```powershell
git clone https://github.com/zecclient/zec-client.git
Set-Location zec-client
python tools/build.py
.\target\ZecClient\ZecClient.exe
```

The build fetches both locked Rust dependency sets and assembles the desktop app and all three Rust executables in `target\ZecClient`. Keep this directory together. To run the unsigned build on another Windows x64 machine, install the .NET 9 Desktop Runtime there. No node, API key or theorem prover is required to run the lab.

| Start from the build directory | What opens | Network activity |
| --- | --- | --- |
| `ZecClient.exe` | [Payment lab](FIRST-RUN.md) with two synthetic accounts | Offline |
| `ZecClient.exe --testnet` | [Shielded wallet](TESTNET.md) with encrypted backup and recovery | One selected source per create, sync or repair |
| `ZecClient.exe --terminal` | [Read-only terminal](TERMINAL.md) with address inspection, QR requests, public chain data and signed swap previews | Local tools work offline. Provider requests are manual. |

## Explore the terminal

Run `ZecClient.exe --terminal` from the build directory. The terminal opens offline without loading a wallet. Each data provider is contacted only when you request an update.

| View | What you can do | Source |
| --- | --- | --- |
| Network | Inspect a mainnet block, compare pool balances and check the shielded share of supply | Local Zebra RPC or one-time ZecBlock access |
| Markets | Chart ZEC/USD and convert a ZEC amount using the latest snapshot | Coinbase Exchange |
| Swap / Bridge | Preview a route and check the signature on its price estimate | NEAR Intents 1Click |
| Privacy | Inspect the receiver types in an address | Local |
| Payments | Generate a ZIP 321 payment request and QR code | Local |

Quotes use example addresses. The terminal cannot submit a swap or access the wallet's signing interface. See [provider requests and privacy boundaries](TERMINAL.md) for details.

## Verify a payment offline

1. Open the lab. Alice has **0.03** synthetic ZEC. Review a payment of **0.02** to Bob.
2. Check the **0.00002** fee and **0.00998** change. Record the transaction ID.
3. Select **Sign and prove locally**. The Rust engine checks the transaction against the review and saves it as pending.
4. Restart the app. The ID must match. Simulate confirmation, rescan the notes, then roll back the block. The same payment returns to pending without a second signature.

For a scriptable version, close the desktop lab and run `zec-lab.exe`. Enter `help` for the line-oriented command interface. The desktop app and CLI share the same local sessions.

## Privacy model

| Boundary | Behavior |
| --- | --- |
| Keys | An encrypted age backup holds the seed and initial checkpoint. Restore offline and verify the address before relying on a backup. |
| Local storage | Viewing keys, addresses and payment history remain readable to software with access to the wallet database. The backup passphrase does not lock this database. |
| Sync | The server sees the requesting IP and block range. The client checks network, upgrade, hash links and shielded tree frontiers, then commits each scan atomically. |
| Trust | A light client relies on its selected server for the chain it sees. Use an indexer backed by your own validating node for independent consensus verification. |
| Terminal | A separate process handles public data and sample swap quotes. It cannot access the wallet through the application interface or execute trades. |

See [chain checks and recovery limits](TESTNET.md) and [provider disclosures](TERMINAL.md) before using a public service.

## Performance

Every workload has its own limits. A latency increase over **5%**, throughput loss over **5%** or peak memory increase over **10%** blocks a release. An inconclusive comparison blocks it too.

| Beta 3 workload | Result | Measurement |
| --- | ---: | --- |
| Compact block replay | **47.0 ms** | Median p95 for 64 blocks, including rewind, validation, scan, commit and balance lookup |
| Replay memory | **10.8 MiB** | Median peak worker memory across 61 paired runs |
| Payment review | **1.52 ms** | Median p95 for an in-memory proposal, 151 warm reviews per run |
| Ironwood proof | **1.85 s** | Median warm proof time in the synthetic lab, four workers |

Measured on Windows x64 with a Ryzen 3 3100. These are local workloads. Network latency, block production and initial backup encryption are outside these timings. See the [benchmark methodology](tools/README.md), [absolute budgets](tools/budgets.json) and [verification guide](docs/verification.md).

## Source map

| Directory | Responsibility |
| --- | --- |
| [core](core/src/review.rs) | Parse payment requests and check integer amounts, fees and change |
| [engine](engine/src/authorize.rs) | Review, authorize, prove and extract a synthetic shielded transaction |
| [lab](lab/src) | Drive the offline CLI, sessions and simulated outages |
| [testnet](testnet/src) | Validate compact blocks, scan notes, recover accounts and reconcile forks |
| [desktop](desktop) | Windows interface and process boundaries |
| [terminal](terminal/src) | Decode receivers, build ZIP 321 requests and verify signed quotes |
| [proofs](proofs) | Lean payment model and Rattle arithmetic obligations |

## Contributing

Start with the [verification guide](docs/verification.md). Keep changes focused and include a failure case for each new behavior. Use synthetic data in tests and bug reports. Never include a seed, viewing key, wallet database, API token or personal transaction in an issue or pull request.

Released under the [MIT license](LICENSE.md).
