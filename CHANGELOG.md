# Changelog

## 0.1.0-beta.9 (candidate)

- Bring Home, Wallet, Terminal, NFTs, Lab and Testnet together in one window. Keep Zilk Road checkout inside the same workspace.
- Preview the wallet name during setup and show the next sync source before connecting.
- Display shielded supply and the 24-hour price range alongside the charts. Keep the selected pool in view when navigating the list.
- Let users opt in to minute updates for network, price and pool data. Mark price levels, measure moves and filter Solana pools locally.
- Read finalized ZEC supply on Solana and request a Jupiter estimate for the selected pool's token without connecting a wallet.
- Inspect Pump.fun curves priced in bridged ZEC by mint or pool, with local price impact estimates and optional minute updates.
- Review signed 1Click deposit instructions for SOL, USDC and bridged ZEC on Solana against native ZEC. Require a transparent Zcash wallet and a separate external transfer.
- Browse zkSNARKs with on-demand thumbnails, local search and a text-only option.
- Add experimental Zilk Road sign-in, native fixed-price order review and a shielded payment handoff.
- Separate saved wallet names from balance visibility on Home. Show mined payments as selectable rows with confirmation counts and transaction IDs.
- Clear a matching unsigned invoice when checkout closes or the order becomes unavailable. Allow another review after an explicit refusal and a fresh order check.
- Read incoming text memos on request. Require separate permission to disclose a transaction ID to a public server.
- Bind checkout details to local payment approval and check the merchant deadline again before submission.
- Require the backup passphrase to open the desktop wallet. Clear the view on manual lock, idle timeout, Windows session lock and suspend.
- Keep submission confirmation in the wallet window so locking clears the pending confirmation.

- Move both Windows apps to .NET 10 LTS and overlap lab startup with window initialization.
- Display invoice amounts in the decoded network's unit. Clear stale payment details after edits.
- Batch the two synthetic note checks per lab account.
- Search the local cross-chain directory and distinguish native ZEC from four bridged representations.
- Add on-demand perpetual and pool data, hourly prices and recent trades.
- Look up an existing 1Click deposit with explicit one-time consent. Check the deposit memo and route before showing status.

- Require the expected notes to match the unsigned Ironwood spends during proposal review. Reject padding in the input list and check the shielded pool balance against the fee.
- Exercise two signed synthetic payments, their combined inputs and partial input lists on both networks.
- Compare the Rust policy with Lean on 10,500 cases and with Rattle on 16 boundary cases. Check fee limits and positive change in the default Rattle model.
- Capture the empty mainnet window, offline terminal and proof playground during verification.

## 0.1.0-beta.8 (developer tools)

- Add a separate Windows playground for custom Lean and Rattle models, tests and proof diagnostics.
- Run each check in a temporary restricted profile. Invalidate results after edits, cancellation or a toolchain change.
- Gate editor startup, repeated checks, peak memory and cancellation. Compare the editor binaries on a clean rebuild.
- Keep the desktop, wallet, SDK and CLI at beta 7. The desktop archive contains no compiler runtime.

## 0.1.0-beta.7

- Build the optional offline developer CLI with `python tools/build.py --tools`.
- Read a proposal from standard input, return a human-readable or JSON result and verify a local archive against a trusted SHA-256 digest.
- Compare command results with the SDK on both networks. Time repeated reviews in fresh processes and check the separate executable on a clean rebuild.

## 0.1.0-beta.6

- Share the V7 payment review code between the wallet and a standalone Rust SDK.
- Reject duplicate expected nullifiers, unremoved dummy spending keys and overflowing expiry heights.
- Check the SDK from a fresh Rust project against both wallet networks and time the in-memory mainnet review.

## 0.1.0-beta.5

- Keep the saved address and activity available during sync and repair. Block payments, backups and source changes until the scan ends.
- Measure desktop responsiveness while a loopback server delays its reply. Fail the check on a pause above 250 ms.
- Run the packaged wallet through signing, a lost submission reply, restore, retry and synthetic confirmation on each tested build and clean rebuild.
- Retain the beta 4 wallet worker and beta 3 lab and terminal.

## 0.1.0-beta.4

- Separate mainnet and testnet accounts, sources, backups and payment approvals.
- Review, sign and prove an Ironwood payment locally before selecting a broadcast server.
- Persist signed bytes, recover after an interrupted submission and reconcile recent mined activity.
- Exercise both networks with synthetic notes, interrupted sends, reorgs and expiry.
- Keep the unchanged lab, core and terminal Rust crates at beta 3. The desktop and wallet worker use beta 4.

## 0.1.0-beta.3

- Create and recover shielded testnet profiles with encrypted seed backups.
- Scan compact blocks from a local indexer or allow one public sync at a time.
- Verify all three shielded trees and replay a recent fork from a shared checkpoint.
- Test the Windows workflow against a loopback replay server and benchmark recovery from 64 blocks.

## 0.1.0-beta.2

- Open an optional terminal without starting a wallet or a background feed.
- Read pool balances, checkpoints, public block details and ZEC/USD market snapshots.
- Verify signed NEAR dry quotes with fixed public example addresses.
- Inspect receivers and create shielded ZIP 321 links and QR codes locally.
- Reject unverified quotes, incompatible tips and public payment requests. Mainnet wallet operations remain disabled.

## 0.1.0-beta.1

First private Windows beta for testing a shielded payment end to end.

- Review a single regtest payment with an explicit fee cap and positive wallet change.
- Sign, generate the Ironwood proof, check the transaction and save it before simulated inclusion.
- Recover pending activity, decrypt both notes, replay a block rollback and test explicit source consent.
- Use the same sessions through the desktop client and JSON CLI.

The release targets the offline lab. It has no public network, real-funds wallet, hosted services, swap integration or untrusted code execution.
