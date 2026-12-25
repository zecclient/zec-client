# Terminal contracts

The shielded wallet, offline lab and read-only terminal run in separate Windows processes. They share UI resources. Only the lab starts `zec-lab.exe`. The terminal starts `zec-inspect.exe` with an empty environment except SystemRoot and a single JSON request on stdin. The helper has no storage, wallet, signing or network calls. Process separation prevents accidental sharing through app state. Other software running as this Windows user may still access wallet files.

## Data sources

| Action | Destination | Disclosure |
| --- | --- | --- |
| Read local node | HTTP on 127.0.0.1 at the chosen port | getblockchaininfo, optional getblockhash and optional Basic cookie |
| Allow once | [ZecBlock](https://zecblock.com/docs.md) over HTTPS | Mainnet data and the previous checkpoint height when advancing |
| Look up a block | Last named data source | Height, used for getblock or a public block request |
| Market interval | Coinbase Exchange | ZEC-USD stats and selected candle interval |
| Signed estimate | [NEAR 1Click](https://docs.near-intents.org/api-reference/oneclick/request-a-swap-quote) | Pair, amount, illustrative addresses, deadline, tolerance, optional partner JWT |
| Address or invoice | Local process only | No remote data |

There is no feed or retry worker. Requests are bounded and cancellable. The client bypasses proxies and follows no redirects. Successful snapshots stay in the process until refreshed or closed. Snapshots are not consensus verification or wallet synchronization. A server can report inaccurate data. Loopback authentication is for a trusted local service only. Never expose that RPC port publicly.

## Payment requests

After checking the unified address locally, the terminal shows ZEC for mainnet, TAZ for testnet or synthetic ZEC for regtest. The ZIP 321 link and QR code use the same decimal amount without a currency symbol. Check the network and amount before sharing. Editing the address or amount clears the request and its unit.

## Quote checks

Request EXACT_INPUT with dry enabled, a 15-minute request deadline and 100 basis points of slippage. Only amounts are editable. The example shielded address comes from [Zcash test vectors](https://github.com/zcash/zcash-test-vectors/blob/master/test-vectors/json/unified_address.json). Other example addresses are public constants. Never fund any of them.

The pinned signing key and exact field selection follow [the official 1Click SDK](https://github.com/defuse-protocol/one-click-sdk-typescript) version 0.1.26 and [the signature specification](https://docs.near-intents.org/integration/distribution-channels/1click-api/verify-quote-signature). The Rust helper verifies the signed projection with ed25519-dalek. The desktop checks the projection against its own request, checks freshness and amount bounds, and uses integer asset units. Unexpected keys, deposit fields, tampering, invalid signatures, mismatched requests or old responses cannot produce a displayed price. Provider signing key changes require a reviewed update. The dry signature does not cover fee breakdowns or timing estimates. Do not infer them from the signed price.

The optional [partner JWT](https://docs.near-intents.org/integration/distribution-channels/1click-api/authentication) selects partner pricing. The normal request needs no credentials. A credential is sent in an X-API-Key header only to the fixed 1Click endpoint. It is not a wallet key. Do not embed shared partner secrets in a distributed app. Clearing a managed UI field is not a guarantee of memory erasure.

## Release checks

`python tools/check.py` uses an offline HTTP replay, the real Rust helper, a signed public fixture and hidden WPF surfaces. It checks cancellation, outage consent, conflicting or behind sources, local invoice policy, key isolation and quote rejection. The fixture contains a historical dry quote using an official test address. No live market, real account or API key is needed to reproduce the gate.

The network tab supports a mainnet node only for public RPC reads. It cannot discover notes, prove wallet balances or move funds. The [wallet](PAYMENTS.md) handles compact-block scans, rollback and recovery separately. A partner key does not enable spending.
