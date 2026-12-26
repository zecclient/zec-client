# Shielded wallet

The [desktop guide](FIRST-RUN.md) covers setup, recovery and a two-account test. The Rust wallet runs independently of the offline lab and terminal. Its only outside connection is the chosen lightwalletd-compatible service. No Helius, NEAR or exchange integration is required.

## Supported payments

The wallet works on the NU8 branch. It constructs a version 7 transaction with one or two confirmed Ironwood inputs, a payment to a different account and positive change. It requires a canonical Orchard-only unified address on the selected network. Transparent, mixed-receiver, Sapling and legacy Orchard spends, memos, consolidation and sending the full balance are unsupported. Scanned balances can include notes the payment builder cannot select. The fee cap is 2,000 zatoshis. The amount and fee use exact integer arithmetic.

The worker rechecks the reviewed effects, anchor, selected notes and approval before signing. It verifies the extracted proof and transaction ID and saves the transaction before any submission. At broadcast, it synchronizes first and checks network, expiry, signed bytes and ID. A local checksum covers accidental changes to the signed data. A compromised machine can change both the data and the checksum.

A per-address lock and persistent outbox protect local restores from duplicate spending. The wallet records an uncertain state before submission. A retry must name the same transaction. Mined or expired status is derived from the saved chain and can change after a rollback. Other devices and deleted outboxes cannot share this reservation. Keep the original outbox until the transaction is resolved.

## Wallet and recovery

Enter the profile and backup passphrase to open the desktop wallet offline. The worker decrypts the local backup, checks the seed against the selected account and drops it before returning the saved view. Signing requires a new approval and passphrase.

Select **Lock** or press **Ctrl+L** to clear the screen, including any review or submission prompt. The same action runs after five minutes without input, when Windows locks or disconnects the session, and on suspend. If a submission was in flight, sync after reopening to check its outcome. Locking cannot recall a submitted transaction or erase clipboard history.

During sync and repair, Receive and Activity show the last saved data. You can copy the address while scanning. Check the updated height and balance when the scan finishes. Changing profiles, saving a backup and making payments are disabled during a scan.

One profile has one ZIP 32 account and a stable Orchard-only unified address. A new wallet starts 64 blocks before the reported tip. Reusing the address can link payments. The number next to a receipt counts blocks on the saved branch, including the payment block.

The profile directory contains an age-encrypted recovery file and a SQLite wallet. The backup contains a version marker, seed and initial network-specific tree state. The SQLite file holds viewing data in the clear. Anyone with access to the file may learn private financial information. Use a dedicated Windows account, restrict access to that directory and use disk encryption. The desktop passphrase check leaves the database format unchanged. There is no plaintext seed export. Take a new backup if you change profiles.

The worker publishes a new profile only once initialization completes, and refuses to replace an existing profile. Restore reads an encrypted file offline and recreates the address at its original birthday. Check that the restored address matches and rescan before trusting balances. Recovery assumes the birthday checkpoint remains on the chosen chain.

## Chain checks

The local source must implement the [lightwalletd gRPC protocol](https://github.com/zcash/lightwallet-protocol) on a loopback port from 1024 to 65535. Use an indexer backed by your own synchronized node for that network. Raw Zebra RPC belongs in the terminal. The allowed TLS endpoints are `lwd.zfnd.org:443` on mainnet and `testnet.lwd.zfnd.org:443` on testnet. Public access requires a new explicit grant for each action. This includes retry after failure. No connection is made when opening a profile, exporting or restoring.

Each action checks network identity, Sapling activation, NU8 branch, reported tip and checkpoint. A scan verifies the height and hash links, compact encodings, tree sizes and final Sapling, Orchard and Ironwood frontiers. The wallet library trial decrypts shielded notes locally. The wallet and checkpoint commit in a single SQLite transaction. The light client relies on the selected server for block contents and canonical chain selection. It does not verify consensus or prove that the server returned every transaction. A dishonest server can misreport activity.

A batch accepts up to 256 blocks, 4 MiB per decoded gRPC message and 16 MiB of serialized blocks. Oversize ranges and interruptions fail closed. An explicitly requested repair searches the last eight saved batch boundaries within 256 blocks and requires a matching older checkpoint. It rewinds and scans in a single transaction. It never rolls back merely because the server lags. A deeper disagreement requires investigation and possibly a fresh restore. A backup on an orphaned birthday cannot resolve that disagreement.

## Command interface

Use `zec-wallet.exe` for testnet and `zec-wallet.exe --mainnet` for mainnet. Send one UTF-8 JSON object on standard input and close the stream. Each process handles one request. For signing only, append `--session` and use the two-line protocol below. Check the response's ok field. Neither the passphrase nor backup belongs in a command line, shell history or diagnostic log. Only the Windows UI and trusted local programs should call the helper.

| Field | Use |
| --- | --- |
| op | create, open, status, sync, repair, export, restore, review, broadcast or retry |
| profile | 1 to 32 ASCII letters, digits, underscores or hyphens, case insensitive |
| port | Local port, defaults to 9067 |
| allowOnce | Exact public hostname and port shown in the UI, omitted for local access |
| password | Required on create, open and restore, 12 to 256 characters |
| backup | Hex-encoded age ciphertext returned by export, required on restore |
| recipient, amount | Required for review. Full unified address and integer zatoshis |
| txid | Required for broadcast or retry. Exact ID of the stored transaction |

The desktop uses `open` when entering a profile. The worker also supports `status` for trusted local programs with access to the database. The desktop lock does not restrict direct file access.

A single review request returns an unsigned review. In session mode, send the review request with a newline and read the returned review object. Display every field. Only after explicit approval, send a second line with op set to `approve`, the unchanged review object in `review` and the backup passphrase in `password`. Close the pipe to cancel. The approval window is five minutes. A signed response has no network side effect. Broadcast requires a new request. No endpoint permission carries over.

Balances are integers in zatoshis. A missing scan height means the balance is unknown. The mined total counts only net effects on the saved branch. The wallet library retains orphaned notes as pending. They are excluded from the displayed total. Spendability uses the library confirmation policy and is withheld when incomplete. A matching tip means caught up with that server at request time.

## Verification

The wallet requires SQLite 3.54.0 or later for [RUSTSEC-2026-0459](https://rustsec.org/advisories/RUSTSEC-2026-0459.html). Run `cargo test --manifest-path testnet/Cargo.toml --locked --release --test sqlite_version` to check the engine that executes wallet queries. The local `sqlite-compat` crate forwards the bindings required by `rusqlite` 0.37 to a single patched SQLite build. Remove it when the Zcash database dependencies support that version directly. Keep the engine check.

The gate never needs public network access. A local gRPC replay uses 64 public testnet blocks from heights 4,780,989 through 4,781,052 with before and after trees. The capture example is an opt-in developer command that contacts the public server and prints a new sample. Do not replace the benchmark fixture in place. The replay exercises an incompatible server, a stale tip, an interrupted fork and explicit repair. The separate test for a received payment injects a synthetic encrypted Ironwood note into scanner input. It checks credit, removal and repeated replay. No test coin transfer is broadcast by these checks.

The mainnet replay uses synthetic network metadata over the same public block fixture. Separate tests build and verify shielded transactions for both network parameter sets, simulate mining, confirm both wallet deltas, rewind and expire the transactions. These checks cannot establish mainnet acceptance.

The Windows gate and the clean rebuild run the packaged mainnet worker against a temporary loopback server. Two disposable accounts receive a synthetic deposit and make one payment. The test changes the approved fee, drops the first submission reply, restores the payer, corrupts a saved transaction and checks that an explicit retry transmits identical bytes. It then checks the payment, fee, change and recipient credit in the resulting activity. The block generator stays outside the package. The desktop tests separately delay the server response by 400 ms and require the UI to process callbacks at intervals of 250 ms or less.
