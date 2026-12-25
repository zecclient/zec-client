use zec_core::{regtest_address, requested_amount};
#[path = "../benches/support/mod.rs"]
mod timing;

fn main() {
    let addr = regtest_address([7; 43]);
    let cases: Vec<_> = include_str!("../../fixtures/requests.txt")
        .lines()
        .map(|line| {
            let (amount, expected) = line.split_once(' ').unwrap();
            (
                format!("zcash:{addr}?amount={amount}"),
                expected.parse::<u64>().ok(),
            )
        })
        .collect();
    timing::measure(1, cases.len(), || {
        for (uri, expected) in &cases {
            assert_eq!(requested_amount(std::hint::black_box(uri)), *expected);
        }
    });
}
