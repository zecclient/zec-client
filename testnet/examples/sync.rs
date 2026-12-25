#[path = "../tests/common/mod.rs"]
mod common;
use secrecy::SecretVec;
use std::time::Instant;
use zec_testnet::ledger::Ledger;

fn main() {
    let folder = tempfile::tempdir().unwrap();
    let (origin, batch, end) = common::fixture();
    let mut ledger =
        Ledger::initialize(folder.path(), &SecretVec::new(vec![17; 32]), &origin).unwrap();
    let tip = end.height as u32;
    ledger
        .apply(&batch, end.clone(), tip, "offline", None)
        .unwrap();
    let mut run = || {
        ledger
            .apply(&batch, end.clone(), tip, "offline", Some(&origin))
            .unwrap();
        let data = ledger.snapshot().unwrap();
        assert_eq!((data.scanned, data.total), (Some(tip), 0));
    };
    for _ in 0..3 {
        run()
    }
    let mut times = [0; 31];
    let start = Instant::now();
    for ns in &mut times {
        let now = Instant::now();
        run();
        *ns = now.elapsed().as_nanos();
    }
    let elapsed = start.elapsed().as_secs_f64();
    times.sort_unstable();
    println!(
        "{} {} {}",
        times[29],
        times.len() as f64 / elapsed,
        times.len()
    );
}
