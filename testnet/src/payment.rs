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
use zcash_client_backend::data_api::{
    InputSource, TargetValue, WalletCommitmentTrees, WalletRead,
    wallet::{
        ConfirmationsPolicy,
        input_selection::{LockFilter, LockedInputPolicy},
    },
};
use zcash_keys::keys::UnifiedSpendingKey;
use zcash_primitives::transaction::{
    TxVersion,
    builder::{BuildConfig, Builder, BundlePadding},
    fees::zip317,
};
use zcash_protocol::{
    ShieldedPool,
    consensus::{BlockHeight, Network, Parameters},
    memo::MemoBytes,
    value::Zatoshis,
};
use zec_client_sdk::{Expected, Intent, Request, receiver};
pub use zec_client_sdk::{MAX_FEE, Purchase, Review};

#[cfg(test)]
#[path = "../tests/support/review.rs"]
mod review_tests;

const INVALID: &str = "payment effects differ from request";
const FUNDS: &str = "insufficient confirmed Ironwood funds for payment, fee and change";
const WITNESS: &str = "missing note witness, sync or recover before spending";
const DB: &str = "wallet data unavailable";

pub(crate) fn check_deadline(network: Network, purchase: Option<Purchase>) -> Result<()> {
    if let Some(order) = purchase {
        let now = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_err(|_| "check system clock")?
            .as_secs();
        if network != Network::MainNetwork
            || !(1..=999999).contains(&order.item)
            || order.listing == 0
            || !(91..=7200).contains(&order.expires.saturating_sub(now))
        {
            return Err("invalid order or too little time left to pay");
        }
    }
    Ok(())
}

pub struct Plan {
    pub(crate) purchase: Option<Purchase>,
    pczt: Pczt,
    network: Network,
    intent: Intent,
    target: BlockHeight,
    anchor: Anchor,
    nullifiers: Vec<[u8; 32]>,
    recipient: String,
    fee: u64,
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
            purchase: None,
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
    fn expected(&self) -> Expected<'_> {
        Expected {
            network: self.network,
            intent: self.intent,
            target: self.target.into(),
            recipient: &self.recipient,
            fee: self.fee,
            anchor: self.anchor.to_bytes(),
            nullifiers: &self.nullifiers,
        }
    }

    pub fn review(&self) -> Result<Review> {
        check_deadline(self.network, self.purchase)?;
        let mut review = self.expected().review(&self.pczt).map_err(|_| INVALID)?;
        review.purchase = self.purchase;
        Ok(review)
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
        ledger.verify_seed(seed)?;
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
