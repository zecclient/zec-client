# ZEC Client for Windows

## Developer build 0.1.0-beta.9

**Home shows Zcash mainnet wallets.** This unsigned build is experimental and unaudited. Mainnet transactions move real ZEC and can be irreversible. Use the offline lab or testnet for evaluation. Never use a production wallet or send funds to a sample address.

Extract the complete folder. Keep all files beside `ZecClient.exe`. Install the Windows x64 .NET 10 Desktop Runtime. Checkout also uses the Microsoft Edge WebView2 Runtime.

| Start | Environment |
| --- | --- |
| `ZecClient.exe` | Home, saved mainnet wallets |
| `ZecClient.exe --mainnet` | Wallet, real ZEC |
| `ZecClient.exe --testnet` | Testnet, test coins (TAZ) |
| `ZecClient.exe --lab` | Offline synthetic accounts |
| `ZecClient.exe --terminal` | Terminal and marketplace |

Use the left sidebar to switch views in one window. **Ctrl+1** through **Ctrl+6** open Home, Wallet, Terminal, NFTs, Lab and Testnet. **Ctrl+L** locks both wallets, clears private terminal fields and closes checkout.

Home masks names and amounts. Select a card to unlock that wallet. Use the arrows to browse multiple wallets. **Show names** reveals wallet names and keeps balances hidden. **Show balance** displays the total and available ZEC from the last scan. A saved reading can be outdated. Sync before spending.

## Create a wallet and verify recovery

1. Run `ZecClient.exe --testnet` for the first exercise. Check the badge before each action. Wallets and encrypted backups are network specific.
2. Select **Create**, choose a wallet name and enter a unique passphrase twice. Use at least 12 characters. There is no reset.
3. **Create wallet** contacts the displayed public server once. It sees your IP and requested blocks. To connect to your own lightwalletd instead, select **Use my node**, set its port and choose **Create with my node**. The client never switches servers automatically.
4. On **Receive**, choose **Save backup** and keep the passphrase separately. Lock the wallet. Choose **Restore**, enter a different name and the original passphrase, then select your encrypted .age file. Verify that the restored address matches. Sync to rebuild balances.
5. Select **Open**, choose **Show saved wallets**, select a name and enter its passphrase. **Unlock wallet** works offline. The view locks after five minutes of wallet inactivity and on Windows session lock. Signing requires separate approval.
6. Each sync scans up to 256 blocks. Repeat until caught up. The checkpoint reflects the most recent completed scan. A chain mismatch stops sync. Investigate the source before using **Repair** to rescan from a recent common checkpoint. Deep forks may require fresh recovery.

## Find a payment

Choose **Activity** in an unlocked wallet. The list shows up to 25 recent mined transactions, newest blocks first. **Received** adds to the balance and **Spent** includes the fee. Select a row for its confirmation count and full transaction ID. **All payments** returns to the list.

For a receipt, choose **Read locally** to request its memo from your node or **Public server once** to review a single public request. The selected server sees the transaction ID. The wallet decrypts the memo on this device. **Hide memo** clears it. A new scan also clears the text.

## Review and send test coins

1. Use two distinct testnet accounts. Fund the sender with test coins and sync until the **available** balance covers the payment, fee and positive change.
2. In **Send**, paste the recipient's Orchard-only testnet unified address. Enter TAZ with at most eight decimal places. Select **Review payment**. Check the network, entire address, payment, fee, total, change and expiry. Cancel if any detail is unexpected.
3. Enter the backup passphrase and select **Sign payment**. Signing saves a transaction to disk. It reserves this account until mining or expiry. No server is contacted during signing.
4. Under **Pending**, select the broadcast server and confirm. The server sees the signed transaction and connection information. Sync both wallets to check **Activity**. Mined debits include the fee.
5. If interrupted, reopen the profile and sync. Verify the saved ID. Retry sends the exact same transaction and requires a separate decision. Never recreate a payment while its status is unknown. A backup restores keys and mined history after scanning. It cannot recover a pending transaction on a new device.

Only the seed backup is encrypted. Viewing keys, amounts, addresses, history and signed transactions are sensitive and readable in the network folder under `%LOCALAPPDATA%\ZecClient`. Protect the Windows profile and disk. Clipboard history may retain copied addresses. Reusing a receiving address can link payments. A light client trusts the selected indexer for its view of the chain.

## Open the terminal

Open **Terminal** from the sidebar. It starts offline. Every provider sees your IP when you request data. On Network, Markets, Venues and Curves, **Update every minute** polls the last successfully loaded source while the page is open. **Stop updates** ends polling. Changing pages or a failed automatic refresh also stops it.

- **Network** reads mainnet statistics from a local Zebra-compatible JSON-RPC endpoint. The optional local cookie field accepts the full username and password pair from your RPC cookie. Use it only with your trusted loopback port. **Allow once** reads ZecBlock for one update, including the previous height if needed to match the checkpoint. Each block lookup names its source. Data is reported by that source. An older or conflicting checkpoint is rejected. Restart the client to discard the in-memory checkpoint after investigating a reorg.
- **Markets** loads ZEC/USD snapshots on demand from Coinbase Exchange. Choose **24 hours** or **30 days** for the chart. The range beside it always covers the last 24 hours. Type an amount to see its approximate value. The amount stays on your computer. Drag between closing prices to measure a move. Shift-click to mark a price level. Right-click to clear marks. New readings reset the chart.
- **Venues** shows the ZEC perpetual on Hyperliquid and bridged ZEC pools on GeckoTerminal. Filter by pair or mint, sort the current page by liquidity or volume, then check **Pool and mint addresses** before loading the chart and trades. Minute updates apply to the selected pool’s chart and trades only. Changing pools or opening a quote stops them. Choose **Load ZEC supply** to read the Solana mint separately.
- **Curves** shows Pump.fun pairs priced in bridged ZEC on Solana. Choose **Load curves** to browse or paste a token mint and choose **Check mint**. For an open curve, switch between **Buy** and **Sell** to estimate price impact before fees. Amounts stay local. This does not place a trade.
- **Jupiter** is inside Venues. **Quote** compares the paired token against bridged ZEC, SOL or USDC. Jupiter receives the pair and amount. Solana RPC checks unfamiliar mint precision first. No wallet address is required and the estimate does not place an order.
- **Swap / Bridge** previews a price using public examples. Select an asset and use **Reverse** to change direction. Previews never create deposit instructions. Never send funds to an example address.
- **Use external wallets** is available for native ZEC paired with SOL, USDC or bridged ZEC on Solana. This experimental path requires a transparent Zcash wallet and a Solana wallet. Both addresses can become publicly linked. Check the exact network and mint. Read the [1Click terms](https://docs.near-intents.org/security-compliance/terms-of-service) before you continue.
- **Track an existing 1Click deposit** is inside Swap / Bridge. A lookup sends the deposit address and optional memo to the provider after a separate confirmation. Verify any reported settlement in the destination wallet.
- **NFTs** loads the zkSNARKs collection on demand. Zilk Road sees your IP and visible image IDs. Choose **Text only** first to skip images. Select **Newest** to sort by listing time or **Lowest ask** to return to price order. Search by number or trait, select a fixed ask and choose **Check listing**, then **Review in ZEC Client**.
- **Privacy** checks an address locally. A unified address may contain public and shielded receivers.
- **Payments** creates a ZIP 321 link and QR code locally. **Request QR** on Receive fills in the wallet address for you. Use a fresh unified receiving address you control with an Orchard receiver and no public or unknown receivers. Verify ownership, network and amount independently. Anyone with the link can read those details. Clipboard history may retain them. This tool does not monitor or collect payments.

No API key is required to try these features. To test partner pricing, expand **Partner pricing** in **Swap / Bridge**. Paste a NEAR **partner** key there only. It goes to 1Click for one preview or deposit request. The field clears when you request the quote, switch tabs or close the window. The app does not save it to disk. Never put a key in Git, screenshots or chat. No Helius key is used.

## Review an external swap

1. In **Swap / Bridge**, check the direction and choose **Use external wallets**. Enter the receiving address on the destination chain and a refund address on the sending chain. Verify that you control both addresses.
2. Review the disclosure. **Request deposit terms** sends your details to 1Click. It can create a real deposit address. The shielded wallet stays separate.
3. Check the exact input, minimum output, addresses, fees and deadline. A missing fee is unknown. **Show deposit address** reveals the external payment instructions. Check the asset and full address again in your sending wallet.
4. Only your external wallet sends funds. The client hides instructions five minutes before the provider deadline. Confirmation can take longer. Never send after the cutoff or reuse an old address.
5. Record the deposit address privately. **Track deposit** fills the status form. Confirm each lookup separately. Check the destination or refund wallet before taking further action. Never pay twice because a report is delayed.

Leaving the screen clears the order details. Clearing the view cannot cancel a deposit, undo a transfer or erase a copied address from clipboard history. Live funding, refund and delivery through this interface still need verification.

## Run the offline lab

Choose **Lab** or run `ZecClient.exe --lab`. All accounts and transfers here are synthetic. Never send funds to a lab address.

1. Alice starts with 0.03 test ZEC. Leave the amount at 0.02 and choose **Review payment**.
2. Check Bob's address, the 0.00002 ZEC fee, the 0.00998 ZEC change and the transaction ID. Cancel if anything looks wrong.
3. Choose **Sign and prove locally**. The first proof loads a proving key. The signed transaction stays pending on disk.
4. Close and reopen the lab. Confirm that the transaction ID is unchanged. Select **Simulate confirmation**. Bob's viewing key decrypts the payment. Alice's viewing key decrypts her change.
5. Select **Rescan notes** and **Roll back block**. The original payment returns to pending. Simulate confirmation again without a second signature.

## Try an outage

Select **Simulate an outage**. You can wait without making any choice, restore the local source or approve **lab-light** for the current outage. The light source is an offline stand-in. Approval expires on restart or return to local. No real servers are contacted. Block inclusion, the node and the outage are simulated. Transaction construction, signing, proving, verification and trial decryption run locally.

## Sessions and recovery

Each session has one synthetic input. Choose **New session** for a fresh one. Use the session menu to switch back. The lab stores its files under `%LOCALAPPDATA%\ZecClient\Regtest`. Close the client before copying this directory for backup. Only one instance can use it at once.

An interrupted operation may leave an input reserved. The lab refuses to reuse it. Keep the original session and start a new one. If a saved session is damaged, do not edit its files to bypass the check.

## Command line

Close the desktop app first. Start `zec-lab.exe` and enter `help` for available commands. Each command arrives on standard input. The CLI emits a JSON object per line. It reports a nonzero exit code if any command was rejected. The CLI and desktop use the same local sessions.

## Zilk Road checkout

Experimental. The signed-in order and delivery flow still needs live verification. A real order can involve a deadline, a competing payment and refund risk.

1. Sign in inside checkout. Never enter a wallet password or seed into the embedded page. Choose **Open receiving wallet** to switch to the wallet. Select **Checkout** in the title bar to return. To retrieve a verification memo, sync that wallet and open **Activity**. Select the receipt and use **Read locally** or approve **Public server once**. A lookup reveals the transaction ID to that server. Enter the code only in the verification page.
2. Check the delivery address and item. **Open unpaid order** creates an order with Zilk Road. Save the order code privately. If creation times out, check your account before trying again.
3. Review the exact amount and deposit. Choose one payment method. In the ZEC Client wallet, open your mainnet wallet, sync, review the Orchard receiver and fee, and sign locally. Check the order again before approving broadcast. The wallet refuses late submissions. An external wallet using the QR cannot enforce the order deadline.
4. Check **Activity** for the transaction and **Check order status** for payment and ownership reported by Zilk Road. A delayed status is never a reason to pay twice. Keep checkout open until you have recorded the result. If sign-in expires, choose **View Zilk Road account**, sign in again and choose **Return to order**. Recheck the order before paying. Closing checkout ends the session and clears its unsigned invoice. Signed transactions stay in the wallet. Closing the window does not cancel a merchant order.
