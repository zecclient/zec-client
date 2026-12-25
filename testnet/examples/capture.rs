use prost::Message;
use zec_testnet::source::{PUBLIC, Source};

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), &'static str> {
    let mut source = Source::connect(9067, Some(PUBLIC)).await?;
    let end = source.tip - 5;
    let start = end - 63;
    let before = source.tree(start - 1).await?;
    let after = source.tree(end).await?;
    let blocks = source.range(start, end).await?;
    eprintln!(
        "network {} tip {} birthday {} bytes {} metadata {:?} txs {} header {}",
        before.network,
        source.tip,
        start,
        blocks.iter().map(Message::encoded_len).sum::<usize>(),
        blocks[0].chain_metadata,
        blocks.iter().map(|b| b.vtx.len()).sum::<usize>(),
        blocks[0].header.len()
    );
    let data = serde_json::json!({"before":hex::encode(before.encode_to_vec()),"after":hex::encode(after.encode_to_vec()),"blocks":blocks.iter().map(|b|hex::encode(b.encode_to_vec())).collect::<Vec<_>>()});
    println!("{}", serde_json::to_string_pretty(&data).unwrap());
    Ok(())
}
