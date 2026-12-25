//! Read one local, unsigned proposal and its trusted context on stdin.
//! Do not obtain the expected values from the party proposing the payment.
use serde::Deserialize;
use std::io::{self, Read};
use std::process::ExitCode;
use zec_client_sdk::{Expected, Intent, Network, Pczt, Refusal, Request, Review};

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

fn main() -> ExitCode {
    const LIMIT: usize = 512 * 1024;
    let mut data = Vec::new();
    if io::stdin()
        .lock()
        .take(LIMIT as u64 + 1)
        .read_to_end(&mut data)
        .is_err()
        || data.len() > LIMIT
    {
        eprintln!("Invalid input size");
        return ExitCode::from(2);
    }
    let Ok(input) = serde_json::from_slice(&data) else {
        eprintln!("Invalid input");
        return ExitCode::from(2);
    };
    match review(input) {
        Ok(result) => {
            println!(
                "{}",
                serde_json::json!({"payment":result.amount, "fee":result.fee, "change":result.change})
            );
            ExitCode::SUCCESS
        }
        Err(reason) => {
            eprintln!("{reason:?}");
            ExitCode::FAILURE
        }
    }
}
