//! NEAR 1Click quote verification, pinned to one-click-sdk-typescript 0.1.26.
//! Only return fields authenticated by the provider. A verified quote is not settlement.
use ed25519_dalek::{Signature, VerifyingKey};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;

const MANAGER: &str = "reYaWhvwu8Jzo3WUM3zhn6VrhuMEF4eADL17qtRVifc";
const REQUEST: [&str; 12] = [
    "dry",
    "swapType",
    "slippageTolerance",
    "originAsset",
    "depositType",
    "destinationAsset",
    "amount",
    "refundTo",
    "refundType",
    "recipient",
    "recipientType",
    "deadline",
];
const QUOTE: [&str; 8] = [
    "amountIn",
    "amountInFormatted",
    "amountInUsd",
    "minAmountIn",
    "amountOut",
    "amountOutFormatted",
    "amountOutUsd",
    "minAmountOut",
];

pub fn verify(response: &Value) -> Option<Value> {
    authenticated(response, true)
}

pub fn verify_order(response: &Value) -> Option<Value> {
    authenticated(response, false)
}

fn authenticated(response: &Value, dry: bool) -> Option<Value> {
    let key =
        VerifyingKey::from_bytes(&bs58::decode(MANAGER).into_vec().ok()?.try_into().ok()?).ok()?;
    validate(response, dry, &key)
}

fn validate(response: &Value, dry: bool, key: &VerifyingKey) -> Option<Value> {
    let req = response.get("quoteRequest")?;
    let q = response.get("quote")?;
    if req["dry"] != dry
        || req["swapType"] != "EXACT_INPUT"
        || req["depositMode"] != "SIMPLE"
        || req["quoteWaitingTimeMs"] != 0
        || !req["appFees"].as_array()?.is_empty()
        || (dry && q.get("depositAddress").is_some())
        || q.get("depositMemo").is_some()
        || [
            "referral",
            "virtualChainRecipient",
            "virtualChainRefundRecipient",
            "customRecipientMsg",
        ]
        .iter()
        .any(|k| req.get(k).is_some())
    {
        return None;
    }
    let mut fields = BTreeMap::new();
    for (source, names) in [
        (req, REQUEST.as_slice()),
        (q, QUOTE.as_slice()),
        (response, &["timestamp"][..]),
    ] {
        for &k in names {
            let v = source.get(k)?;
            if k == "slippageTolerance" {
                v.as_u64()?;
            } else if k != "dry" && !v.as_str()?.is_ascii() {
                return None;
            }
            fields.insert(k, v);
        }
    }
    if !dry {
        // The provider signs a merged object. Reject a deadline collision,
        // and never interpret the unsigned envelope as a payment instruction.
        if req["deadline"] != q["deadline"] || q["depositAddress"].as_str()?.is_empty() {
            return None;
        }
        for k in [
            "depositAddress",
            "timeWhenInactive",
            "refundFee",
            "withdrawFee",
        ] {
            if let Some(v) = q.get(k) {
                let text = v.as_str()?;
                if text.is_empty() || !text.is_ascii() {
                    return None;
                }
                fields.insert(k, v);
            }
        }
        if let Some(v) = q.get("timeEstimate")
            && v.as_u64()? != 0
        {
            fields.insert("timeEstimate", v);
        }
    }
    let bytes = serde_json::to_vec(&fields).ok()?;
    let message = bs58::encode(Sha256::digest(bytes)).into_string();
    let sig = response
        .get("signature")?
        .as_str()?
        .strip_prefix("ed25519:")?;
    if sig.len() > 88 {
        return None;
    }
    let signature = Signature::from_slice(&bs58::decode(sig).into_vec().ok()?).ok()?;
    key.verify_strict(message.as_bytes(), &signature).ok()?;
    serde_json::to_value(fields).ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn live_and_preview_terms_are_disjoint() {
        use ed25519_dalek::{Signer, SigningKey};
        let fixture: Value = serde_json::from_str(include_str!("../../fixtures/dry.json")).unwrap();
        assert!(verify_order(&fixture).is_none());
        let mut response = fixture.clone();
        response["quoteRequest"]["dry"] = json!(false);
        let q = &mut response["quote"];
        q["depositAddress"] = json!("example");
        q["deadline"] = fixture["quoteRequest"]["deadline"].clone();
        q["timeWhenInactive"] = q["deadline"].clone();
        q["timeEstimate"] = json!(60);
        q["withdrawFee"] = json!("123");
        q["refundFee"] = json!("456");
        let mut terms = verify(&fixture).unwrap();
        terms["dry"] = json!(false);
        for name in [
            "depositAddress",
            "timeWhenInactive",
            "timeEstimate",
            "withdrawFee",
            "refundFee",
        ] {
            terms[name] = response["quote"][name].clone();
        }
        let key = SigningKey::from_bytes(&[5; 32]);
        let canonical = serde_json::to_vec(&terms).unwrap();
        let message = bs58::encode(Sha256::digest(canonical)).into_string();
        let signature = bs58::encode(key.sign(message.as_bytes()).to_bytes()).into_string();
        response["signature"] = json!(format!("ed25519:{signature}"));
        assert!(verify_order(&response).is_none());
        let check = |item: &Value| validate(item, false, &key.verifying_key());
        assert_eq!(check(&response), Some(terms));
        for field in [
            "depositAddress",
            "deadline",
            "timeWhenInactive",
            "timeEstimate",
            "withdrawFee",
            "refundFee",
            "depositMemo",
        ] {
            let mut other = response.clone();
            other["quote"][field] = json!("changed");
            assert!(check(&other).is_none(), "{field}");
        }
    }

    #[test]
    fn signed_dry_run() {
        let r: Value = serde_json::from_str(include_str!("../../fixtures/dry.json")).unwrap();
        let signed = verify(&r).unwrap();
        assert_eq!(signed["amountOut"], r["quote"]["amountOut"]);
        assert!(signed.get("timeEstimate").is_none() && signed.get("refundFee").is_none());
        for path in [
            "/signature",
            "/timestamp",
            "/quote/amountOut",
            "/quote/minAmountOut",
            "/quoteRequest/dry",
            "/quoteRequest/originAsset",
            "/quoteRequest/deadline",
            "/quoteRequest/refundTo",
            "/quoteRequest/recipient",
        ] {
            let mut changed = r.clone();
            *changed.pointer_mut(path).unwrap() = Value::from("tampered");
            assert!(verify(&changed).is_none(), "{path}");
        }
        let mut extra = r;
        extra["quote"]["depositAddress"] = Value::from("do-not-pay");
        assert!(verify(&extra).is_none());
    }
}
