# ZEC Client for Windows

## Developer preview 0.1.0-beta.3

Extract the whole folder and open **ZecClient.exe**. Keep the other files beside it. This build uses the x64 .NET 9 Desktop Runtime on Windows. It runs offline with no compiler, wallet server or node installed.

**Use synthetic funds only in the lab.** The two fixed accounts are public examples. Never send them funds, use their addresses elsewhere or enter a seed phrase. Mainnet wallet operations and transaction broadcast are disabled. Local builds are unsigned.

## Try a testnet wallet

Choose **Testnet** or run `ZecClient.exe --testnet`. This opens a separate receive-only wallet. Use test coins only. No funds are needed to verify recovery.

1. Choose a new local profile name and enter the same unique backup passphrase twice. Use at least 12 characters. A lost passphrase cannot be reset.
2. Choose **Create locally** for your own testnet lightwalletd or compatible gRPC indexer. Set the loopback port first. A Zebra JSON-RPC port will not work here. Alternatively choose **Create via public server once**. The named server sees your IP address and block range. No switch happens automatically.
3. Choose **Save encrypted backup**. Save to a new file outside the app. Store the passphrase separately. To check recovery, choose **+ New**, enter a different profile name and the original passphrase, then choose **Restore from .age file**. Verify the address matches before using it.
4. **Open** loads the profile by name offline. A restored wallet needs a scan to show balances. Sync from your chosen source, up to 256 blocks per action. Repeat if incomplete. Cancel stops the worker. Reopen to check the last committed height.
5. A chain mismatch stops sync. Investigate your source. Choose **Repair** on a trusted source to replay from a shared recent checkpoint. A failed repair preserves the saved branch. If the fork is too deep, recover to a fresh profile and rescan.

Only the seed backup is encrypted. Windows users with access to `%LOCALAPPDATA%\ZecClient\Testnet` may see viewing keys, addresses, amounts and activity. Clipboard history can retain copied addresses. This is a light wallet that trusts a server for its view of the chain. The same address is shown each time. Keep it private.

## Open the terminal

Choose **Terminal** in the top bar, or launch `ZecClient.exe --terminal` directly. The terminal runs in a separate process. Opening it makes no requests. Close it to clear the session. Every provider can observe your IP address when you request data.

- **Network** reads mainnet statistics from a local Zebra-compatible JSON-RPC endpoint. The optional local cookie field accepts the full username and password pair from your RPC cookie. Use it only with your trusted loopback port. **Allow once** reads ZecBlock for one update, including the previous height if needed to match the checkpoint. Each block lookup names its source. Data is reported by that source. An older or conflicting checkpoint is rejected. Reopen the terminal to discard the in-memory checkpoint after investigating a reorg.
- **Markets** loads ZEC/USD snapshots on demand from Coinbase Exchange. Type an amount to see its approximate value. The amount stays on your computer.
- **Swap / Bridge** requests a signed price estimate from NEAR 1Click. Reverse the pair to change direction. The preview uses public test addresses and sends the pair and amount, never your payment address. There is no deposit, signing or execution. Never pay an example address. A quoted payout does not guarantee shielded settlement.
- **Privacy** checks an address locally. A unified address may contain public and shielded receivers.
- **Payments** creates a ZIP 321 link and QR code locally. Use a fresh unified receiving address you control with an Orchard receiver and no public or unknown receivers. Verify ownership, network and amount independently. Anyone with the link can read those details. Clipboard history may retain them. This tool does not monitor or collect payments.

No API key is required to try these features. To test partner pricing, expand the optional JWT field in **Swap / Bridge**. Paste a NEAR **partner** key there only. It goes to 1Click for one preview. The field clears when you request the quote, switch tabs or close the window. The app does not save it to disk. Never put a key in Git, screenshots or chat. No Helius key is used.

## Try a shielded payment

1. Alice starts with 0.03 test ZEC. Leave the amount at 0.02 and choose **Review payment**.
2. Check Bob's address, the 0.00002 ZEC fee, the 0.00998 ZEC change and the transaction ID. Cancel if anything looks wrong.
3. Choose **Sign and prove locally**. The first proof loads a proving key. The signed transaction stays pending on disk.
4. Close and reopen the app. Confirm that the transaction ID is unchanged. Select **Simulate confirmation**. Bob's viewing key decrypts the payment. Alice's viewing key decrypts her change.
5. Select **Rescan notes** and **Roll back block**. The original payment returns to pending. Simulate confirmation again without a second signature.

## Try an outage

Select **Simulate an outage**. You can wait without making any choice, restore the local source or approve **lab-light** for the current outage. The light source is an offline stand-in. Approval expires on restart or return to local. No real servers are contacted. Block inclusion, the node and the outage are simulated. Transaction construction, signing, proving, verification and trial decryption run locally.

## Sessions and recovery

Each session has one synthetic input. Choose **New session** for a fresh one. Use the session menu to switch back. The lab stores its files under `%LOCALAPPDATA%\ZecClient\Regtest`. Close the lab before copying this directory for backup. Only one instance can use it at once.

An interrupted operation may leave an input reserved. The lab refuses to reuse it. Keep the original session and start a new one. If a saved session is damaged, do not edit its files to bypass the check.

## Command line

Close the desktop app first. Start `zec-lab.exe` and enter `help` for available commands. Each command arrives on standard input. The CLI emits a JSON object per line. It reports a nonzero exit code if any command was rejected. The CLI and desktop use the same local sessions.
