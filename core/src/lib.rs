//! Local Zcash payment tools. All beta operations use regtest.
pub mod review;

use zcash_address::unified::{Address, Encoding, Receiver, Revision, Uitem};
use zcash_protocol::consensus::NetworkType;
use zip321::TransactionRequest;

/// Encode the single supported receiver layout on the private test network.
pub fn regtest_address(receiver: [u8; 43]) -> String {
    Address::try_from_items(Revision::R0, vec![Uitem::Data(Receiver::Orchard(receiver))])
        .expect("a single Orchard receiver is a valid R0 layout")
        .encode(&NetworkType::Regtest)
}

/// Only a canonical, single-payment request with an explicit positive amount.
/// A caller still needs to validate the receiver and authorize the payment.
pub fn requested_amount(uri: &str) -> Option<u64> {
    if uri.len() > 512 {
        return None;
    }
    let (addr, amount) = uri.strip_prefix("zcash:")?.split_once("?amount=")?;
    if addr.is_empty()
        || !addr.bytes().all(|b| b.is_ascii_alphanumeric())
        || !amount.bytes().all(|b| b.is_ascii_digit() || b == b'.')
    {
        return None;
    }
    let req = TransactionRequest::from_uri(uri).ok()?;
    let zats = req.payments().get(&0)?.amount()?.into_u64();
    (zats > 0 && req.payments().len() == 1).then_some(zats)
}

#[cfg(test)]
mod tests {
    use super::*;
    use zcash_address::unified::Container;

    #[test]
    fn regtest_encoding_roundtrips() {
        let (net, rev, parsed) = Address::decode(&regtest_address([7; 43])).unwrap();
        assert_eq!(net, NetworkType::Regtest);
        assert_eq!(rev, Revision::R0);
        assert_eq!(parsed.items(), [Receiver::Orchard([7; 43])]);
    }

    #[test]
    fn uri_cases() {
        let addr = regtest_address([7; 43]);
        for line in include_str!("../../fixtures/requests.txt").lines() {
            let (amount, expected) = line.split_once(' ').unwrap();
            let uri = format!("zcash:{addr}?amount={amount}");
            assert_eq!(requested_amount(&uri), expected.parse().ok(), "{amount}");
        }
        for bad in ["", "zcash:bad?amount=1", "zec:garbage", &"x".repeat(513)] {
            assert_eq!(requested_amount(bad), None);
        }
    }
}
