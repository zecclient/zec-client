# ZEC Client for Windows

## Developer build 0.1.0-beta.9

**The default window uses Zcash mainnet.** This unsigned build is experimental and unaudited. Mainnet transactions move real ZEC and can be irreversible. Use the offline lab or testnet for evaluation. Never use a production wallet or send funds to a sample address.

Extract the complete folder. Keep all files beside `ZecClient.exe`. Install the Windows x64 .NET 10 Desktop Runtime. Checkout also uses the Microsoft Edge WebView2 Runtime.

| Start | Environment |
| --- | --- |
| `ZecClient.exe` or `ZecClient.exe --mainnet` | Mainnet, real ZEC |
| `ZecClient.exe --testnet` | Testnet, test coins (TAZ) |
| `ZecClient.exe --lab` | Offline synthetic accounts |
| `ZecClient.exe --terminal` | Terminal and marketplace |

## Create a wallet and verify recovery

1. Run `ZecClient.exe --testnet` for the first exercise. Check the badge before each action. Wallets and encrypted backups are network specific.
2. Choose a profile name. Enter a unique passphrase twice, at least 12 characters. There is no passphrase reset.
3. Set the loopback gRPC port for a synchronized lightwalletd-compatible indexer on the chosen network. Select **Create locally**. A raw Zebra RPC port will not work. Alternatively, allow the named public server once. It sees your IP and requested blocks. An unavailable server never triggers a switch.
4. Select **Save encrypted backup**, choose a new file and keep the passphrase separately. Select **Lock**, enter a different profile name and the original passphrase, then **Restore from .age file**. Verify that the restored address matches. Sync to rebuild balances.
5. Enter the profile name and backup passphrase, then select **Open** to reopen offline. Use **Lock** or **Ctrl+L** to clear the view. The desktop locks after five minutes without input and on Windows session lock. Signing always requires a separate approval.
6. Each sync scans up to 256 blocks. Repeat until caught up. The checkpoint reflects the most recent completed scan. A chain mismatch stops sync. Investigate the source before using **Repair** to rescan from a recent common checkpoint. Deep forks may require fresh recovery.

## Review and send test coins

1. Use two distinct testnet accounts. Fund the sender with test coins and sync until the **available** balance covers the payment, fee and positive change.
2. In **Send**, paste the recipient's Orchard-only testnet unified address. Enter TAZ with at most eight decimal places. Select **Review payment**. Check the network, entire address, payment, fee, total, change and expiry. Cancel if any detail is unexpected.
3. Enter the backup passphrase and select **Sign and prove locally**. Signing saves a transaction to disk. It reserves this account until mining or expiry. No server is contacted during signing.
4. Under **Pending**, select the broadcast server and confirm. The server sees the signed transaction and connection information. Sync both wallets to check **Activity**. Mined debits include the fee.
5. If interrupted, reopen the profile and sync. Verify the saved ID. Retry sends the exact same transaction and requires a separate decision. Never recreate a payment while its status is unknown. A backup restores keys and mined history after scanning. It cannot recover a pending transaction on a new device.

Only the seed backup is encrypted. Viewing keys, amounts, addresses, history and signed transactions are sensitive and readable in the network folder under `%LOCALAPPDATA%\ZecClient`. Protect the Windows profile and disk. Clipboard history may retain copied addresses. Reusing a receiving address can link payments. A light client trusts the selected indexer for its view of the chain.

## Open the terminal

Choose **Terminal**, or launch `ZecClient.exe --terminal` directly. The terminal runs in a separate process. Opening it makes no requests. Close it to clear the session. Every provider can observe your IP address when you request data.

- **Network** reads mainnet statistics from a local Zebra-compatible JSON-RPC endpoint. The optional local cookie field accepts the full username and password pair from your RPC cookie. Use it only with your trusted loopback port. **Allow once** reads ZecBlock for one update, including the previous height if needed to match the checkpoint. Each block lookup names its source. Data is reported by that source. An older or conflicting checkpoint is rejected. Reopen the terminal to discard the in-memory checkpoint after investigating a reorg.
- **Markets** loads ZEC/USD snapshots on demand from Coinbase Exchange. Type an amount to see its approximate value. The amount stays on your computer.
- **Venues** shows the ZEC perpetual on Hyperliquid and bridged ZEC pools on GeckoTerminal. Choose a pool, check its mint addresses, then load hourly prices and recent trades. Each lookup is optional.
- **Swap / Bridge** requests a signed price estimate from NEAR 1Click. Reverse the pair to change direction. The preview uses public test addresses and sends the pair and amount, never your payment address. There is no deposit, signing or execution. Never pay an example address. A quoted payout does not guarantee shielded settlement.
- **Track an existing 1Click deposit** is inside Swap / Bridge. A lookup sends the deposit address and optional memo to the provider after a separate confirmation. Verify any reported settlement in the destination wallet.
- **NFTs** loads the zkSNARKs collection on demand. Zilk Road sees your IP and visible image IDs. Choose **Text only** first to skip images. Search by number or trait, select a fixed ask and choose **Check listing**, then **Review in ZEC Client**.
- **Privacy** checks an address locally. A unified address may contain public and shielded receivers.
- **Payments** creates a ZIP 321 link and QR code locally. Use a fresh unified receiving address you control with an Orchard receiver and no public or unknown receivers. Verify ownership, network and amount independently. Anyone with the link can read those details. Clipboard history may retain them. This tool does not monitor or collect payments.

No API key is required to try these features. To test partner pricing, expand the optional JWT field in **Swap / Bridge**. Paste a NEAR **partner** key there only. It goes to 1Click for one preview. The field clears when you request the quote, switch tabs or close the window. The app does not save it to disk. Never put a key in Git, screenshots or chat. No Helius key is used.

## Run the offline lab

Choose **Offline lab** or run `ZecClient.exe --lab`. All accounts and transfers here are synthetic. Never send funds to a lab address.

1. Alice starts with 0.03 test ZEC. Leave the amount at 0.02 and choose **Review payment**.
2. Check Bob's address, the 0.00002 ZEC fee, the 0.00998 ZEC change and the transaction ID. Cancel if anything looks wrong.
3. Choose **Sign and prove locally**. The first proof loads a proving key. The signed transaction stays pending on disk.
4. Close and reopen the lab. Confirm that the transaction ID is unchanged. Select **Simulate confirmation**. Bob's viewing key decrypts the payment. Alice's viewing key decrypts her change.
5. Select **Rescan notes** and **Roll back block**. The original payment returns to pending. Simulate confirmation again without a second signature.

## Try an outage

Select **Simulate an outage**. You can wait without making any choice, restore the local source or approve **lab-light** for the current outage. The light source is an offline stand-in. Approval expires on restart or return to local. No real servers are contacted. Block inclusion, the node and the outage are simulated. Transaction construction, signing, proving, verification and trial decryption run locally.

## Sessions and recovery

Each session has one synthetic input. Choose **New session** for a fresh one. Use the session menu to switch back. The lab stores its files under `%LOCALAPPDATA%\ZecClient\Regtest`. Close the lab before copying this directory for backup. Only one instance can use it at once.

An interrupted operation may leave an input reserved. The lab refuses to reuse it. Keep the original session and start a new one. If a saved session is damaged, do not edit its files to bypass the check.

## Command line

Close the desktop app first. Start `zec-lab.exe` and enter `help` for available commands. Each command arrives on standard input. The CLI emits a JSON object per line. It reports a nonzero exit code if any command was rejected. The CLI and desktop use the same local sessions.

## Zilk Road checkout

Experimental. The signed-in order and delivery flow still needs live verification. A real order can involve a deadline, a competing payment and refund risk.

1. Sign in inside checkout. Never enter a wallet password or seed into the embedded page. Choose **Open receiving wallet** to start ZEC Client without a payment request. To retrieve a verification memo, sync that wallet and open **Activity**. Select the receipt and use **Read locally** or approve **Public server once**. A lookup reveals the transaction ID to that server. Enter the code only in the verification page.
2. Check the delivery address and item. **Open unpaid order** creates an order with Zilk Road. Save the order code privately. If creation times out, check your account before trying again.
3. Review the exact amount and deposit. Choose one payment method. In the ZEC Client wallet, open your mainnet profile, sync, review the Orchard receiver and fee, and sign locally. Check the order again before approving broadcast. The wallet refuses late submissions. An external wallet using the QR cannot enforce the order deadline.
4. Check **Activity** for the transaction and **Check order status** for payment and ownership reported by Zilk Road. A delayed status is never a reason to pay twice. Keep checkout open until you have recorded the result. If sign-in expires, choose **View Zilk Road account**, sign in again and choose **Return to order**. Recheck the order before paying. Closing checkout ends the session.
