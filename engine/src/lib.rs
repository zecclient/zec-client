//! Offline two-party lab. The fixed identities in this module are public test data.
//! No imported key, externally constructed PCZT or public-network path is supported.
pub mod authorize;
pub mod journal;
use Refusal::{ExtraEffect, InvalidProposal, WrongInput};
use incrementalmerkletree::Hashable;
use orchard::{
    Address, Note,
    keys::{FullViewingKey, Scope, SpendingKey},
    tree::{MerkleHashOrchard, MerklePath},
};
use pczt::{
    Pczt,
    roles::{creator::Creator, io_finalizer::IoFinalizer},
};
use rand::{SeedableRng, rand_core::UnwrapErr, rngs::SysRng};
use rand_chacha::ChaCha20Rng;
use zcash_note_encryption::try_note_decryption;
use zcash_primitives::transaction::{
    TxVersion,
    builder::{BuildConfig, Builder, BundlePadding},
    fees::zip317,
};
use zcash_protocol::{
    consensus::{
        BlockHeight, BranchId, NetworkConstants, NetworkType, NetworkUpgrade,
        default_tx_expiry_delta,
    },
    local_consensus::LocalNetwork,
    memo::MemoBytes,
    value::Zatoshis,
};
use zec_core::{
    regtest_address,
    review::{Amounts, Intent, Output, Refusal, Request},
};

pub const HEIGHT: u32 = 10_000_000;
pub const FUNDS: u64 = 3_000_000;
pub const FEE_CAP: u64 = 2_000;

fn network() -> LocalNetwork {
    LocalNetwork::new(&[(NetworkUpgrade::Nu8, BlockHeight::from_u32(12))])
        .expect("fixed regtest schedule")
}

fn identity(id: u8) -> SpendingKey {
    SpendingKey::from_bytes([id; 32]).expect("fixed test identity")
}

pub fn bob_address() -> String {
    regtest_address(
        FullViewingKey::from(&identity(1))
            .address_at(0u32, Scope::External)
            .to_raw_address_bytes(),
    )
}

pub struct Account {
    fvk: FullViewingKey,
    note: Note,
    path: MerklePath,
    anchor: orchard::Anchor,
    nullifier: [u8; 32],
    change: Address,
}

// Construct a reproducible one-leaf Ironwood tree. Only this fixture uses
// deterministic randomness. Every proposed transaction uses operating system entropy.
impl Account {
    pub fn alice() -> Self {
        let fvk = FullViewingKey::from(&identity(0));
        let ver = orchard::bundle::BundleVersion::ironwood_v3();
        let mut b = orchard::builder::Builder::new(
            orchard::builder::BundleType::DEFAULT,
            ver,
            ver.default_flags(),
            orchard::Anchor::empty_tree(),
        )
        .expect("fixture bundle");
        b.add_output(
            None,
            fvk.address_at(0u32, Scope::External),
            orchard::value::NoteValue::from_raw(FUNDS),
            MemoBytes::empty().into_bytes(),
        )
        .expect("fixture payment");
        let (bundle, meta) = b
            .build::<i64>(&mut ChaCha20Rng::from_seed([23; 32]))
            .unwrap()
            .unwrap();
        let action = bundle
            .actions()
            .get(meta.output_action_index(0).unwrap())
            .unwrap();
        let domain = orchard::note_encryption::IronwoodDomain::for_action(action);
        let (note, _, _) =
            try_note_decryption(&domain, &fvk.to_ivk(Scope::External).prepare(), action).unwrap();
        let path = MerklePath::from_parts(
            0,
            std::array::from_fn(|i| MerkleHashOrchard::empty_root((i as u8).into())),
        );
        // These values are immutable for this one-leaf fixture and checkpoint.
        let anchor = path.root(note.commitment().into());
        let nullifier = note.nullifier(&fvk).to_bytes();
        let change = fvk.address_at(1u32, Scope::Internal);
        Self {
            fvk,
            note,
            path,
            anchor,
            nullifier,
            change,
        }
    }

    fn intent(&self, request: Request, cap: u64) -> Intent {
        Intent {
            request,
            funds: self.note.value().inner(),
            own_change: self.change.to_raw_address_bytes(),
            max_fee: cap,
        }
    }

    pub fn propose(&self, uri: &str, cap: u64) -> Result<Proposal, Refusal> {
        let request = Request::parse(uri)?;
        let intent = self.intent(request, cap);
        let payee = Option::<Address>::from(Address::from_raw_address_bytes(&request.payee))
            .ok_or(Refusal::Receiver)?;
        let change = self.change;
        let mut b = Builder::new(
            network(),
            HEIGHT.into(),
            BuildConfig::Standard {
                sapling_anchor: None,
                orchard_anchor: None,
                ironwood_anchor: Some(self.anchor),
                orchard_padding: BundlePadding::DEFAULT,
                ironwood_padding: BundlePadding::DEFAULT,
            },
        );
        b.propose_version::<zip317::FeeRule>(TxVersion::V7)
            .map_err(|_| InvalidProposal)?;
        b.add_ironwood_spend::<zip317::FeeRule>(self.fvk.clone(), self.note, self.path.clone())
            .map_err(|_| WrongInput)?;
        b.add_ironwood_output::<zip317::FeeRule>(
            Some(self.fvk.to_ovk(Scope::External)),
            payee,
            Zatoshis::from_u64(request.amount).map_err(|_| Refusal::Amount)?,
            MemoBytes::empty(),
        )
        .map_err(|_| InvalidProposal)?;
        let rule = zip317::FeeRule::standard();
        let fee = b.get_fee(&rule).map_err(|_| Refusal::Fee)?.into_u64();
        let summary = intent.amounts(fee)?;
        b.add_ironwood_output::<zip317::FeeRule>(
            Some(self.fvk.to_ovk(Scope::Internal)),
            change,
            Zatoshis::from_u64(summary.change).map_err(|_| Refusal::Change)?,
            MemoBytes::empty(),
        )
        .map_err(|_| InvalidProposal)?;
        let parts = b
            .build_for_pczt(UnwrapErr(SysRng), &rule)
            .map_err(|_| InvalidProposal)?;
        let pczt = IoFinalizer::new(
            Creator::build_from_parts(parts.pczt_parts).map_err(|_| InvalidProposal)?,
        )
        .finalize_io(UnwrapErr(SysRng))
        .map_err(|_| InvalidProposal)?;
        let proposal = Proposal {
            pczt,
            request,
            fee,
            cap,
        };
        self.review(&proposal, HEIGHT)?;
        Ok(proposal)
    }

    pub fn review(&self, p: &Proposal, height: u32) -> Result<Review, Refusal> {
        let pczt = &p.pczt;
        let global = pczt.global();
        let branch = BranchId::for_height(&network(), HEIGHT.into());
        if *global.tx_version() != 7
            || *global.consensus_branch_id() != u32::from(branch)
            || *global.coin_type() != NetworkType::Regtest.coin_type()
        {
            return Err(Refusal::Network);
        }
        let expiry = *global.expiry_height();
        if height < HEIGHT || height >= expiry || expiry != HEIGHT + default_tx_expiry_delta(branch)
        {
            return Err(Refusal::Expired);
        }
        let t = pczt.transparent();
        if !(t.inputs().is_empty()
            && t.outputs().is_empty()
            && t.pq_inputs().is_empty()
            && t.pq_outputs().is_empty()
            && pczt.sapling().spends().is_empty()
            && pczt.sapling().outputs().is_empty()
            && pczt.orchard().actions().is_empty()
            && global.zip233_amount().into_u64() == 0)
        {
            return Err(ExtraEffect);
        }
        let fee = global.fee().ok_or(Refusal::Fee)?.into_u64();
        if fee != p.fee {
            return Err(Refusal::Fee);
        }
        let pool = pczt.ironwood();
        if *pool.anchor() != Some(self.anchor.to_bytes()) {
            return Err(WrongInput);
        }
        let [a, b] = pool.actions().as_slice() else {
            return Err(ExtraEffect);
        };
        let nf = self.nullifier;
        let real = [a, b].map(|action| *action.spend().nullifier() == nf);
        let index = match real {
            [true, false] => 0,
            [false, true] => 1,
            _ => return Err(WrongInput),
        };
        let mut outputs = [Output {
            receiver: [0; 43],
            value: 0,
        }; 2];
        for (dst, action) in outputs.iter_mut().zip([a, b]) {
            let o = action.output();
            dst.receiver = o.recipient().ok_or(InvalidProposal)?;
            dst.value = o.value().ok_or(InvalidProposal)?;
        }
        let amounts = self.intent(p.request, p.cap).check(fee, &outputs)?;
        let txid = pczt.txid().map_err(|_| InvalidProposal)?.to_string();
        Ok(Review {
            txid,
            amounts,
            payee: regtest_address(p.request.payee),
            expiry,
            index,
        })
    }
}

/// Only the local builder can construct this value. No serialization API for untrusted proposals.
pub struct Proposal {
    pczt: Pczt,
    request: Request,
    fee: u64,
    cap: u64,
}

#[derive(Debug, PartialEq, Eq)]
pub struct Review {
    pub txid: String,
    pub payee: String,
    pub amounts: Amounts,
    pub expiry: u32,
    index: usize,
}

#[cfg(test)]
mod tests {
    use super::*;
    fn uri(amount: &str) -> String {
        format!("zcash:{}?amount={amount}", bob_address())
    }

    #[test]
    fn accepts_only_the_reviewed_effects() {
        let account = Account::alice();
        let mut p = account.propose(&uri("0.02"), FEE_CAP).unwrap();
        let good = account.review(&p, HEIGHT).unwrap();
        assert_eq!(
            good.amounts,
            Amounts {
                payment: 2_000_000,
                change: 998_000,
                fee: 2_000
            }
        );
        assert_eq!(account.review(&p, good.expiry), Err(Refusal::Expired));
        p.cap -= 1;
        assert_eq!(account.review(&p, HEIGHT), Err(Refusal::Fee));
        p.cap += 1;
        p.request.amount += 1;
        assert_eq!(account.review(&p, HEIGHT), Err(Refusal::Amount));
        p.request.amount -= 1;
        p.request.payee[0] ^= 1;
        assert_eq!(account.review(&p, HEIGHT), Err(Refusal::Receiver));
    }

    #[test]
    fn rejects_substitution_and_overdraft() {
        let account = Account::alice();
        let mut p = account.propose(&uri("0.02"), FEE_CAP).unwrap();
        p.pczt = account.propose(&uri("0.01"), FEE_CAP).unwrap().pczt;
        assert_eq!(account.review(&p, HEIGHT), Err(Refusal::Amount));
        assert!(matches!(
            account.propose(&uri("0.03"), FEE_CAP),
            Err(Refusal::Funding)
        ));
        assert!(matches!(
            account.propose(&uri("0.01"), 1),
            Err(Refusal::Fee)
        ));
    }
}
