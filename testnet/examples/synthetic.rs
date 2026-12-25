//! Produce synthetic compact blocks for the offline process test. No source or profile access.
#[path = "../tests/support/blocks.rs"]
mod blocks;
#[path = "../tests/common/mod.rs"]
mod common;

use prost::Message;
use serde_json::json;
use std::io::{self, BufRead};
use zcash_client_backend::proto::service::RawTransaction;
use zcash_primitives::transaction::Transaction;
use zcash_protocol::consensus::{BranchId, Network};
use zec_testnet::batch::Batch;

fn main() {
    let mut lines = io::stdin().lock().lines();
    let net = Network::MainNetwork;
    let address = lines.next().unwrap().unwrap();
    let (_, original, mut end) = common::fixture();
    end.network = "main".into();
    let mut batch = Batch(vec![blocks::child(
        original.0.last().unwrap(),
        &mut end,
        99,
    )]);
    blocks::fund(net, &address, &mut batch, &mut end);
    if let Some(line) = lines.next() {
        let bytes = hex::decode(line.unwrap()).unwrap();
        let raw = RawTransaction::decode(bytes.as_slice()).unwrap();
        assert_eq!(raw.height, 0);
        let tx = Transaction::read(raw.data.as_slice(), BranchId::Nu8).unwrap();
        tx.check_v7_contextual_rules(&net, (end.height as u32 + 1).into())
            .unwrap();
        assert_eq!(tx.fee_amount().unwrap().into_u64(), 2000);
        (batch, end) = blocks::mine(&batch, &end, &tx);
    }
    let blocks: Vec<_> = batch
        .0
        .iter()
        .map(|b| hex::encode(b.encode_to_vec()))
        .collect();
    println!(
        "{}",
        json!({
            "height": end.height, "end": hex::encode(end.encode_to_vec()), "blocks": blocks
        })
    );
}
