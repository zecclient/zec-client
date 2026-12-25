use zec_core::review::{Intent, Output, Request};
#[path = "../benches/support/mod.rs"]
mod timing;

fn main() {
    let cases: Vec<_> = include_str!("../../fixtures/payments.txt")
        .lines()
        .map(|line| {
            let [funds, amount, max_fee, fee, r1, v1, r2, v2, approved]: [u64; 9] = line
                .split_whitespace()
                .map(|v| v.parse().unwrap())
                .collect::<Vec<_>>()
                .try_into()
                .unwrap();
            let intent = Intent {
                request: Request {
                    payee: [1; 43],
                    amount,
                },
                funds,
                own_change: [2; 43],
                max_fee,
            };
            let outputs = [
                Output {
                    receiver: [r1 as u8; 43],
                    value: v1,
                },
                Output {
                    receiver: [r2 as u8; 43],
                    value: v2,
                },
            ];
            let result = intent.check(fee, &outputs);
            assert_eq!(result.is_ok(), approved == 1);
            (intent, fee, outputs, result)
        })
        .collect();
    timing::measure(150, cases.len(), || {
        for (intent, fee, outputs, expected) in &cases {
            assert_eq!(std::hint::black_box(intent).check(*fee, outputs), *expected)
        }
    });
}
