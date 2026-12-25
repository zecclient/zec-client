//! Measure the wallet's complete mainnet SDK call on an in-memory V7 proposal.
#[allow(dead_code)]
#[path = "../tests/support/blocks.rs"]
mod blocks;
#[path = "../tests/common/mod.rs"]
mod common;
use secrecy::SecretVec;
use std::{hint::black_box, time::Instant};
use zcash_protocol::consensus::Network;
use zec_testnet::ledger::Ledger;

fn main() {
    let (mut before, mut batch, mut end) = common::fixture();
    before.network = "main".into();
    end.network = "main".into();
    let a = tempfile::tempdir().unwrap();
    let b = tempfile::tempdir().unwrap();
    let mut payer = Ledger::initialize(a.path(), &SecretVec::new(vec![43; 32]), &before).unwrap();
    let mut payee = Ledger::initialize(b.path(), &SecretVec::new(vec![92; 32]), &before).unwrap();
    let address = payer.snapshot().unwrap().address;
    let dest = payee.snapshot().unwrap().address;
    blocks::fund(Network::MainNetwork, &address, &mut batch, &mut end);
    let tip = end.height as u32;
    payer.apply(&batch, end, tip, "offline", None).unwrap();
    let plan = payer.plan(&dest, 2_000_000).unwrap();
    let expected = plan.review().unwrap();
    assert_eq!(expected.network, "main");
    assert_eq!(
        (expected.amount, expected.fee, expected.change),
        (2_000_000, 2_000, 2_998_000)
    );
    let run = || assert_eq!(black_box(&plan).review().unwrap(), expected);
    for _ in 0..5 {
        run();
    }
    let mut samples = [0; 151];
    let start = Instant::now();
    for sample in &mut samples {
        let now = Instant::now();
        run();
        *sample = now.elapsed().as_nanos();
    }
    let elapsed = start.elapsed().as_secs_f64();
    samples.sort_unstable();
    println!(
        "{} {} {}",
        samples[143],
        samples.len() as f64 / elapsed,
        samples.len()
    );
}
