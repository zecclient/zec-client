use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    env,
    io::{BufRead, Read, Write},
    path::PathBuf,
    time::{Duration, Instant},
};
use zcash_protocol::consensus::Network;
use zec_testnet::{payment::Review, source::Result};
use zeroize::Zeroizing;

const LIMIT: usize = 72 * 1024;
fn message() -> Result<Zeroizing<Vec<u8>>> {
    let mut buf = Zeroizing::new(Vec::with_capacity(LIMIT + 1));
    std::io::stdin()
        .lock()
        .take(LIMIT as u64 + 1)
        .read_until(b'\n', &mut buf)
        .map_err(|_| "input unavailable")?;
    if buf.is_empty() || buf.len() > LIMIT {
        return Err("empty or oversized request");
    }
    Ok(buf)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Approval {
    op: String,
    review: Review,
    password: String,
}
fn confirm(review: &Review) -> Result<(Review, String)> {
    println!("{}", json!({"ok":true,"review":review}));
    std::io::stdout()
        .flush()
        .map_err(|_| "cannot display review")?;
    let started = Instant::now();
    let buf = message()?;
    let reply: Approval = serde_json::from_slice(&buf).map_err(|_| "approval cancelled")?;
    if reply.op != "approve" || started.elapsed() > Duration::from_secs(300) {
        return Err("approval cancelled or timed out");
    }
    Ok((reply.review, reply.password))
}

async fn run() -> Result<Value> {
    let args: Vec<_> = env::args().skip(1).collect();
    let (network, session) = match args
        .iter()
        .map(String::as_str)
        .collect::<Vec<_>>()
        .as_slice()
    {
        [] => (Network::TestNetwork, false),
        ["--session"] => (Network::TestNetwork, true),
        ["--mainnet"] => (Network::MainNetwork, false),
        ["--mainnet", "--session"] => (Network::MainNetwork, true),
        _ => return Err("invalid launch arguments"),
    };
    let (override_var, folder) = match network {
        Network::TestNetwork => ("ZEC_TESTNET_HOME", "Testnet"),
        Network::MainNetwork => ("ZEC_MAINNET_HOME", "Mainnet"),
    };
    let root = env::var_os(override_var)
        .map(PathBuf::from)
        .or_else(|| {
            env::var_os("LOCALAPPDATA").map(|v| PathBuf::from(v).join("ZecClient").join(folder))
        })
        .filter(|p| p.is_absolute())
        .ok_or("invalid profile location")?;
    let first = message()?;
    let approval = if session {
        Some(confirm as zec_testnet::Approval)
    } else {
        None
    };
    tokio::time::timeout(
        Duration::from_secs(if session { 360 } else { 45 }),
        zec_testnet::execute_on(&root, &first, network, approval),
    )
    .await
    .unwrap_or(Err("request timed out"))
}

#[tokio::main(flavor = "current_thread")]
async fn main() {
    if env::args().skip(1).eq(["--version"]) {
        println!("zec-wallet {}", env!("CARGO_PKG_VERSION"));
        return;
    }
    let response = run()
        .await
        .unwrap_or_else(|error| json!({"ok":false,"error":error}));
    println!("{response}");
}
