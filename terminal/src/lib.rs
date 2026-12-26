//! Read-only tools for the terminal. No wallet storage, signing or network I/O.
use qrcode::{Color, QrCode};
use serde_json::{Value, json};
use zcash_address::ZcashAddress;
use zcash_keys::address::Address;
use zcash_protocol::consensus::NetworkType;

mod pump;
pub mod quote;

pub fn handle(buf: &[u8]) -> Option<Value> {
    if buf.len() > 32768 {
        return None;
    }
    let request: Value = serde_json::from_slice(buf).ok()?;
    match request.get("op")?.as_str()? {
        "pump" => pump::lookup(&request),
        "purchase" => {
            let original = request.get("address")?.as_str()?;
            let dest = purchase_receiver(original)?;
            let mut info = inspect(&dest)?;
            let (uri, matrix) = invoice(&dest, &info, request.get("zats")?.as_u64()?)?;
            info["receiver"] = json!(dest);
            info["uri"] = json!(uri);
            info["matrix"] = json!(matrix);
            Some(info)
        }
        "verify" => quote::verify(request.get("response")?),
        "order" => quote::verify_order(request.get("response")?),
        "external" => {
            let address = request.get("address")?.as_str()?;
            let network = request.get("network")?.as_str()?;
            if external_address(network, address) {
                Some(json!({ "network": network }))
            } else {
                None
            }
        }
        op @ ("inspect" | "invoice") => {
            let address = request.get("address")?.as_str()?;
            let mut info = inspect(address)?;
            if op == "invoice" {
                let amount = request.get("zats")?.as_u64()?;
                let (uri, matrix) = invoice(address, &info, amount)?;
                info["uri"] = json!(uri);
                info["matrix"] = json!(matrix);
            }
            Some(info)
        }
        _ => None,
    }
}

// Only accept explicit, external accounts for the supported transparent handoff.
// Shape and network checks do not establish ownership.
fn external_address(network: &str, address: &str) -> bool {
    match network {
        "zcash" => inspect(address)
            .is_some_and(|info| info["network"] == "mainnet" && info["kind"] == "Transparent"),
        "solana" if (32..=44).contains(&address.len()) => {
            let mut bytes = [0_u8; 32];
            bs58::decode(address).onto(&mut bytes) == Ok(32)
                && bytes != [0; 32]
                && bs58::encode(bytes).into_string() == address
        }
        _ => false,
    }
}

/// Select the original Orchard receiver without a transparent fallback.
/// Refuse extensions or expiry metadata we cannot preserve.
fn purchase_receiver(address: &str) -> Option<String> {
    use zcash_keys::address::UnifiedAddress;
    use zcash_protocol::consensus::Network::MainNetwork;
    if address.len() > 512 || !address.starts_with("u1") {
        return None;
    }
    let ua = UnifiedAddress::decode(&MainNetwork, address).ok()?;
    if ua.encode(&MainNetwork) != address
        || !ua.unknown().is_empty()
        || ua.expiry_height().is_some()
        || ua.expiry_time().is_some()
    {
        return None;
    }
    let result = UnifiedAddress::from_receivers(Some(*ua.orchard()?), None, None, None, None)?;
    Some(result.encode(&MainNetwork))
}

/// Decode every recognized receiver locally. A UA prefix alone is insufficient.
pub fn inspect(address: &str) -> Option<Value> {
    if address.len() > 1024 || !address.bytes().all(|b| b.is_ascii_alphanumeric()) {
        return None;
    }
    let parsed = ZcashAddress::try_from_encoded(address).ok()?;
    if parsed.encode() != address {
        return None;
    }
    let (network, dest) = parsed.convert::<(NetworkType, Address)>().ok()?;
    let (kind, transparent, sapling, orchard, unknown) = match dest {
        Address::Unified(ua) => (
            "Unified",
            ua.has_transparent(),
            ua.has_sapling(),
            ua.has_orchard(),
            !ua.unknown().is_empty(),
        ),
        Address::Sapling(_) => ("Sapling", false, true, false, false),
        Address::Transparent(_) => ("Transparent", true, false, false, false),
        Address::Tex(_) => ("TEX", true, false, false, false),
    };
    let network = match network {
        NetworkType::Main => "mainnet",
        NetworkType::Test => "testnet",
        NetworkType::Regtest => "regtest",
    };
    Some(
        json!({"network": network,"kind":kind,"transparent":transparent,
        "sapling":sapling,"orchard":orchard,"unknown":unknown,
        "canRequest":orchard && !transparent && !unknown}),
    )
}

fn invoice(address: &str, info: &Value, zats: u64) -> Option<(String, Vec<String>)> {
    if info["canRequest"] != true || !(1..=2_100_000_000_000_000).contains(&zats) {
        return None;
    }
    let amount = format!("{}.{:08}", zats / 100_000_000, zats % 100_000_000);
    let uri = format!(
        "zcash:{address}?amount={}",
        amount.trim_end_matches('0').trim_end_matches('.')
    );
    if zec_core::requested_amount(&uri) != Some(zats) {
        return None;
    }
    let qr = QrCode::new(uri.as_bytes()).ok()?;
    let n = qr.width();
    let rows = (0..n)
        .map(|y| {
            (0..n)
                .map(|x| if qr[(x, y)] == Color::Dark { '1' } else { '0' })
                .collect()
        })
        .collect();
    Some((uri, rows))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn external_networks_are_explicit() {
        let sample = bs58::encode([7_u8; 32]).into_string();
        assert!(external_address("solana", &sample));
        assert!(!external_address("zcash", &sample));
        assert!(!external_address("other", &sample));
        assert!(!external_address("solana", &"1".repeat(32)));
        assert!(!external_address("solana", &sample[1..]));
    }
    const UA: &str = "u1ddnjsdcpm36r6aq79n3s68shjweksnmwtdltrh046s8m6xcws9ygyawalxx8n6hg6vegk0wh8zjnafxgh6msppjsljvyt0ynece3lvm0";
    const MIXED: &str = "u1l8xunezsvhq8fgzfl7404m450nwnd76zshscn6nfys7vyz2ywyh4cc5daaq0c7q2su5lqfh23sp7fkf3kt27ve5948mzpfdvckzaect2jtte308mkwlycj2u0eac077wu70vqcetkxf";
    const PUBLIC: &str = "t1Hsc1LR8yKnbbe3twRp88p6vFfC5t7DLbs";
    #[test]
    fn checkout_is_orchard_only() {
        assert_eq!(purchase_receiver(UA).as_deref(), Some(UA));
        assert_eq!(purchase_receiver(MIXED), None);
        assert_eq!(purchase_receiver(PUBLIC), None);
        assert_eq!(purchase_receiver(&UA.to_uppercase()), None);
    }

    #[test]
    fn receiver_selection() {
        let details = inspect(UA).unwrap();
        assert_eq!(details["network"], "mainnet");
        assert_eq!(details["orchard"], true);
        assert_eq!(details["transparent"], false);
        for a in [MIXED, PUBLIC] {
            let meta = inspect(a).unwrap();
            assert_eq!(meta["transparent"], true);
            assert!(invoice(a, &meta, 100).is_none());
        }
        assert_eq!(inspect(MIXED).unwrap()["sapling"], true);
        for bad in [
            "u1",
            "bad",
            &format!("{UA}a"),
            &format!(" {UA}"),
            &"a".repeat(1025),
        ] {
            assert!(inspect(bad).is_none());
        }
    }
    #[test]
    fn request_roundtrip() {
        let details = inspect(UA).unwrap();
        for (zats, text) in [(1, "0.00000001"), (2_000_000, "0.02"), (100_000_000, "1")] {
            let (uri, qr) = invoice(UA, &details, zats).unwrap();
            assert_eq!(uri, format!("zcash:{UA}?amount={text}"));
            assert!(qr.len() > 21 && qr.iter().all(|r| r.len() == qr.len()));
        }
        assert!(invoice(UA, &details, 0).is_none());
        assert!(invoice(UA, &details, 2_100_000_000_000_001).is_none());
    }
    #[test]
    fn no_wallet_instructions() {
        for op in ["send", "approve", "export", "sign", "open", "request"] {
            assert!(handle(json!({"op":op}).to_string().as_bytes()).is_none());
        }
        assert!(handle(&[0; 32769]).is_none());
    }
}
