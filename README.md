<p align="center">
  <img src="desktop/Assets/Ghost.png" width="80" height="80" alt="ZEC Client ghost">
</p>
<h1 align="center">ZEC Client</h1>
<p align="center">
  A performance-first Zcash client for shielded payments, market data and chain analytics.
</p>
<p align="center">
  <a href="#build-and-run">Build</a> ·
  <a href="#explore-the-terminal">Terminal</a> ·
  <a href="#verify-a-payment-offline">Payment lab</a> ·
  <a href="testnet/sdk/README.md">Rust SDK</a> ·
  <a href="testnet/cli/README.md">CLI</a> ·
  <a href="playground/README.md">Playground</a> ·
  <a href="#privacy-model">Privacy</a> ·
  <a href="#performance">Performance</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="LICENSE.md">MIT</a>
</p>

> [!WARNING]
> **Windows x64 · Desktop beta 7 · Playground beta 8 candidate · Unreleased**
> This development tree opens mainnet by default. Mainnet transactions spend real ZEC. Use `--testnet` or `--lab` for evaluation. Mainnet sync and offline recovery have been exercised with an empty account. Live payments have been verified on testnet only. The software is unsigned, experimental and unaudited. The Windows apps pin .NET 9, which [Microsoft no longer supports](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core).
>
> **Use disposable profiles with synthetic or test funds only.** The SDK on this branch can mistake padding for a selected input during proposal review. The [beta 9 candidate](https://github.com/zecclient/zec-client/tree/candidate/beta-9#readme) includes a fix, regression tests and updated screenshots. Its proof verification benchmark exceeded the 5% regression limit, so the change remains under review.

![Testnet setup with local and one-time public sync controls](docs/testnet.png)

ZEC Client downloads compact blocks and checks them for payments on your machine. Bring your own local indexer or authorize the named public server for one action. If your local server goes down, the wallet pauses. It keeps the last committed checkpoint and waits for your decision. During a scan you can still copy the receive address and read saved activity.

## Build and run

Install [Git](https://git-scm.com/install/windows), [Python](https://www.python.org/downloads/windows/) 3.9 or newer, [Rust](https://rustup.rs/) 1.100.1 with the x64 MSVC toolchain, the [Windows SDK and MSVC C++ build tools](https://visualstudio.microsoft.com/visual-cpp-build-tools/), and the [x64 .NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) **9.0.305**. The SDK version is pinned in [global.json](desktop/global.json).

Run these commands in PowerShell. The last line opens the offline lab with synthetic funds.

```powershell
git clone https://github.com/zecclient/zec-client.git
Set-Location zec-client
python tools/build.py
.\target\ZecClient\ZecClient.exe --lab
```

The build fetches both locked Rust dependency sets and assembles the desktop app and all three Rust executables in `target\ZecClient`. Keep this directory together. To run the unsigned build on another Windows x64 machine, install the .NET 9 Desktop Runtime there. No node, API key or theorem prover is required to run the lab.

| Start from the build directory | What opens | Network activity |
| --- | --- | --- |
| `ZecClient.exe` or `ZecClient.exe --mainnet` | [Shielded wallet](PAYMENTS.md) on Zcash mainnet | Local or single-use public sync and broadcast |
| `ZecClient.exe --lab` | [Payment lab](FIRST-RUN.md) with two synthetic accounts | Offline |
| `ZecClient.exe --testnet` | [Testnet wallet](PAYMENTS.md) with separate accounts and test coins | Local or single-use public sync and broadcast |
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

Check the network before sharing an invoice. This build labels testnet amounts in ZEC even though they use test coins (TAZ).

Quotes use example addresses and can expire while displayed. The terminal cannot submit a swap or access the wallet's signing interface. See [provider requests and privacy boundaries](TERMINAL.md) for details.

## How a payment works

1. **Scan locally.** The wallet checks compact blocks and derives balances from the saved chain. A restored account needs a scan before spending.
2. **Review offline.** Check the network, full address, amount, fee, total, change, transaction ID and expiry.
3. **Sign locally.** The worker unlocks the encrypted backup, verifies account ownership, signs, proves and checks the extracted transaction.
4. **Broadcast once.** Choose the server separately. Pending payments survive restart. Sync to reconcile the mined debit, fee and change.

The current payment builder supports one or two confirmed Ironwood inputs, an Orchard-only unified recipient, positive change and a fee up to 2,000 zatoshis. The displayed balance can include funds the builder cannot spend. Read the [limitations](PAYMENTS.md#supported-payments) before testing.

## Verify a payment offline

1. Open the lab. If you have used it before, choose **New session**. Alice starts with **0.03** synthetic ZEC. Review a payment of **0.02** to Bob.
2. Check the **0.00002** fee and **0.00998** change. Record the transaction ID.
3. Select **Sign and prove locally**. The Rust engine checks the transaction against the review and saves it as pending.
4. Restart the app. The ID must match. Simulate confirmation, rescan the notes, then roll back the block. The same payment returns to pending without a second signature.

For a scriptable version, close the desktop lab and run `zec-lab.exe`. Enter `help` for the line-oriented command interface. The desktop lab and `zec-lab.exe` share the same local sessions.

## Review a payment from Rust

The [Rust SDK](testnet/sdk/README.md) checks the same V7 proposal as the wallet. Supply your own trusted payment intent and chain context. A successful review returns the payment, fee, change, transaction ID and expiry. A refusal identifies which check failed.

Run `python tools/sdk.py` after the build to test the [example consumer](testnet/sdk/examples/review.rs) with temporary mainnet and testnet proposals. These checks work offline. They require no private wallet files or real funds.

## Use the command line

Build the [offline developer tools](testnet/cli/README.md) separately. The example checks two synthetic outputs. The second example returns one zatoshi too little in change. The CLI rejects it and exits with code 1.

```powershell
python tools/build.py --tools
.\target\ZecTools\zec.exe example
.\target\ZecTools\zec.exe example --reject --json
```

From the repository root, use `.\target\ZecTools\zec.exe review --json` to read one proposal and its trusted context from standard input. The command reports payment, fee and change and omits addresses and transaction IDs. Use `.\target\ZecTools\zec.exe verify` to compare a local download against an independently trusted SHA-256 digest.

## Try the proof playground

Install the [compiler dependencies](playground/README.md) and run `python tools/playground.py --check`. Start `target\ZecPlayground\ZecPlayground.exe` to edit a Lean theorem or Rattle contract. Run test cases and inspect assumptions in a temporary Windows AppContainer. The compiler files stay outside the wallet package. Closing the editor discards both drafts. Keep keys and wallet data out of drafts.

The development checks cover a Lean theorem for value conservation, the fee cap and recipient, 15 fixed cases and Rattle arithmetic checks with Z3. They run separately from the wallet. They do not prove transaction decoding, signing or consensus.

## Privacy model

| Boundary | Behavior |
| --- | --- |
| Keys | An encrypted age backup holds the seed and initial checkpoint. Restore offline and verify the address before relying on a backup. |
| Local storage | Viewing keys, addresses and payment history remain readable to software with access to the wallet database. The backup passphrase does not lock this database. |
| Sync | The server sees the requesting IP and block range. The client checks network, upgrade, hash links and shielded tree frontiers, then commits each scan atomically. |
| Broadcast | The server receives the signed transaction and can link it to the connection. A retry resends the same bytes. |
| Trust | A light client relies on its selected server for the chain it sees. Use an indexer backed by your own validating node for independent consensus verification. |
| Terminal | A separate process handles public data and sample swap quotes. It cannot access the wallet through the application interface or execute trades. |

See [chain checks and recovery limits](PAYMENTS.md) and [provider disclosures](TERMINAL.md) before using a public service.

## Performance

Every workload has its own limits. A latency increase over **5%**, throughput loss over **5%** or peak memory increase over **10%** blocks a release. An inconclusive comparison blocks it too.

The [benchmark methodology](tools/README.md) and [absolute budgets](tools/budgets.json) cover compact blocks, payment verification, signing, proving, extraction and desktop startup. Run the [verification steps](docs/verification.md) on the intended machine. The table shows the beta 8 verification run with the beta 7 desktop on Windows x64 with a Ryzen 3 3100. Existing workloads use the previous tested build for comparison. The standalone playground has a separate set of [resource limits](tools/README.md).

| Local workload | Result | Measurement |
| --- | ---: | --- |
| Compact block replay | **52.80 ms** | Median p95 across 17 pairs, each replay covering 64 blocks |
| Replay peak memory | **10.2 MiB** | Median worker peak across the same runs |
| SDK proposal review | **1.60 ms** | Median p95 for 17 pairs of 151 in-memory mainnet reviews on synthetic data |
| CLI proposal review | **40.65 ms** | Median p95 across 9 pairs of 20 fresh process launches, including input and output |
| Lab proposal review | **1.52 ms** | Median p95 across 17 pairs of in-memory proposal checks |
| Ironwood proof | **1.94 s** | Median warm proof in the offline lab, 16 pairs with four proof workers |
| Proof verification | **9.38 ms** | Median warm extraction and verification in the same lab |

These local measurements exclude network latency, block production and confirmation time. The wallet worker starts a fresh process for each signing session, so a warm lab proof does not measure end-to-end send time.

## Source map

| Directory | Responsibility |
| --- | --- |
| [core](core/src/review.rs) | Parse payment requests and check integer amounts, fees and change |
| [Rust SDK](testnet/sdk/README.md) | Review a mainnet or testnet proposal offline and return a structured result |
| [Developer CLI](testnet/cli/README.md) | Exercise the output policy, review proposals and check archive digests |
| [engine](engine/src/authorize.rs) | Review, authorize, prove and extract a synthetic shielded transaction |
| [lab](lab/src) | Drive the offline CLI, sessions and simulated outages |
| [testnet](testnet/src) | Scan, recover, sign, submit and reconcile on both networks |
| [desktop](desktop) | Windows interface and process boundaries |
| [terminal](terminal/src) | Decode receivers, build ZIP 321 requests and verify signed quotes |
| [playground](playground/README.md) | Edit, test and inspect custom proof models in a separate application |
| [proofs](proofs) | Lean payment model and Rattle arithmetic obligations |

## Contributing

Start with the [verification guide](docs/verification.md). Keep changes focused and include a failure case for each new behavior. Use synthetic data in tests and bug reports. Never include a seed, viewing key, wallet database, API token or personal transaction in an issue or pull request.

Released under the [MIT license](LICENSE.md).
