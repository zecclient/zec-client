//! NEAR 1Click dry quote projection, pinned to one-click-sdk-typescript 0.1.26.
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
    let req = response.get("quoteRequest")?;
    let q = response.get("quote")?;
    if req["dry"] != true
        || req["swapType"] != "EXACT_INPUT"
        || req["depositMode"] != "SIMPLE"
        || req["quoteWaitingTimeMs"] != 0
        || !req["appFees"].as_array()?.is_empty()
        || q.get("depositAddress").is_some()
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
    let bytes = serde_json::to_vec(&fields).ok()?;
    let message = bs58::encode(Sha256::digest(bytes)).into_string();
    let key =
        VerifyingKey::from_bytes(&bs58::decode(MANAGER).into_vec().ok()?.try_into().ok()?).ok()?;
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
