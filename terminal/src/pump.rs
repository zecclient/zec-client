//! Offline public address lookup for Pump bonding curves. No wallet or RPC access.
use ed25519_dalek::VerifyingKey;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};

const PROGRAM: &str = "6EF8rrecthR5Dkzon8Nwu78hRvfCKubJ14M5uBEwF6P";

fn key(s: &str) -> Option<[u8; 32]> {
    let mut bytes = [0; 32];
    ((32..=44).contains(&s.len())
        && bs58::decode(s).onto(&mut bytes) == Ok(32)
        && bytes != [0; 32]
        && bs58::encode(bytes).into_string() == s)
        .then_some(bytes)
}

fn address(mint: [u8; 32], program: [u8; 32]) -> Option<String> {
    // Solana find_program_address, with the two fixed seeds from the Pump IDL.
    let prefix = Sha256::new()
        .chain_update(b"bonding-curve")
        .chain_update(mint);
    for bump in (0u8..=255).rev() {
        let bytes = prefix
            .clone()
            .chain_update([bump])
            .chain_update(program)
            .chain_update(b"ProgramDerivedAddress")
            .finalize();
        if VerifyingKey::from_bytes(&bytes.into()).is_err() {
            return Some(bs58::encode(bytes).into_string());
        }
    }
    None
}

pub(super) fn lookup(request: &Value) -> Option<Value> {
    let program = key(PROGRAM)?;
    let mints = request.get("mints")?.as_array()?;
    if !(1..=40).contains(&mints.len()) {
        return None;
    }
    let curves = mints
        .iter()
        .map(|s| address(key(s.as_str()?)?, program))
        .collect::<Option<Vec<_>>>()?;
    Some(json!({ "curves": curves, "program": PROGRAM }))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matches_solana_sdk() {
        // Synthetic mint bytes. The SDK chooses bumps 252, 254 and 255 respectively.
        let mints = [1, 2, 4].map(|i| bs58::encode([i; 32]).into_string());
        let result = lookup(&json!({"mints":mints})).unwrap();
        assert_eq!(
            result["curves"],
            json!([
                "3KbZjpZ3okKkZjb46JDyix1GH1rKFqxb459cS67dpDhk",
                "FwHaSwFC4ShtCssjqvjDv4pt21q3drBESWoE9jwRFEi4",
                "FsdqixRd6rYXh3k2KCoxACMFT8roTaandcpu1NMG83bT"
            ])
        );
        let mint = &mints[0];
        for invalid in [
            json!([]),
            json!([mint, "0"]),
            json!(["1".repeat(32)]),
            json!(vec![mint; 41]),
        ] {
            assert!(lookup(&json!({"mints": invalid})).is_none());
        }
    }
}
