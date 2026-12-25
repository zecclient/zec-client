use std::time::Instant;
use zec_core::review::Amounts;
use zec_regtest::{Account, HEIGHT, bob_address};
fn main() {
    let account = Account::alice();
    let mut line = include_str!("../../fixtures/transfer.txt").split_whitespace();
    let uri = format!("zcash:{}?amount={}", bob_address(), line.next().unwrap());
    let [payment, fee, change] =
        std::array::from_fn(|_| line.next().unwrap().parse::<u64>().unwrap());
    let p = account.propose(&uri, fee).unwrap();
    let check = || {
        let r = account.review(std::hint::black_box(&p), HEIGHT).unwrap();
        assert_eq!(
            r.amounts,
            Amounts {
                payment,
                fee,
                change
            }
        );
        std::hint::black_box(r);
    };
    for _ in 0..10 {
        check()
    }
    let mut ns = [0; 151];
    let start = Instant::now();
    for x in &mut ns {
        let now = Instant::now();
        check();
        *x = now.elapsed().as_nanos();
    }
    let elapsed = start.elapsed().as_secs_f64();
    ns.sort_unstable();
    println!("{} {} {}", ns[143], 151.0 / elapsed, ns.len());
}
