use std::{path::Path, time::Instant};
use zec_lab::Scanner;
use zec_regtest::journal::Journal;
fn main() {
    let path = std::env::var_os("ZEC_SCAN_FIXTURE").unwrap();
    let journal = Journal::open(Path::new(&path)).unwrap();
    let tx = journal.pending().unwrap().unwrap();
    let scanner = Scanner::for_lab();
    let mut times = [0; 151];
    let check = || {
        let amounts = scanner.scan(&tx).unwrap();
        assert_eq!(
            (amounts.payment, amounts.fee, amounts.change),
            (2_000_000, 2_000, 998_000)
        );
    };
    for _ in 0..10 {
        check()
    }
    let start = Instant::now();
    for ns in &mut times {
        let now = Instant::now();
        check();
        *ns = now.elapsed().as_nanos();
    }
    let elapsed = start.elapsed().as_secs_f64();
    times.sort_unstable();
    println!("{} {} {}", times[143], 151.0 / elapsed, times.len());
}
