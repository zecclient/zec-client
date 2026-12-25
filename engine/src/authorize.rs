use crate::{
    Account, Proposal, Review, identity,
    journal::{Error, Journal},
    network,
};
use orchard::{
    circuit::{OrchardCircuitVersion, ProvingKey, VerifyingKey},
    keys::SpendAuthorizingKey,
};
use pczt::roles::{prover::Prover, signer::Signer, tx_extractor::TransactionExtractor};
use rand::{rand_core::UnwrapErr, rngs::SysRng};
use std::{
    sync::OnceLock,
    time::{Duration, Instant},
};
use zcash_protocol::consensus::NetworkType;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Stage {
    Signing,
    PreparingKey,
    Proving,
    Verifying,
    Saving,
}

#[derive(Debug)]
pub struct Receipt {
    pub txid: String,
    pub bytes: usize,
    pub signing: Duration,
    pub key_setup: Duration,
    pub proving: Duration,
    pub verification: Duration,
}

impl Account {
    /// Consumes the reviewed proposal exactly once. The caller must explicitly
    /// confirm the receipt fields before entering this operation.
    pub fn authorize(
        &self,
        p: Proposal,
        approved: &Review,
        height: u32,
        journal: &Journal,
        mut proceed: impl FnMut(Stage) -> bool,
    ) -> Result<Receipt, Error> {
        self.prove(p, approved, height, journal, &mut proceed)?
            .save(proceed)
    }

    pub fn prove<'a>(
        &self,
        p: Proposal,
        approved: &Review,
        height: u32,
        journal: &'a Journal,
        mut proceed: impl FnMut(Stage) -> bool,
    ) -> Result<Proved<'a>, Error> {
        let current = self.review(&p, height).map_err(|_| Error::Approval)?;
        if &current != approved {
            return Err(Error::Approval);
        }
        journal.reserve(&current.txid)?;

        // Cancellation always leaves the reservation intact after this point.
        let mut notify = |stage| {
            if proceed(stage) {
                Ok(())
            } else {
                Err(Error::Interrupted)
            }
        };
        notify(Stage::Signing)?;
        let start = Instant::now();
        let mut signer = Signer::new(p.pczt, NetworkType::Regtest).map_err(|_| Error::Sign)?;
        signer
            .sign_ironwood(
                UnwrapErr(SysRng),
                current.index,
                &SpendAuthorizingKey::from(&identity(0)),
            )
            .map_err(|_| Error::Sign)?;
        let signed = signer.finish();
        if signed.txid().map_err(|_| Error::Sign)?.to_string() != current.txid {
            return Err(Error::Approval);
        }
        let signing = start.elapsed();

        notify(Stage::PreparingKey)?;
        let start = Instant::now();
        static KEY: OnceLock<ProvingKey> = OnceLock::new();
        let pk = KEY.get_or_init(|| ProvingKey::build(OrchardCircuitVersion::PostNu6_3));
        // Derive the verification material once alongside the matching key.
        static VK: OnceLock<VerifyingKey> = OnceLock::new();
        let vk = VK.get_or_init(|| pk.verifying_key());
        let key_setup = start.elapsed();

        notify(Stage::Proving)?;
        let start = Instant::now();
        let proved = Prover::new(signed)
            .map_err(|_| Error::Proof)?
            .create_ironwood_proof(UnwrapErr(SysRng), pk)
            .map_err(|_| Error::Proof)?
            .finish();
        let proving = start.elapsed();

        Ok(Proved {
            proved,
            vk,
            current,
            height,
            journal,
            signing,
            key_setup,
            proving,
        })
    }
}

/// A checked local proposal with its proof. Saving consumes the reservation.
/// The underlying PCZT cannot be exported or replaced by an SDK caller.
pub struct Proved<'a> {
    proved: pczt::Pczt,
    vk: &'static VerifyingKey,
    current: Review,
    height: u32,
    journal: &'a Journal,
    signing: Duration,
    key_setup: Duration,
    proving: Duration,
}

impl Proved<'_> {
    fn extract(&self) -> Result<zcash_primitives::transaction::Transaction, Error> {
        let current = &self.current;
        let tx = TransactionExtractor::new(self.proved.clone())
            .with_orchard(self.vk)
            .extract(UnwrapErr(SysRng))
            .map_err(|_| Error::Verify)?;
        tx.check_v7_contextual_rules(&network(), self.height.into())
            .map_err(|_| Error::Verify)?;
        if tx.txid().to_string() != current.txid
            || tx.fee_amount().map(|n| n.into_u64()) != Some(current.amounts.fee)
        {
            return Err(Error::Verify);
        }
        Ok(tx)
    }

    pub fn verify(&self) -> Result<(), Error> {
        self.extract().map(drop)
    }

    pub fn save(self, mut proceed: impl FnMut(Stage) -> bool) -> Result<Receipt, Error> {
        if !proceed(Stage::Verifying) {
            return Err(Error::Interrupted);
        }
        let start = Instant::now();
        let tx = self.extract()?;
        let verification = start.elapsed();
        if !proceed(Stage::Saving) {
            return Err(Error::Interrupted);
        }
        let bytes = self.journal.commit(&tx)?;
        Ok(Receipt {
            txid: self.current.txid,
            bytes,
            signing: self.signing,
            key_setup: self.key_setup,
            proving: self.proving,
            verification,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{FEE_CAP, HEIGHT, bob_address};

    #[test]
    fn interruption_retains_the_reservation_at_each_boundary() {
        let a = Account::alice();
        let uri = format!("zcash:{}?amount=0.02", bob_address());
        for stage in [
            Stage::Signing,
            Stage::PreparingKey,
            Stage::Proving,
            Stage::Verifying,
            Stage::Saving,
        ] {
            let dir = tempfile::tempdir().unwrap();
            let j = Journal::open(dir.path()).unwrap();
            let p = a.propose(&uri, FEE_CAP).unwrap();
            let r = a.review(&p, HEIGHT).unwrap();
            let result = a.authorize(p, &r, HEIGHT, &j, |s| s != stage);
            assert!(matches!(result, Err(Error::Interrupted)));
            drop(j);
            let j = Journal::open(dir.path()).unwrap();
            assert!(matches!(j.pending(), Err(Error::Interrupted)));
            assert_eq!(j.reserve(&r.txid), Err(Error::Interrupted));
        }
    }

    #[test]
    fn no_side_effects_before_exact_approval() {
        let dir = tempfile::tempdir().unwrap();
        let j = Journal::open(dir.path()).unwrap();
        let a = Account::alice();
        let uri = format!("zcash:{}?amount=0.02", bob_address());
        let proposal = || a.propose(&uri, FEE_CAP).unwrap();
        for case in 0..5 {
            let mut p = proposal();
            let mut r = a.review(&p, HEIGHT).unwrap();
            let mut height = HEIGHT;
            match case {
                0 => r.amounts.fee += 1,
                1 => p.request.payee[0] ^= 1,
                2 => p.cap -= 1,
                3 => height = r.expiry,
                _ => p = proposal(),
            }
            let result = a.authorize(p, &r, height, &j, |_| panic!("entered the signer"));
            assert!(matches!(result, Err(Error::Approval)));
            assert!(j.pending().unwrap().is_none());
        }
    }
}
