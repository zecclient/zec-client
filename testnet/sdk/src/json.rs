//! Bounded input for an unsigned proposal and independent review context.
use crate::{Expected, Intent, Network, Pczt, Refusal, Request, Review};
use serde::Deserialize;
use std::io::Read;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Input {
    network: String,
    target: u32,
    recipient: String,
    payee: String,
    amount: u64,
    change_receiver: String,
    funds: u64,
    max_fee: u64,
    fee: u64,
    anchor: [u8; 32],
    nullifiers: Vec<[u8; 32]>,
    pczt: String,
}

fn review(input: Input) -> Result<Review, Refusal> {
    let network = match input.network.as_str() {
        "main" => Network::MainNetwork,
        "test" => Network::TestNetwork,
        _ => return Err(Refusal::Network),
    };
    let mut payee = [0; 43];
    let mut own_change = [0; 43];
    hex::decode_to_slice(input.payee, &mut payee).map_err(|_| Refusal::Receiver)?;
    hex::decode_to_slice(input.change_receiver, &mut own_change).map_err(|_| Refusal::Change)?;
    let bytes = hex::decode(input.pczt).map_err(|_| Refusal::InvalidProposal)?;
    let proposal = Pczt::parse(&bytes).map_err(|_| Refusal::InvalidProposal)?;
    let trusted = Expected {
        network,
        target: input.target,
        recipient: &input.recipient,
        intent: Intent {
            request: Request {
                payee,
                amount: input.amount,
            },
            funds: input.funds,
            own_change,
            max_fee: input.max_fee,
        },
        fee: input.fee,
        anchor: input.anchor,
        nullifiers: &input.nullifiers,
    };
    trusted.review(&proposal)
}

#[derive(Debug, PartialEq, Eq)]
pub enum Error {
    Size,
    Input,
    Refused(Refusal),
}

/// Read exactly one review request. Parser diagnostics never echo private input.
pub fn read(reader: impl Read) -> Result<Review, Error> {
    const LIMIT: usize = 512 * 1024;
    let mut data = Vec::new();
    reader
        .take(LIMIT as u64 + 1)
        .read_to_end(&mut data)
        .map_err(|_| Error::Input)?;
    if data.len() > LIMIT {
        return Err(Error::Size);
    }
    let input = serde_json::from_slice(&data).map_err(|_| Error::Input)?;
    review(input).map_err(Error::Refused)
}
