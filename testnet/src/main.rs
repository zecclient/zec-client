use serde_json::json;
use std::{env, io::Read, path::PathBuf, time::Duration};
use zeroize::Zeroizing;

#[tokio::main(flavor = "current_thread")]
async fn main() {
    if env::args().skip(1).eq(["--version"]) {
        println!("zec-testnet {}", env!("CARGO_PKG_VERSION"));
        return;
    }
    if env::args_os().len() != 1 {
        std::process::exit(2)
    }
    let root = env::var_os("ZEC_TESTNET_HOME")
        .map(PathBuf::from)
        .or_else(|| {
            env::var_os("LOCALAPPDATA").map(|v| PathBuf::from(v).join("ZecClient").join("Testnet"))
        });
    const LIMIT: usize = 72 * 1024;
    let mut input = Zeroizing::new(Vec::with_capacity(LIMIT + 1));
    let response = match root {
        Some(path)
            if path.is_absolute()
                && std::io::stdin()
                    .take(LIMIT as u64 + 1)
                    .read_to_end(&mut input)
                    .is_ok()
                && input.len() <= LIMIT =>
        {
            tokio::time::timeout(Duration::from_secs(45), zec_testnet::execute(&path, &input))
                .await
                .unwrap_or(Err("request timed out"))
        }
        _ => Err("invalid request or profile location"),
    };
    println!(
        "{}",
        response.unwrap_or_else(|error| json!({"ok":false,"error":error}))
    );
}
