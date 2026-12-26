# Terminal contracts

Home, Wallet, Terminal, NFTs, Lab and Testnet share one Windows application. Checkout is a hosted child process inside that window. The lab starts `zec-lab.exe` and the wallet uses `zec-wallet.exe`. The terminal passes one JSON request on standard input to `zec-inspect.exe`, with only SystemRoot in its environment. The inspector has no signing, storage or network interface. Other software running as the same Windows user can still access local wallet files.

## Data sources

| Action | Destination | Disclosure |
| --- | --- | --- |
| Read local node | HTTP on 127.0.0.1 at the chosen port | getblockchaininfo, optional getblockhash and optional Basic cookie |
| Allow once | [ZecBlock](https://zecblock.com/docs.md) over HTTPS | Mainnet data and the previous checkpoint height when advancing |
| Look up a block | Last named data source | Height, used for getblock or a public block request |
| Market interval | Coinbase Exchange | ZEC-USD stats and selected candle interval |
| ZEC perpetual | [Hyperliquid](https://hyperliquid.gitbook.io/hyperliquid-docs/for-developers/api/info-endpoint/perpetuals) | Public perpetual market contexts, no account ID |
| Solana pools | [GeckoTerminal](https://www.geckoterminal.com/dex-api) | Bridged ZEC mint and requested results page |
| Pool detail | GeckoTerminal | Selected pool address for hourly candles and trades |
| Bridged supply or token precision | [Solana mainnet RPC](https://solana.com/docs/rpc/http/gettokensupply) | Public mint and finalized commitment |
| ZEC curves | GeckoTerminal for discovery, [Solana RPC](https://solana.com/docs/rpc/http/getmultipleaccounts) for account data | Two pool pages and the candidate mints and curve addresses. Direct lookup sends only the mint and curve address to Solana RPC. |
| Solana estimate | [Jupiter Swap](https://developers.jup.ag/docs/swap) | Both Solana mints, exact input amount and 1% slippage. No wallet address or signing key. |
| Signed estimate | [NEAR 1Click](https://docs.near-intents.org/api-reference/oneclick/request-a-swap-quote) | Pair, amount, illustrative addresses, deadline, tolerance, optional partner JWT |
| Request deposit terms | NEAR 1Click | Actual receiving and refund addresses, pair, exact amount, deadline, tolerance and optional partner key, after consent |
| Existing route status | [NEAR 1Click](https://docs.near-intents.org/integration/distribution-channels/1click-api/about-1click-api) | Deposit address and optional deposit memo in the HTTPS request URL, after one-time consent |
| Load Zilk Road | [Zilk Road](https://zilkroad.com/market) | Collection request and, by default, the item numbers of visible images |
| Review in ZEC Client | [Zilk Road account](https://zilkroad.com/account) and hosted verification services | IP, browser session, account address and selected item |
| Open unpaid order | Zilk Road | Signed-in account, listing ID and delivery address |
| Check order status | Zilk Road | Private order code and account session |
| Read an incoming memo | Selected lightwalletd server | One transaction ID and the connection IP |
| Address or invoice | Local process only | No remote data |

Network, Markets, Curves and the selected pool under Venues can refresh once a minute after an explicit request. For a pool, only its prices and trades refresh. Switching pools or opening a Jupiter quote stops that watch. Changing views, stopping updates or a failed refresh ends polling. Requests are bounded and cancellable. The terminal's HTTP data client bypasses proxies and follows no redirects. Embedded sign-in uses WebView2 networking and the merchant's own page resources. Successful snapshots stay in the process until refreshed or closed. Snapshots are not consensus verification or wallet synchronization. A server can report inaccurate data. Loopback authentication is for a trusted local service only. Never expose that RPC port publicly.

## Collectibles

**NFTs** reads the [zkSNARKs](https://zksnarks.net/) collection on demand. Search, filter and saved items stay in memory. The gallery requests up to six visible PNGs with two concurrent reads and a cache of 18 thumbnails. Selecting **Text only** stops pending image loads and clears the cache. It cannot undo prior network requests.

**Check listing** fetches a new snapshot and compares the item, listing ID and integer amount. Within 30 seconds, **Review in ZEC Client** starts an embedded `ZecCheckout.exe` session with those three public values. This is an experimental integration with Zilk Road's web application. Its endpoints and response fields can change. Only fixed asks are supported. The client has no bids, auction settlement or resale workflow.

1. Sign in using Zilk Road's embedded account page. Never enter wallet secrets there. Choose **Open receiving wallet** to switch to Wallet without an invoice. Use **Checkout** to return. Use **Activity** in a synced wallet to read an incoming text memo. Each lookup requests one recent incoming transaction and checks its ID and height against the local scan. A public request requires separate permission.
2. Confirm the account address that will receive the item. **Open unpaid order** rechecks the account and ask, then requests one order. Save the private order code. A timeout can leave an order open. Check the merchant account before trying again.
3. The client requires an unpaid, unexpired order for the exact amount, with no required payment memo. It accepts a mainnet unified deposit address with an Orchard receiver. The wallet pays only that receiver. If its encoding differs, compare both addresses in checkout. Unsupported receivers and partial deposits stop the flow, including when the merchant still shows the full balance due.
4. Select **Review in ZEC Client wallet** or use a compatible wallet to scan the [ZIP 321](https://zips.z.cash/zip-0321) QR. Use one method only. The native wallet acknowledges invoice validation through a local pipe before checkout reports acceptance. This does not authorize spending. The checkout session and order code never go to the signing worker. The signed payment record includes the item, listing and deadline on disk. Neither the transaction nor its memo includes those fields.
5. Check amount, destination, network fee and deadline in the wallet. Verify the order is still payable before broadcast. ZEC Client refuses signing and submission with 90 seconds or less remaining. A QR cannot enforce this. A transaction already broadcast can confirm later. A local reservation remains until the wallet sees confirmation or chain expiry.
6. Check the wallet for confirmation and **Check order status** for Zilk Road’s payment and account reports. They are separate checks. The first confirmed payment may win a contested listing. Never resend to resolve delayed status. Consult the merchant about disputes, delivery and refunds.

Use **View Zilk Road account** to review activity or sign in again without leaving the client. **Return to order** restores the same order. If the wallet refuses an invoice, check the order again before retrying. Closing checkout, reaching the payment cutoff or receiving a nonpayable status clears the matching unsigned invoice. A signed payment remains in the wallet. Payment stays hidden until another check confirms the original account and order terms.

Checkout uses a fresh InPrivate profile. Close checkout to end the session. Normal shutdown attempts to remove the temporary profile. A crash or locked files can leave temporary data. Opening the gallery does not start WebView2. The native wallet independently validates the invoice and requires its own signing and broadcast actions. The wallet cannot authenticate the merchant from an address alone.

## Payment requests

After checking the unified address locally, the terminal shows ZEC for mainnet, TAZ for testnet or synthetic ZEC for regtest. The ZIP 321 link and QR code use the same decimal amount without a currency symbol. Check the network and amount before sharing. Editing the address or amount clears the request and its unit.

## Venues

Load the perpetual and pool list independently. The mark, oracle, hourly funding rate and open interest come from one market context. These are perpetual contract readings, separate from the spot conversion under Markets.

Each Solana page contains up to 20 pools. The terminal checks that one token matches the exact bridged mint, shows both mint addresses and sorts by volume within the page. A matching mint does not establish the value or safety of the other asset. Select a pool and load the detail to request up to 24 hourly closing prices in USD and the latest five matching trades in the past day. Buy and sell refer to the first token shown. Drag between prices to measure a move, Shift-click to mark a price level or right-click to clear all marks. Each snapshot resets the annotations. Switching pools clears the previous chart. This panel does not place orders.

**Load ZEC supply** reads the raw amount from the finalized Solana mint and shows the slot and retrieval time. It does not add bridged units to native Zcash supply.

**Quote** uses the paired token from the selected row. Compare it against bridged ZEC, SOL or USDC. Reverse the direction to sell the paired token. Check the full mint addresses before requesting a price. For tokens outside those three fixed mints, the client first compares the decimal count with Solana RPC. It stops if the mint has no supply or the decimals differ.

Jupiter can route through other pools. The estimate checks the mints, exact input, minimum output, slippage and absence of a taker or transaction. Changing the amount or selection clears the result. A price is a snapshot. No order is submitted.

## Curves

Choose **Load curves** for Pump.fun pairs priced in bridged ZEC on Solana. Each page combines two GeckoTerminal pages, with a maximum of 40 candidates. The five available pages cover a limited set of pools. For a known mint, use **Check mint** to bypass discovery. **Inspect curve** on a supported pair in Venues fills in the mint without starting a lookup.

The inspector derives the [program addresses](https://solana.com/docs/core/pda/pda-derivation) locally. One finalized Solana request returns the token and curve accounts at the same slot. The client checks their program owners, the token precision, the [Pump account layout](https://github.com/pump-fun/pump-public-docs/blob/main/idl/pump.json), the bridged ZEC quote mint and reserve bounds. Check the full mint. A ticker alone cannot identify a token.

Enter an amount to estimate output and price impact locally using the virtual reserves and whole token base units. The result excludes fees, transfer taxes and market changes. Estimates stop at the available reserve or when the curve is complete. **View pair** opens the corresponding pool when present. This screen cannot submit an order.

Minute updates refresh the current page or the mint you checked. Editing the mint stops updates. If a selected curve disappears during a refresh, the previous snapshot stays visible with its timestamp and updates stop.

## Quote checks

Select the counter-asset to search the local [asset directory](desktop/RouteAssets.json) by symbol, chain or 1Click asset ID. Search for `bridged ZEC` to compare the Aptos, NEAR, Solana and Starknet representations. Native ZEC is always on the Zcash side. Select **Reverse** to change direction. The catalog is a snapshot, and inclusion says nothing about available liquidity.

The 25 December 2026 snapshot uses the [1Click token list](https://docs.near-intents.org/api-reference/oneclick/get-supported-tokens). Of 235 entries, 16 were marked deprecated. One native ZEC and 218 external listings remain across 39 networks. The two HyperCore USDC listings carry their token standards. Check the full identifier before requesting a quote. Prices are never taken from the directory.

209 external listings have local request templates in both directions. Dash, Litecoin, Miden, PRL and Quantus remain searchable with preview disabled pending suitable example addresses. Sample addresses come from public test vectors, token contracts and the [provider's chain examples](https://docs.near-intents.org/resources/chain-support). A template is not a promise that the provider accepts a pair, size or receiver. The provider's chain guide describes transparent Zcash support. An accepted dry quote to a unified address does not demonstrate a shielded payout.

To refresh the embedded data, compare the live token list with the snapshot by exact asset ID. Review added and removed IDs, duplicate names and changes to token standards or decimal precision. Each row contains the network code, display symbol, decimal precision and asset ID. Keep prices and timestamps out of these rows. The offline terminal test checks unique names and identifiers, round-trips the smallest unit, and constructs both directions for every enabled entry.

The preview requests EXACT_INPUT with dry enabled, a 15-minute request deadline and 100 basis points of slippage. Only amounts are editable. The example shielded address comes from [Zcash test vectors](https://github.com/zcash/zcash-test-vectors/blob/master/test-vectors/json/unified_address.json). Other example addresses are public constants. Never fund any of them.

The pinned signing key and exact field selection follow [the official 1Click SDK](https://github.com/defuse-protocol/one-click-sdk-typescript) version 0.1.26 and [the signature specification](https://docs.near-intents.org/integration/distribution-channels/1click-api/verify-quote-signature). The Rust helper verifies the signed projection with ed25519-dalek. The desktop checks the projection against its own request, checks freshness and amount bounds, and uses integer asset units. The preview rejects duplicate JSON keys, deposit instructions, invalid signatures, mismatched requests and stale prices. Provider signing key changes require a reviewed update. The dry signature does not cover fee breakdowns or timing estimates. Do not infer them from the signed price.

The optional [partner JWT](https://docs.near-intents.org/integration/distribution-channels/1click-api/authentication) selects partner pricing. The normal request needs no credentials. A credential is sent in an X-API-Key header only to the fixed 1Click endpoint. It is not a wallet key. Do not embed shared partner secrets in a distributed app. Clearing a managed UI field is not a guarantee of memory erasure.

## External wallet orders

**Use external wallets** opens a separate form for SOL, USDC and bridged ZEC on Solana, in either direction against native ZEC. [1Click documents transparent Zcash only](https://docs.near-intents.org/resources/chain-support). The app checks address syntax locally. It cannot establish ownership or verify that an exchange will credit a deposit. The [provider terms](https://docs.near-intents.org/security-compliance/terms-of-service) apply.

A single confirmation allows one real quote request with `dry=false`. The inspector applies the provider signature check to the deposit terms. The desktop checks the asset IDs, amount, refund and receiving addresses, deadline, freshness and minimum output against the request. It rejects deposit memos, mismatched addresses and unsupported networks. The withdrawal fee, when quoted, is included in the expected output. A separate refund fee can apply.

The user reviews the signed terms before revealing the deposit address. The instruction window closes five minutes before the deadline, including after a clock change that exhausts the original countdown. Confirmation time varies. All payment and signing take place in an external wallet. Read the [walkthrough](FIRST-RUN.md#review-an-external-swap).

## Check a deposit

Open **Swap / Bridge**, expand **Track an existing 1Click deposit** and use the deposit address and memo from an existing provider receipt. The endpoint sees your IP and can associate your lookup with that route. The request can appear in the provider's logs. Never enter a wallet key or recovery phrase. The partner credential field is for quotes only.

**Track deposit** carries the signed receipt into the status form in memory. A returned quote must still match the signed terms, even after the sending window closes. Editing the deposit or memo discards that receipt and starts a manual lookup.

Each request needs fresh consent. The panel checks the returned address, memo, Zcash route, known asset IDs and state. It labels the result as a provider report. The status endpoint is separate from the signed estimate, and a success or refund still needs confirmation in the receiving wallet. A failed or incomplete deposit is never a reason to pay again automatically. Changing the input removes the previous status. Collapsing the section or leaving the tab clears the fields.

### What a shielded payout can expose

An external swap can publish the Zcash receiver and gross withdrawal amount on another chain, even when the final Zcash note is shielded. Use a dedicated receiving address for swaps. Reusing the address for other payments can link them to the swap.

For an existing order, compare the provider's destination transaction ID with the receiving wallet's mined activity. Check the credited amount against the signed minimum and record any difference from the provider report. The provider's reported withdrawal fee can differ from the deduction implied by the gross withdrawal and wallet credit. A mismatch calls for reconciliation before another payment. The external order form never reads the shielded wallet or submits funds.

## Release checks

`python tools/check.py` uses an offline HTTP replay, the real Rust helper, a signed public fixture and hidden WPF surfaces. It checks cancellation, outage consent, conflicting or behind sources, local invoice policy, key isolation and quote rejection. Tests distinguish previews from orders, exercise the review and expiry screens and reject a reported success without the matching signed receipt. The fixture contains a historical dry quote using an official test address. No live market, real account or API key is needed to reproduce the gate.

The network tab supports a mainnet node only for public RPC reads. It cannot discover notes, prove wallet balances or move funds. The [wallet](PAYMENTS.md) handles compact-block scans, rollback and recovery separately. A partner key does not enable spending.
