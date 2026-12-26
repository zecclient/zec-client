# Verify a build

The desktop preview runs independently of these development checks. Build once with `python tools/build.py` to populate Cargo and restore the locked WebView2 package to the NuGet cache. Run the following commands from the repository root.

## Run the Rust tests

```powershell
cargo test --locked --release --workspace
cargo test --locked --release --workspace --manifest-path testnet/Cargo.toml
```

The wallet has a separate Cargo workspace so its network, database and backup dependencies stay out of the offline lab. The compact block fixture contains public chain data. The payment tests exercise signed bytes, uncertain submission, duplicate prevention, rollback and expiry on both networks with synthetic notes. The receive test adds an encrypted synthetic note, removes it with a simulated reorg, then replays the payment twice and checks that it is credited once.

## Check the SDK

Run `python tools/sdk.py` after the build. A new Cargo project checks 34 outcomes across mainnet and testnet with temporary proposals. The standalone consumer compares the payment, change and fee with the wallet and checks altered or malformed inputs, including a padding entry passed as a selected note. A separate ledger test combines two received notes and verifies that omitting either input fails review. The full gate includes this check and compares every result with the CLI. It measures startup through exit on repeated mainnet reviews in fresh processes.

## Check the proof playground

Install the [proof tools](../playground/README.md). Run `python tools/playground.py --check` in the repository root. The editor checks a temporary outside file, a loopback listener, source permissions, changed compiler files and a synthetic environment marker. The tests cover both packaged examples, deliberately invalid drafts, cancellation and stale results. Use a trusted checkout for the release gate. It also runs the repository's checked-in models directly.

## Run the release gate

Install Python's `grpcio` package, the pinned Lean toolchain through elan, Rattle and Z3. See [tool versions and benchmark methodology](../tools/README.md) for the exact revisions. These extra tools are only needed for development verification.

```powershell
python -m pip install grpcio
python -m unittest discover -s tools
```

Run `python tools/check.py` on the prepared benchmark branches below.

The gate requires a clean Git checkout. It checks formatting and linting, runs optimized Rust tests, checks 15 fixed payment cases and 10,500 generated Rust decisions against Lean, checks 13 Rattle obligations and compares 16 arithmetic edge cases with Rust. A deliberately incorrect decision must fail in Lean, and a broken fee subtraction must yield a Rattle counterexample. The models cover payment policy and arithmetic. They do not prove the entire wallet or establish that the software is safe for real funds.

The Windows tests use temporary profiles, a loopback replay server and hidden application windows. They exercise a local outage, recovery, interrupted scan, incompatible source and chain repair without contacting a public wallet server. The UI tests open saved activity and the receive address while sync is waiting on a delayed reply. A separate [payment replay](../tools/payment_replay.py) checks the packaged mainnet worker using disposable profiles and synthetic funds. The clean rebuild repeats the same payment workflow.

## Interpret the results

The gate places reports and benchmark executables under `.git/zec-gate`. Keep them local. Changes are compared with both the original workload and the previous accepted revision. Desktop comparisons require a passing reference package on the same machine.

The historical desktop baseline pins a different SDK and runtime. Keep the required .NET 9 toolchain isolated for that comparison. The current desktop, checkout and playground use .NET 10. A development comparison is not a clean release qualification.

For a fresh benchmark checkout, start at the first complete desktop build. Run these commands from an empty directory after installing the development dependencies. This separate checkout keeps benchmark caches independent of your working branch.

```powershell
git init
git remote add origin https://github.com/zecclient/zec-client.git
git fetch origin main
git switch -c main e2145dfe89b9cb00051e346e40f1b273c1e1f971
python tools/build.py
python tools/check.py
```

After a passing result, use `git switch -c candidate origin/main` and repeat the build and check commands. Keep local `main` at the accepted reference until the candidate passes. Update it with a fast-forward after verification. This extra checkout is only needed for performance comparisons. The [standard build](../README.md#build-and-run) works from a regular clone.

A passing report includes the source revision, fixture digests, machine and toolchain, trial counts, and per-workload verdicts. Do not compare timings from different machines as a regression test. A failed or inconclusive result stops promotion.

## Rebuild the package

With a passing gate on `main`, choose an unused destination outside the repository.

```powershell
python tools/release.py ..\ZecClient-verified
```

The separate developer executable is rebuilt and compared byte for byte. It checks the ZIP against the independently rebuilt digest. The release verifier also checks the local compiler digest and rebuilds the playground host from the source archive. The desktop archive excludes the CLI, editor and compiler files. The release directory also has the current mainnet, terminal and playground screenshots from the isolated test windows.

The release check exports tracked sources to a fresh directory, rebuilds both workspaces, compares every file in the [desktop package list](../tools/desktop.py) and the archive digest, then exercises the desktop workflows. This checks reproducibility on the same Windows host. It does not establish cross-machine reproducibility or provide a code signature.
