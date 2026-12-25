//! Print decisions from the same two-output policy used by the wallet and SDK.
//! Receiver 1 is the payee, 2 is our change address and 3 is unrelated.
use std::io::{self, Write};
use zec_core::review::{Intent, Output, Request};

fn main() -> io::Result<()> {
    const LIMIT: u64 = 2_100_000_000_000_000;
    let mut out = io::BufWriter::new(io::stdout().lock());
    for funds in [
        0_u64,
        1,
        2,
        2_001_999,
        2_002_000,
        2_002_001,
        3_000_000,
        LIMIT,
        LIMIT + 1,
        u64::MAX,
    ] {
        for amount in [0, 1, 2_000_000, LIMIT, u64::MAX] {
            for max_fee in [0, 1, 1999, 2000, u64::MAX] {
                for fee in [0, 1, 1999, 2000, 2001, u64::MAX] {
                    let request = Request {
                        payee: [1; 43],
                        amount,
                    };
                    let intent = Intent {
                        request,
                        funds,
                        own_change: [2; 43],
                        max_fee,
                    };
                    let change = funds.saturating_sub(amount).saturating_sub(fee);
                    for (p, x, q, y) in [
                        (1, amount, 2, change),
                        (2, change, 1, amount),
                        (3, amount, 2, change),
                        (1, amount, 3, change),
                        (1, amount, 1, change),
                        (1, amount ^ 1, 2, change),
                        (1, amount, 2, change ^ 1),
                    ] {
                        let outputs = [
                            Output {
                                receiver: [p; 43],
                                value: x,
                            },
                            Output {
                                receiver: [q; 43],
                                value: y,
                            },
                        ];
                        let accepted = intent.check(fee, &outputs).is_ok() as u8;
                        writeln!(
                            out,
                            "{funds} {amount} {max_fee} {fee} {p} {x} {q} {y} {accepted}"
                        )?;
                    }
                }
            }
        }
    }
    out.flush()
}
