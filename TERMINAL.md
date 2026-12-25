# Terminal contracts

The shielded wallet, offline lab and read-only terminal run in separate Windows processes. They share UI resources. Only the lab starts `zec-lab.exe`. The terminal starts `zec-inspect.exe` with an empty environment except SystemRoot and a single JSON request on stdin. The helper has no storage, wallet, signing or network calls. Process separation prevents accidental sharing through app state. Other software running as this Windows user may still access wallet files.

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
| Signed estimate | [NEAR 1Click](https://docs.near-intents.org/api-reference/oneclick/request-a-swap-quote) | Pair, amount, illustrative addresses, deadline, tolerance, optional partner JWT |
| Existing route status | [NEAR 1Click](https://docs.near-intents.org/integration/distribution-channels/1click-api/about-1click-api) | Deposit address and optional deposit memo in the HTTPS request URL, after one-time consent |
| Address or invoice | Local process only | No remote data |

There is no feed or retry worker. Requests are bounded and cancellable. The client bypasses proxies and follows no redirects. Successful snapshots stay in the process until refreshed or closed. Snapshots are not consensus verification or wallet synchronization. A server can report inaccurate data. Loopback authentication is for a trusted local service only. Never expose that RPC port publicly.

## Payment requests

After checking the unified address locally, the terminal shows ZEC for mainnet, TAZ for testnet or synthetic ZEC for regtest. The ZIP 321 link and QR code use the same decimal amount without a currency symbol. Check the network and amount before sharing. Editing the address or amount clears the request and its unit.

## Venues

Load the perpetual and pool list independently. The mark, oracle, hourly funding rate and open interest come from one market context. These are perpetual contract readings, separate from the spot conversion under Markets.

Each Solana page contains up to 20 pools. The terminal checks that one token matches the exact bridged mint, shows both mint addresses and sorts by volume within the page. A matching mint does not establish the value or safety of the other asset. Select a pool and load the detail to request up to 24 hourly closing prices in USD and the latest five matching trades in the past day. Buy and sell refer to the first token shown. Switching pools clears the previous chart. This panel does not place orders.

## Quote checks

Select the counter-asset to search the local [asset directory](desktop/RouteAssets.json) by symbol, chain or 1Click asset ID. Search for `bridged ZEC` to compare the Aptos, NEAR, Solana and Starknet representations. Native ZEC is always on the Zcash side. Select **Reverse** to change direction. The catalog is a snapshot, and inclusion says nothing about available liquidity.

The 25 December 2026 snapshot uses the [1Click token list](https://docs.near-intents.org/api-reference/oneclick/get-supported-tokens). Of 235 entries, 16 were marked deprecated. One native ZEC and 218 external listings remain across 39 networks. The two HyperCore USDC listings carry their token standards. Check the full identifier before requesting a quote. Prices are never taken from the directory.

209 external listings have local request templates in both directions. Dash, Litecoin, Miden, PRL and Quantus remain searchable with preview disabled pending suitable example addresses. Sample addresses come from public test vectors, token contracts and the [provider's chain examples](https://docs.near-intents.org/resources/chain-support). A template is not a promise that the provider accepts a pair, size or receiver. The provider's chain guide describes transparent Zcash support. An accepted dry quote to a unified address does not demonstrate a shielded payout.

To refresh the embedded data, compare the live token list with the snapshot by exact asset ID. Review added and removed IDs, duplicate names and changes to token standards or decimal precision. Each row contains the network code, display symbol, decimal precision and asset ID. Keep prices and timestamps out of these rows. The offline terminal test checks unique names and identifiers, round-trips the smallest unit, and constructs both directions for every enabled entry.

Request EXACT_INPUT with dry enabled, a 15-minute request deadline and 100 basis points of slippage. Only amounts are editable. The example shielded address comes from [Zcash test vectors](https://github.com/zcash/zcash-test-vectors/blob/master/test-vectors/json/unified_address.json). Other example addresses are public constants. Never fund any of them.

The pinned signing key and exact field selection follow [the official 1Click SDK](https://github.com/defuse-protocol/one-click-sdk-typescript) version 0.1.26 and [the signature specification](https://docs.near-intents.org/integration/distribution-channels/1click-api/verify-quote-signature). The Rust helper verifies the signed projection with ed25519-dalek. The desktop checks the projection against its own request, checks freshness and amount bounds, and uses integer asset units. Unexpected keys, deposit fields, tampering, invalid signatures, mismatched requests or old responses cannot produce a displayed price. Provider signing key changes require a reviewed update. The dry signature does not cover fee breakdowns or timing estimates. Do not infer them from the signed price.

The optional [partner JWT](https://docs.near-intents.org/integration/distribution-channels/1click-api/authentication) selects partner pricing. The normal request needs no credentials. A credential is sent in an X-API-Key header only to the fixed 1Click endpoint. It is not a wallet key. Do not embed shared partner secrets in a distributed app. Clearing a managed UI field is not a guarantee of memory erasure.

## Check a deposit

Open **Swap / Bridge**, expand **Track an existing 1Click deposit** and use the deposit address and memo from an existing provider receipt. The endpoint sees your IP and can associate your lookup with that route. The request can appear in the provider's logs. Never enter a wallet key or recovery phrase. The partner credential field is for quotes only.

Each request needs fresh consent. The panel checks the returned address, memo, Zcash route, known asset IDs and state. It labels the result as a provider report. The status endpoint is separate from the signed estimate, and a success or refund still needs confirmation in the receiving wallet. A failed or incomplete deposit is never a reason to pay again automatically. Changing the input removes the previous status. Collapsing the section or leaving the tab clears the fields.

### What a shielded payout can expose

An external swap can publish the Zcash receiver and gross withdrawal amount on another chain, even when the final Zcash note is shielded. Use a dedicated receiving address for swaps. Reusing the address for other payments can link them to the swap.

For an existing order, compare the provider's destination transaction ID with the receiving wallet's mined activity. Check the credited amount against the signed minimum and record any difference from the provider report. The provider's reported withdrawal fee can differ from the deduction implied by the gross withdrawal and wallet credit. A mismatch calls for reconciliation before another payment. The terminal does not create orders or read the wallet.

## Release checks

`python tools/check.py` uses an offline HTTP replay, the real Rust helper, a signed public fixture and hidden WPF surfaces. It checks cancellation, outage consent, conflicting or behind sources, local invoice policy, key isolation and quote rejection. The fixture contains a historical dry quote using an official test address. No live market, real account or API key is needed to reproduce the gate.

The network tab supports a mainnet node only for public RPC reads. It cannot discover notes, prove wallet balances or move funds. The [wallet](PAYMENTS.md) handles compact-block scans, rollback and recovery separately. A partner key does not enable spending.
