//! One bounded request over stdin. Never loads the lab or a wallet.
use std::io::{self, Read};

fn main() {
    let mut buf = Vec::new();
    let answer = io::stdin()
        .take(32769)
        .read_to_end(&mut buf)
        .ok()
        .filter(|&n| n <= 32768)
        .and_then(|_| zec_inspect::handle(&buf));
    println!(
        "{}",
        answer.unwrap_or_else(|| serde_json::json!({"error":"rejected"}))
    );
}
