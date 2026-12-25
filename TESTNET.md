# Testnet wallet

Run the Windows instructions in [first run](FIRST-RUN.md). The helper runs independently of the regtest signer and market terminal. Its only outside connection is the operator-selected lightwalletd stream. It cannot submit transactions. It has no Helius, NEAR or exchange dependency.

## Wallet and recovery

One profile has one ZIP 32 account and a stable Orchard-only unified testnet address. A new wallet starts 64 blocks before the reported tip. It receives test coins only. Reusing the address can link payments. The number next to a receipt counts blocks on the saved branch, including the payment block.

The profile directory contains an age-encrypted recovery file and a SQLite wallet. The backup contains a version marker, seed and initial testnet tree state. The SQLite file holds viewing data in the clear. Anyone with access to the file may learn private financial information. Use a dedicated Windows account, restrict access to that directory and use disk encryption. Only the seed backup uses the passphrase. It does not lock the viewing interface. There is no plaintext seed export. Take a new backup if you change profiles.

The worker publishes a new profile only once initialization completes, and refuses to replace an existing profile. Restore reads an encrypted file offline and recreates the address at its original birthday. Check that the restored address matches and rescan before trusting balances. Recovery assumes the birthday checkpoint remains on the chosen chain.

## Chain checks

The local source must implement the [lightwalletd gRPC protocol](https://github.com/zcash/lightwallet-protocol) on a loopback port from 1024 to 65535. Use an indexer backed by your own synchronized testnet node. Raw Zebra RPC belongs in the terminal. The only supported external endpoint is [the Foundation testnet server](https://zfnd.org/zinder-one-index-for-every-wallet-explorer-and-operator/). Public access requires a new explicit grant for each action. This includes retry after failure. No connection is made when opening a profile, exporting or restoring.

Each action checks testnet identity, Sapling activation, NU8 branch, reported tip and checkpoint. A scan verifies the height and hash links, compact encodings, tree sizes and final Sapling, Orchard and Ironwood frontiers. The wallet library trial decrypts shielded notes locally. The wallet and checkpoint commit in a single SQLite transaction. The light client relies on the selected server for block contents and canonical chain selection. It does not verify consensus or prove that the server returned every transaction. A dishonest server can misreport activity.

A batch accepts up to 256 blocks, 4 MiB per decoded gRPC message and 16 MiB of serialized blocks. Oversize ranges and interruptions fail closed. An explicitly requested repair searches the last eight saved batch boundaries within 256 blocks and requires a matching older checkpoint. It rewinds and scans in a single transaction. It never rolls back merely because the server lags. A deeper disagreement requires investigation and possibly a fresh restore. A backup on an orphaned birthday cannot resolve that disagreement.

## Command interface

Run the helper with no command arguments. Send one UTF-8 JSON object on standard input and close the stream. Each process handles one request. Check the response's ok field. Neither the passphrase nor backup belongs in a command line, shell history or diagnostic log. Only the Windows UI and trusted local programs should call the helper.

| Field | Use |
| --- | --- |
| op | create, status, sync, repair, export or restore |
| profile | 1 to 32 ASCII letters, digits, underscores or hyphens, case insensitive |
| port | Local port, defaults to 9067 |
| allowOnce | Exact public hostname and port shown in the UI, omitted for local access |
| password | Required on create and restore, 12 to 256 characters |
| backup | Hex-encoded age ciphertext returned by export, required on restore |

Balances are integers in zatoshis. A missing scan height means the balance is unknown. The mined total counts only net effects on the saved branch. The wallet library retains orphaned notes as pending. They are excluded from the displayed total. Spendability uses the library confirmation policy and is withheld when incomplete. A matching tip means caught up with that server at request time.

## Verification

The gate never needs public network access. A local gRPC replay uses 64 public testnet blocks from heights 4,780,989 through 4,781,052 with before and after trees. The capture example is an opt-in developer command that contacts the public server and prints a new sample. Do not replace the benchmark fixture in place. The replay exercises an incompatible server, a stale tip, an interrupted fork and explicit repair. The separate test for a received payment injects a synthetic encrypted Ironwood note into scanner input. It checks credit, removal and repeated replay. No test coin transfer is broadcast by these checks.
