use crate::source::{MAX_BATCH, Result};
use orchard::tree::MerkleHashOrchard;
use zcash_client_backend::{
    data_api::chain::{BlockSource, ChainState, error::Error},
    proto::{compact_formats::CompactBlock, service::TreeState},
};
use zcash_protocol::consensus::{BlockHeight, Network, NetworkUpgrade, Parameters};

const INVALID: &str = "invalid compact block";
const TREE: &str = "inconsistent shielded trees";

pub fn state(tree: &TreeState) -> Result<ChainState> {
    state_on(tree, Network::TestNetwork)
}
pub fn state_on(tree: &TreeState, network: Network) -> Result<ChainState> {
    if tree.network != crate::source::chain(network)
        || tree.height >= u64::from(u32::MAX)
        || tree.height
            < u64::from(u32::from(
                network.activation_height(NetworkUpgrade::Nu8).unwrap(),
            ))
        || tree.sapling_tree.is_empty()
        || tree.orchard_tree.is_empty()
        || tree.ironwood_tree.is_empty()
    {
        return Err("invalid network checkpoint");
    }
    tree.to_chain_state().map_err(|_| "invalid shielded tree")
}

pub struct Batch(pub Vec<CompactBlock>);
impl Batch {
    pub fn verify(&self, prior: &ChainState, end: &ChainState) -> Result<()> {
        let count = self.0.len();
        let start = u32::from(prior.block_height());
        if count == 0
            || count > MAX_BATCH as usize
            || start.checked_add(count as u32) != Some(end.block_height().into())
        {
            return Err("invalid range");
        }
        let mut prev = prior.block_hash();
        let mut sapling = prior.final_sapling_tree().clone();
        let mut orchard = prior.final_orchard_tree().clone();
        let mut ironwood = prior.final_ironwood_tree().clone();
        for (i, b) in self.0.iter().enumerate() {
            if b.height != u64::from(start) + i as u64 + 1
                || b.prev_hash != prev.0
                || b.hash.len() != 32
                || !b.header.is_empty()
                    && (b.header().is_none() || b.hash().0 != b.hash[..] || b.prev_hash() != prev)
            {
                return Err("chain discontinuity");
            }
            prev = b.hash();
            let mut last = None;
            for tx in &b.vtx {
                if tx.txid.len() != 32
                    || last.is_some_and(|n| n >= tx.index)
                    || tx.index > u64::from(u16::MAX)
                    || tx.spends.iter().any(|s| s.nf.len() != 32)
                {
                    return Err(INVALID);
                }
                last = Some(tx.index);
                for output in &tx.outputs {
                    if output.ciphertext.len() != 52
                        || output.ephemeral_key.len() != 32
                        || !sapling
                            .append(sapling::Node::from_cmu(&output.cmu().map_err(|_| INVALID)?))
                    {
                        return Err(INVALID);
                    }
                }
                for (actions, frontier) in [
                    (&tx.actions, &mut orchard),
                    (&tx.ironwood_actions, &mut ironwood),
                ] {
                    for action in actions {
                        if action.ciphertext.len() != 52
                            || action.ephemeral_key.len() != 32
                            || action.nf().is_err()
                            || !frontier.append(MerkleHashOrchard::from_cmx(
                                &action.cmx().map_err(|_| INVALID)?,
                            ))
                        {
                            return Err(INVALID);
                        }
                    }
                }
            }
            let meta = b.chain_metadata.ok_or(TREE)?;
            if u64::from(meta.sapling_commitment_tree_size) != sapling.tree_size()
                || u64::from(meta.orchard_commitment_tree_size) != orchard.tree_size()
                || u64::from(meta.ironwood_commitment_tree_size) != ironwood.tree_size()
            {
                return Err(TREE);
            }
        }
        if prev != end.block_hash()
            || &sapling != end.final_sapling_tree()
            || &orchard != end.final_orchard_tree()
            || &ironwood != end.final_ironwood_tree()
        {
            return Err(TREE);
        }
        Ok(())
    }
}

impl BlockSource for Batch {
    type Error = std::io::Error;
    fn with_blocks<F, W>(
        &self,
        from: Option<BlockHeight>,
        limit: Option<usize>,
        mut visit: F,
    ) -> std::result::Result<(), Error<W, Self::Error>>
    where
        F: FnMut(CompactBlock) -> std::result::Result<(), Error<W, Self::Error>>,
    {
        let first = u64::from(from.map(u32::from).unwrap_or_default());
        for b in self
            .0
            .iter()
            .filter(|b| b.height >= first)
            .take(limit.unwrap_or(usize::MAX))
        {
            visit(b.clone())?
        }
        Ok(())
    }
}
