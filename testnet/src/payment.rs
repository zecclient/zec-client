use crate::{ledger::Ledger, source::Result};
use orchard::{
    Anchor,
    circuit::{OrchardCircuitVersion, ProvingKey},
    keys::{Scope, SpendAuthorizingKey},
    tree::MerklePath,
};
use pczt::{
    Pczt,
    roles::{
        creator::Creator, io_finalizer::IoFinalizer, prover::Prover, signer::Signer,
        tx_extractor::TransactionExtractor,
    },
};
use rand::{rand_core::UnwrapErr, rngs::SysRng};
use secrecy::{ExposeSecret, SecretVec};
use serde::{Deserialize, Serialize};
use zcash_client_backend::data_api::{
    InputSource, TargetValue, WalletCommitmentTrees, WalletRead,
    wallet::{
        ConfirmationsPolicy,
        input_selection::{LockFilter, LockedInputPolicy},
    },
};
use zcash_keys::{address::UnifiedAddress, keys::UnifiedSpendingKey};
use zcash_primitives::transaction::{
    TxVersion,
    builder::{BuildConfig, Builder, BundlePadding},
    fees::zip317,
};
use zcash_protocol::{
    ShieldedPool,
    consensus::{
        BlockHeight, BranchId, Network, NetworkConstants, Parameters, default_tx_expiry_delta,
    },
    memo::MemoBytes,
    value::Zatoshis,
};
use zec_core::review::{Intent, Output, Request};

const INVALID: &str = "payment effects differ from request";
const FUNDS: &str = "insufficient confirmed Ironwood funds for payment, fee and change";
const WITNESS: &str = "missing note witness, sync or recover before spending";
const DB: &str = "wallet data unavailable";
pub const MAX_FEE: u64 = 2000;

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Review {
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

pub struct Plan {
    pczt: Pczt,
    network: Network,
    intent: Intent,
    target: BlockHeight,
    anchor: Anchor,
    nullifiers: Vec<[u8; 32]>,
    recipient: String,
    fee: u64,
}

fn receiver(net: Network, recipient: &str) -> Result<orchard::Address> {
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

impl Ledger {
    pub fn plan(&mut self, recipient: &str, amount: u64) -> Result<Plan> {
        let net = self.network;
        let payee = receiver(net, recipient)?;
        let payment = Zatoshis::from_u64(amount).map_err(|_| "invalid payment amount")?;
        if amount == 0 {
            return Err("amount must be positive");
        }
        let height = self.checked_height()?;
        let policy = ConfirmationsPolicy::default();
        let (target, anchor_height) = self
            .db
            .get_target_and_anchor_heights(policy.trusted())
            .map_err(|_| DB)?
            .ok_or("sync before review")?;
        if height.checked_add(1) != Some(u32::from(target)) {
            return Err("finish syncing before review");
        }
        let keys = self.db.get_unified_full_viewing_keys().map_err(|_| DB)?;
        if keys.len() != 1 {
            return Err(DB);
        }
        let (id, key) = keys.iter().next().ok_or(DB)?;
        let fvk = key.orchard().ok_or(DB)?;
        if fvk.scope_for_address(&payee).is_some() {
            return Err("use a different account for this payment");
        }
        let change = fvk.address_at(0u32, Scope::Internal);
        let needed =
            Zatoshis::from_u64(amount.checked_add(MAX_FEE + 1).ok_or(FUNDS)?).map_err(|_| FUNDS)?;
        let notes = self
            .db
            .select_spendable_notes(
                *id,
                TargetValue::AtLeast(needed),
                &[ShieldedPool::Ironwood],
                target,
                policy,
                &[],
                LockFilter::Policy(&LockedInputPolicy::Exclude),
            )
            .map_err(|_| DB)?;
        let funds = notes.ironwood_value().map_err(|_| FUNDS)?.into_u64();
        if funds < needed.into_u64() {
            return Err(FUNDS);
        }
        let inputs = notes.take_ironwood();
        if inputs.len() > 2 {
            return Err("payment needs more than two spendable notes");
        }
        let (anchor, paths) = self
            .db
            .with_ironwood_tree_mut(
                |tree| -> std::result::Result<_, Box<dyn std::error::Error>> {
                    let anchor: Anchor = tree
                        .root_at_checkpoint_id(&anchor_height)?
                        .ok_or(WITNESS)?
                        .into();
                    let mut paths: Vec<MerklePath> = Vec::with_capacity(inputs.len());
                    for selected in &inputs {
                        let path = tree
                            .witness_at_checkpoint_id_caching(
                                selected.note_commitment_tree_position(),
                                &anchor_height,
                            )?
                            .ok_or(WITNESS)?;
                        paths.push(path.into());
                    }
                    Ok((anchor, paths))
                },
            )
            .map_err(|_| WITNESS)?
            .ok_or(WITNESS)?;
        let intent = Intent {
            request: Request {
                payee: payee.to_raw_address_bytes(),
                amount,
            },
            funds,
            own_change: change.to_raw_address_bytes(),
            max_fee: MAX_FEE,
        };
        let target = BlockHeight::from(target);
        let mut b = Builder::new(
            net,
            target,
            BuildConfig::Standard {
                sapling_anchor: None,
                orchard_anchor: None,
                ironwood_anchor: Some(anchor),
                orchard_padding: BundlePadding::DEFAULT,
                ironwood_padding: BundlePadding::DEFAULT,
            },
        );
        b.propose_version::<zip317::FeeRule>(TxVersion::V7)
            .map_err(|_| "unsupported network upgrade")?;
        let mut nullifiers = Vec::with_capacity(inputs.len());
        for (input, path) in inputs.iter().zip(paths) {
            let note = *input.note();
            if path.root(note.commitment().into()) != anchor
                || fvk.scope_for_address(&note.recipient()).is_none()
            {
                return Err(WITNESS);
            }
            let nf = note.nullifier(fvk).to_bytes();
            if nullifiers.contains(&nf) {
                return Err("duplicate note");
            }
            nullifiers.push(nf);
            b.add_ironwood_spend::<zip317::FeeRule>(fvk.clone(), note, path)
                .map_err(|_| WITNESS)?;
        }
        b.add_ironwood_output::<zip317::FeeRule>(
            Some(fvk.to_ovk(Scope::External)),
            payee,
            payment,
            MemoBytes::empty(),
        )
        .map_err(|_| INVALID)?;
        let rule = zip317::FeeRule::standard();
        let fee = b.get_fee(&rule).map_err(|_| INVALID)?.into_u64();
        let effects = intent
            .amounts(fee)
            .map_err(|_| "payment or fee outside policy")?;
        b.add_ironwood_output::<zip317::FeeRule>(
            Some(fvk.to_ovk(Scope::Internal)),
            change,
            Zatoshis::from_u64(effects.change).map_err(|_| INVALID)?,
            MemoBytes::empty(),
        )
        .map_err(|_| INVALID)?;
        let parts = b
            .build_for_pczt(UnwrapErr(SysRng), &rule)
            .map_err(|_| "payment construction failed")?;
        let pczt =
            IoFinalizer::new(Creator::build_from_parts(parts.pczt_parts).map_err(|_| INVALID)?)
                .finalize_io(UnwrapErr(SysRng))
                .map_err(|_| INVALID)?;
        let plan = Plan {
            pczt,
            network: net,
            intent,
            target,
            anchor,
            nullifiers,
            recipient: recipient.into(),
            fee,
        };
        plan.review()?;
        Ok(plan)
    }
}

impl Plan {
    pub fn review(&self) -> Result<Review> {
        let meta = self.pczt.global();
        let branch = BranchId::for_height(&self.network, self.target);
        let expiry = *meta.expiry_height();
        let t = self.pczt.transparent();
        if *meta.tx_version() != 7
            || branch != BranchId::Nu8
            || *meta.consensus_branch_id() != u32::from(branch)
            || *meta.coin_type() != self.network.network_type().coin_type()
            || expiry != u32::from(self.target) + default_tx_expiry_delta(branch)
            || meta.zip233_amount().into_u64() != 0
            || !(t.inputs().is_empty()
                && t.outputs().is_empty()
                && t.pq_inputs().is_empty()
                && t.pq_outputs().is_empty()
                && self.pczt.sapling().outputs().is_empty()
                && self.pczt.sapling().spends().is_empty()
                && self.pczt.orchard().actions().is_empty())
        {
            return Err(INVALID);
        }
        let pool = self.pczt.ironwood();
        if *pool.anchor() != Some(self.anchor.to_bytes())
            || self.nullifiers.is_empty()
            || pool.actions().len() != 2
        {
            return Err(INVALID);
        }
        for nf in &self.nullifiers {
            if pool
                .actions()
                .iter()
                .filter(|a| a.spend().nullifier() == nf)
                .count()
                != 1
            {
                return Err(INVALID);
            }
        }
        let mut outputs = [Output {
            receiver: [0; 43],
            value: 0,
        }; 2];
        for (dst, action) in outputs.iter_mut().zip(pool.actions()) {
            let o = action.output();
            dst.receiver = o.recipient().ok_or(INVALID)?;
            dst.value = o.value().ok_or(INVALID)?;
        }
        let fee = meta.fee().ok_or(INVALID)?.into_u64();
        if self.fee != fee
            || receiver(self.network, &self.recipient)?.to_raw_address_bytes()
                != self.intent.request.payee
        {
            return Err(INVALID);
        }
        let effects = self.intent.check(fee, &outputs).map_err(|_| INVALID)?;
        Ok(Review {
            network: crate::source::chain(self.network).to_string(),
            txid: self.pczt.txid().map_err(|_| INVALID)?.to_string(),
            recipient: self.recipient.clone(),
            amount: effects.payment,
            change: effects.change,
            fee,
            target: self.target.into(),
            expiry,
            inputs: self.nullifiers.len(),
        })
    }

    pub(crate) fn sign(
        self,
        ledger: &Ledger,
        approved: &Review,
        seed: &SecretVec<u8>,
    ) -> Result<Vec<u8>> {
        if self.review()? != *approved
            || ledger.network != self.network
            || ledger.checked_height()?.checked_add(1) != Some(approved.target)
        {
            return Err("approval changed");
        }
        let ids = ledger.db.get_account_ids().map_err(|_| DB)?;
        let [account] = ids.as_slice() else {
            return Err(DB);
        };
        if !ledger.db.validate_seed(*account, seed).map_err(|_| DB)? {
            return Err("wrong wallet backup");
        }
        let usk = UnifiedSpendingKey::from_seed(
            &self.network,
            seed.expose_secret(),
            zip32::AccountId::ZERO,
        )
        .map_err(|_| "cannot derive spending key")?;
        let key = SpendAuthorizingKey::from(usk.orchard().ok_or(DB)?);
        let indexes: Vec<_> = self
            .pczt
            .ironwood()
            .actions()
            .iter()
            .enumerate()
            .filter_map(|(i, a)| self.nullifiers.contains(a.spend().nullifier()).then_some(i))
            .collect();
        let mut signer =
            Signer::new(self.pczt, self.network.network_type()).map_err(|_| INVALID)?;
        for i in indexes {
            signer
                .sign_ironwood(UnwrapErr(SysRng), i, &key)
                .map_err(|_| "signing failed")?;
        }
        let signed = signer.finish();
        if signed.txid().map_err(|_| INVALID)?.to_string() != approved.txid {
            return Err(INVALID);
        }
        let pk = ProvingKey::build(OrchardCircuitVersion::PostNu6_3);
        let proved = Prover::new(signed)
            .map_err(|_| INVALID)?
            .create_ironwood_proof(UnwrapErr(SysRng), &pk)
            .map_err(|_| "proof failed")?
            .finish();
        let tx = TransactionExtractor::new(proved)
            .with_orchard(&pk.verifying_key())
            .extract(UnwrapErr(SysRng))
            .map_err(|_| "proof verification failed")?;
        tx.check_v7_contextual_rules(&self.network, self.target)
            .map_err(|_| "invalid transaction for height")?;
        if tx.txid().to_string() != approved.txid
            || tx.fee_amount().map(|v| v.into_u64()) != Some(approved.fee)
            || u32::from(tx.expiry_height()) != approved.expiry
        {
            return Err(INVALID);
        }
        let mut bytes = vec![];
        tx.write(&mut bytes)
            .map_err(|_| "transaction encoding failed")?;
        Ok(bytes)
    }
}
