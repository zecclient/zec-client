//! Offline review of a Zcash V7 payment. Supply trusted intent and chain context
//! independently of the proposal. Signing, proof verification and consensus
//! validation remain the responsibility of the wallet and node.
#[cfg(feature = "json")]
pub mod json;

pub use pczt::Pczt;
use serde::{Deserialize, Serialize};
use zcash_keys::address::UnifiedAddress;
pub use zcash_protocol::consensus::Network;
use zcash_protocol::consensus::{BranchId, NetworkConstants, Parameters, default_tx_expiry_delta};
pub use zec_core::review::{Intent, Output, Refusal, Request};

/// Maximum fee in zatoshis, even if the caller supplies a higher limit.
pub const MAX_FEE: u64 = 2000;

/// Local checkout context. The merchant deadline is distinct from chain expiry.
/// This data is never included in the transaction or its memo.
#[derive(Clone, Copy, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Purchase {
    pub item: u32,
    pub listing: u64,
    pub expires: u64,
}

/// Payment details for display. An approval must still bind all these fields.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Review {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub purchase: Option<Purchase>,
    pub network: String,
    pub txid: String,
    pub recipient: String,
    pub amount: u64,
    pub fee: u64,
    pub change: u64,
    pub target: u32,
    pub expiry: u32,
    pub inputs: usize,
}

pub fn chain(network: Network) -> &'static str {
    match network {
        Network::MainNetwork => "main",
        Network::TestNetwork => "test",
    }
}

/// Decode only a canonical Orchard-only unified address on the selected network.
pub fn receiver(net: Network, recipient: &str) -> Result<orchard::Address, &'static str> {
    if recipient.len() > 512 {
        return Err("invalid address");
    }
    let ua =
        UnifiedAddress::decode(&net, recipient).map_err(|_| "invalid address for this network")?;
    if ua.has_transparent()
        || ua.has_sapling()
        || !ua.unknown().is_empty()
        || ua.encode(&net) != recipient
    {
        return Err("use a canonical Orchard-only unified address");
    }
    ua.orchard().copied().ok_or("no shielded receiver")
}

/// Trusted context for one proposal. Amounts are integer zatoshis. The wallet
/// supplies its change receiver, selected note nullifiers, total and anchor.
#[derive(Clone, Copy)]
pub struct Expected<'a> {
    pub network: Network,
    pub target: u32,
    pub recipient: &'a str,
    pub intent: Intent,
    pub fee: u64,
    pub anchor: [u8; 32],
    pub nullifiers: &'a [[u8; 32]],
}

impl Expected<'_> {
    /// Check an unsigned proposal against the caller's intent. No wallet files,
    /// network access, signing keys, proof generation or side effects are needed.
    pub fn review(&self, proposal: &Pczt) -> Result<Review, Refusal> {
        let meta = proposal.global();
        let branch = BranchId::for_height(&self.network, self.target.into());
        if branch != BranchId::Nu8
            || *meta.consensus_branch_id() != u32::from(branch)
            || *meta.coin_type() != self.network.network_type().coin_type()
        {
            return Err(Refusal::Network);
        }
        if *meta.tx_version() != 7 {
            return Err(Refusal::InvalidProposal);
        }
        let expiry = *meta.expiry_height();
        if self.target.checked_add(default_tx_expiry_delta(branch)) != Some(expiry) {
            return Err(Refusal::Expired);
        }
        let t = proposal.transparent();
        let pool = proposal.ironwood();
        if meta.zip233_amount().into_u64() != 0
            || !(t.inputs().is_empty()
                && t.outputs().is_empty()
                && t.pq_inputs().is_empty()
                && t.pq_outputs().is_empty()
                && proposal.sapling().outputs().is_empty()
                && proposal.sapling().spends().is_empty()
                && proposal.orchard().actions().is_empty())
            || pool.actions().len() != 2
        {
            return Err(Refusal::ExtraEffect);
        }
        if *pool.anchor() != Some(self.anchor)
            || !matches!(self.nullifiers, [_] | [_, _])
            || matches!(self.nullifiers, [a, b] if a == b)
        {
            return Err(Refusal::WrongInput);
        }
        for nf in self.nullifiers {
            if pool
                .actions()
                .iter()
                .filter(|a| a.spend().nullifier() == nf)
                .count()
                != 1
            {
                return Err(Refusal::WrongInput);
            }
        }
        let mut outputs = [Output {
            receiver: [0; 43],
            value: 0,
        }; 2];
        for (dst, action) in outputs.iter_mut().zip(pool.actions()) {
            let spend = action.spend();
            if spend.dummy_sk().is_some() {
                return Err(Refusal::InvalidProposal);
            }
            // IO finalization signs padding. Exactly the wallet's chosen notes
            // must still require signatures at the unsigned review boundary.
            let selected = self.nullifiers.contains(spend.nullifier());
            if selected == spend.spend_auth_sig().is_some() {
                return Err(Refusal::WrongInput);
            }
            let o = action.output();
            dst.receiver = o.recipient().ok_or(Refusal::InvalidProposal)?;
            dst.value = o.value().ok_or(Refusal::InvalidProposal)?;
        }
        let fee = meta.fee().ok_or(Refusal::InvalidProposal)?.into_u64();
        // A single shielded pool funds both outputs and the entire fee.
        if self.fee != fee || fee > MAX_FEE || *pool.value_sum() != (fee, false) {
            return Err(Refusal::Fee);
        }
        let payee = receiver(self.network, self.recipient).map_err(|_| Refusal::Receiver)?;
        if payee.to_raw_address_bytes() != self.intent.request.payee {
            return Err(Refusal::Receiver);
        }
        let effects = self.intent.check(fee, &outputs)?;
        Ok(Review {
            purchase: None,
            network: chain(self.network).into(),
            txid: proposal
                .txid()
                .map_err(|_| Refusal::InvalidProposal)?
                .to_string(),
            recipient: self.recipient.into(),
            amount: effects.payment,
            change: effects.change,
            fee,
            target: self.target,
            expiry,
            inputs: self.nullifiers.len(),
        })
    }
}
