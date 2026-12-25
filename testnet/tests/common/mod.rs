use prost::Message;
use zcash_client_backend::proto::{compact_formats::CompactBlock, service::TreeState};
use zec_testnet::batch::Batch;
pub fn fixture() -> (TreeState, Batch, TreeState) {
    let f: serde_json::Value =
        serde_json::from_str(include_str!("../../../fixtures/testnet.json")).unwrap();
    let bytes = |v: &serde_json::Value| hex::decode(v.as_str().unwrap()).unwrap();
    let origin = TreeState::decode(bytes(&f["before"]).as_slice()).unwrap();
    let end = TreeState::decode(bytes(&f["after"]).as_slice()).unwrap();
    let blocks = f["blocks"]
        .as_array()
        .unwrap()
        .iter()
        .map(|b| CompactBlock::decode(bytes(b).as_slice()).unwrap())
        .collect();
    (origin, Batch(blocks), end)
}
