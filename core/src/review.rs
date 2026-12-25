//! Exact integer policy for a single shielded payment with positive change.
use crate::{regtest_address, requested_amount};
use zcash_address::unified::{Address, Container, Encoding, Receiver, Revision};
use zcash_protocol::{consensus::NetworkType, value::Zatoshis};

pub type ReceiverBytes = [u8; 43];

#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub enum Refusal {
    Request,
    Network,
    Receiver,
    Amount,
    Fee,
    Funding,
    Change,
    ExtraEffect,
    Expired,
    InvalidProposal,
    WrongInput,
    Unavailable,
    Changed,
}

#[derive(Clone, Copy)]
pub struct Request {
    pub payee: ReceiverBytes,
    pub amount: u64,
}

impl Request {
    pub fn parse(uri: &str) -> Result<Self, Refusal> {
        let amount = requested_amount(uri).ok_or(Refusal::Request)?;
        let (encoded, _) = uri[6..].split_once('?').ok_or(Refusal::Request)?;
        let (network, revision, ua) = Address::decode(encoded).map_err(|_| Refusal::Receiver)?;
        if network != NetworkType::Regtest {
            return Err(Refusal::Network);
        }
        let items = ua.items();
        let [Receiver::Orchard(payee)] = items.as_slice() else {
            return Err(Refusal::Receiver);
        };
        let payee = *payee;
        if revision != Revision::R0 || regtest_address(payee) != encoded {
            return Err(Refusal::Receiver);
        }
        Ok(Self { payee, amount })
    }
}

#[derive(Clone, Copy)]
pub struct Intent {
    pub request: Request,
    pub funds: u64,
    pub own_change: ReceiverBytes,
    pub max_fee: u64,
}

#[derive(Clone, Copy)]
pub struct Output {
    pub receiver: ReceiverBytes,
    pub value: u64,
}

#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub struct Amounts {
    pub payment: u64,
    pub fee: u64,
    pub change: u64,
}

impl Intent {
    pub fn amounts(&self, fee: u64) -> Result<Amounts, Refusal> {
        if self.request.payee == self.own_change {
            return Err(Refusal::Receiver);
        }
        if self.request.amount == 0 {
            return Err(Refusal::Amount);
        }
        if fee == 0 || fee > self.max_fee {
            return Err(Refusal::Fee);
        }
        Zatoshis::from_u64(self.funds).map_err(|_| Refusal::Funding)?;
        let change = self
            .funds
            .checked_sub(self.request.amount)
            .and_then(|n| n.checked_sub(fee))
            .filter(|&n| n > 0)
            .ok_or(Refusal::Funding)?;
        Ok(Amounts {
            payment: self.request.amount,
            fee,
            change,
        })
    }

    /// Both outputs must already have been identified as shielded by the decoder.
    pub fn check(&self, fee: u64, outputs: &[Output]) -> Result<Amounts, Refusal> {
        let expected = self.amounts(fee)?;
        let [a, b] = outputs else {
            return Err(Refusal::ExtraEffect);
        };
        let (pay, change) = if a.receiver == self.request.payee {
            (a, b)
        } else {
            (b, a)
        };
        if pay.receiver != self.request.payee {
            return Err(Refusal::Receiver);
        }
        if pay.value != expected.payment {
            return Err(Refusal::Amount);
        }
        if change.receiver != self.own_change || change.value != expected.change {
            return Err(Refusal::Change);
        }
        Ok(expected)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use zcash_address::unified::Uitem;

    #[test]
    fn rejects_wrong_network_and_transparent_or_ambiguous_receivers() {
        let ua =
            Address::try_from_items(Revision::R0, vec![Uitem::Data(Receiver::Orchard([5; 43]))])
                .unwrap();
        let mixed = Address::try_from_items(
            Revision::R0,
            vec![
                Uitem::Data(Receiver::Orchard([5; 43])),
                Uitem::Data(Receiver::P2pkh([2; 20])),
            ],
        )
        .unwrap();
        for addr in [
            ua.encode(&NetworkType::Main),
            ua.encode(&NetworkType::Test),
            mixed.encode(&NetworkType::Regtest),
            "t1aInvalid".into(),
        ] {
            assert!(Request::parse(&format!("zcash:{addr}?amount=0.02")).is_err());
        }
    }

    #[test]
    fn reject_missing_or_extra_outputs() {
        let i = Intent {
            request: Request {
                payee: [1; 43],
                amount: 5,
            },
            funds: 10,
            own_change: [2; 43],
            max_fee: 1,
        };
        let to = Output {
            receiver: [1; 43],
            value: 5,
        };
        let change = Output {
            receiver: [2; 43],
            value: 4,
        };
        assert_eq!(i.check(1, &[to]), Err(Refusal::ExtraEffect));
        assert_eq!(i.check(1, &[to, change, to]), Err(Refusal::ExtraEffect));
    }

    #[test]
    fn overflow_and_aliases() {
        let mut i = Intent {
            request: Request {
                payee: [1; 43],
                amount: u64::MAX,
            },
            funds: 3_000_000,
            own_change: [2; 43],
            max_fee: u64::MAX,
        };
        assert_eq!(i.amounts(1), Err(Refusal::Funding));
        i.request.amount = 1;
        assert_eq!(i.amounts(u64::MAX), Err(Refusal::Funding));
        i.own_change = i.request.payee;
        assert_eq!(i.amounts(1), Err(Refusal::Receiver));
    }
}
