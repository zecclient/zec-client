//! One local block, two fixed test accounts and no network transport.
//! Block inclusion is simulated. Both incoming notes come from the real ciphertext.
pub mod source;
use orchard::keys::{FullViewingKey, PreparedIncomingViewingKey, Scope, SpendingKey};
use std::{
    fs::{self, File},
    io::{Read, Write},
    path::{Path, PathBuf},
};
use zcash_primitives::transaction::Transaction;
use zec_core::review::{Amounts, Refusal};
use zec_regtest::{
    Account, FEE_CAP, FUNDS, HEIGHT, Proposal, Review,
    authorize::{Receipt, Stage},
    bob_address,
    journal::{Error, Journal},
};

#[derive(Debug, PartialEq, Eq, Clone)]
pub enum Failure {
    Payment(Refusal),
    Source(source::Fault),
    Journal(Error),
    WrongRecipient,
    MissingReview,
    MissingTransfer,
    Stale,
    Storage,
    InvalidBlock,
}

impl From<source::Fault> for Failure {
    fn from(f: source::Fault) -> Self {
        Self::Source(f)
    }
}

impl From<Error> for Failure {
    fn from(err: Error) -> Self {
        Self::Journal(err)
    }
}
impl From<Refusal> for Failure {
    fn from(err: Refusal) -> Self {
        Self::Payment(err)
    }
}
impl From<std::io::Error> for Failure {
    fn from(_: std::io::Error) -> Self {
        Self::Storage
    }
}

pub struct Scanner {
    alice: PreparedIncomingViewingKey,
    bob: PreparedIncomingViewingKey,
}

impl Scanner {
    pub fn for_lab() -> Self {
        let key = |id| FullViewingKey::from(&SpendingKey::from_bytes([id; 32]).unwrap());
        Self {
            alice: key(0).to_ivk(Scope::Internal).prepare(),
            bob: key(1).to_ivk(Scope::External).prepare(),
        }
    }

    pub fn scan(&self, tx: &Transaction) -> Result<Amounts, Failure> {
        let bundle = tx.ironwood_bundle().ok_or(Failure::InvalidBlock)?;
        if bundle.actions().len() != 2 {
            return Err(Failure::InvalidBlock);
        }
        let actions = bundle.actions();
        let outputs = [&actions[0], &actions[1]].map(|action| {
            (
                orchard::note_encryption::IronwoodDomain::for_action(action),
                action,
            )
        });
        // Batch both outputs per account. Still reject a second match for either key.
        let receive = |key: &PreparedIncomingViewingKey| {
            let mut notes = zcash_note_encryption::batch::try_note_decryption(
                std::slice::from_ref(key),
                &outputs,
            )
            .into_iter()
            .enumerate()
            .filter_map(|(index, result)| {
                result.map(|((note, _, _), _)| (index, note.value().inner()))
            });
            match (notes.next(), notes.next()) {
                (Some((index, value)), None) if value > 0 => Ok((index, value)),
                _ => Err(Failure::InvalidBlock),
            }
        };
        let (a, change) = receive(&self.alice)?;
        let (b, payment) = receive(&self.bob)?;
        let fee = tx.fee_amount().ok_or(Failure::InvalidBlock)?.into_u64();
        if a == b
            || fee != FEE_CAP
            || payment.checked_add(change).and_then(|v| v.checked_add(fee)) != Some(FUNDS)
        {
            return Err(Failure::InvalidBlock);
        }
        Ok(Amounts {
            payment,
            change,
            fee,
        })
    }
}

#[derive(Debug, PartialEq, Eq)]
pub struct Snapshot {
    pub height: u32,
    pub alice: u64,
    pub bob: u64,
    pub reserved: u64,
    pub transfer: Option<(String, Amounts)>,
}

pub struct Lab {
    path: PathBuf,
    account: Account,
    scanner: Scanner,
    journal: Journal,
    staged: Option<(Proposal, Review)>,
    snapshot: Snapshot,
    bob: String,
}

impl Lab {
    pub fn open(path: &Path) -> Result<Self, Failure> {
        let journal = Journal::open(path)?;
        let scanner = Scanner::for_lab();
        let snapshot = Self::restore(&journal, &scanner, path)?;
        Ok(Self {
            path: path.to_owned(),
            journal,
            scanner,
            account: Account::alice(),
            bob: bob_address(),
            staged: None,
            snapshot,
        })
    }

    fn restore(journal: &Journal, scanner: &Scanner, path: &Path) -> Result<Snapshot, Failure> {
        let block = path.join("block");
        let confirmed = block.try_exists()?;
        let Some(tx) = journal.pending()? else {
            if confirmed {
                return Err(Failure::InvalidBlock);
            }
            return Ok(Snapshot {
                height: HEIGHT - 1,
                alice: FUNDS,
                bob: 0,
                reserved: 0,
                transfer: None,
            });
        };
        let id = tx.txid().to_string();
        let amounts = scanner.scan(&tx)?;
        if confirmed {
            let mut marker = Vec::new();
            File::open(block)?.take(65).read_to_end(&mut marker)?;
            if marker != id.as_bytes() {
                return Err(Failure::InvalidBlock);
            }
        }
        Ok(Snapshot {
            height: if confirmed { HEIGHT } else { HEIGHT - 1 },
            alice: if confirmed { amounts.change } else { 0 },
            bob: if confirmed { amounts.payment } else { 0 },
            reserved: if confirmed { 0 } else { FUNDS },
            transfer: Some((id, amounts)),
        })
    }

    pub fn snapshot(&self) -> &Snapshot {
        &self.snapshot
    }
    pub fn recipient(&self) -> &str {
        &self.bob
    }
    pub fn review(&mut self, uri: &str, cap: u64) -> Result<&Review, Failure> {
        self.staged = None;
        if self.snapshot.transfer.is_some() || self.journal.pending()?.is_some() {
            return Err(Error::AlreadyReserved.into());
        }
        let proposal = self.account.propose(uri, cap)?;
        let review = self.account.review(&proposal, HEIGHT)?;
        if review.payee != self.bob {
            return Err(Failure::WrongRecipient);
        }
        Ok(&self.staged.insert((proposal, review)).1)
    }

    pub fn cancel(&mut self) {
        self.staged = None
    }

    pub fn approve(
        &mut self,
        id: &str,
        proceed: impl FnMut(Stage) -> bool,
    ) -> Result<Receipt, Failure> {
        let (p, r) = self.staged.take().ok_or(Failure::MissingReview)?;
        if r.txid != id {
            return Err(Failure::Stale);
        }
        let receipt = self
            .account
            .authorize(p, &r, HEIGHT, &self.journal, proceed)?;
        self.rescan()?;
        if self.snapshot.transfer.as_ref() != Some(&(r.txid, r.amounts)) {
            return Err(Failure::InvalidBlock);
        }
        Ok(receipt)
    }

    /// The marker binds this local block to the exact pending bytes by txid.
    pub fn confirm(&mut self) -> Result<(), Failure> {
        self.rescan()?;
        let (id, _) = self
            .snapshot
            .transfer
            .as_ref()
            .ok_or(Failure::MissingTransfer)?;
        if self.snapshot.height == HEIGHT {
            return Ok(());
        }
        let temp = self.path.join("block.tmp");
        let mut f = File::create(&temp)?;
        f.write_all(id.as_bytes())?;
        f.sync_all()?;
        drop(f);
        fs::rename(temp, self.path.join("block"))?;
        self.rescan()
    }

    pub fn rollback(&mut self) -> Result<(), Failure> {
        self.rescan()?;
        if self.snapshot.height != HEIGHT {
            return Err(Failure::MissingTransfer);
        }
        fs::remove_file(self.path.join("block"))?;
        self.rescan()
    }

    pub fn rescan(&mut self) -> Result<(), Failure> {
        self.cancel();
        self.snapshot = Self::restore(&self.journal, &self.scanner, &self.path)?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejection_and_cancel_invalidate_previous_approval() {
        let dir = tempfile::tempdir().unwrap();
        let mut lab = Lab::open(dir.path()).unwrap();
        let good = format!("zcash:{}?amount=0.02", lab.recipient());
        let id = lab.review(&good, FEE_CAP).unwrap().txid.clone();
        assert!(lab.review("bad", FEE_CAP).is_err());
        assert!(matches!(
            lab.approve(&id, |_| panic!()),
            Err(Failure::MissingReview)
        ));
        lab.review(&good, FEE_CAP).unwrap();
        assert!(matches!(
            lab.approve(&id, |_| panic!()),
            Err(Failure::Stale)
        ));
        lab.review(&good, FEE_CAP).unwrap();
        lab.cancel();
        assert!(matches!(
            lab.approve(&id, |_| panic!()),
            Err(Failure::MissingReview)
        ));
        assert_eq!(lab.confirm(), Err(Failure::MissingTransfer));
        assert_eq!(lab.rollback(), Err(Failure::MissingTransfer));
        assert_eq!(lab.snapshot().alice, FUNDS);
        fs::write(dir.path().join("block"), "foreign").unwrap();
        assert_eq!(lab.rescan(), Err(Failure::InvalidBlock));
    }
}
