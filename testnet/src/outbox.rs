use crate::{
    ledger::Ledger,
    payment::Review,
    source::{Result, Source, chain},
};
use rusqlite::{Connection, TransactionBehavior, params};
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::{fs::File, path::Path};
use zcash_client_backend::data_api::WalletRead;
use zcash_primitives::transaction::{Transaction, TxId};
use zcash_protocol::consensus::{BranchId, Network};

const IO: &str = "cannot access saved payments";
const MISMATCH: &str = "saved payment verification failed";
const LOCKED: &str = "a payment is still pending, sync before another send";

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Status {
    pub review: Review,
    pub state: &'static str,
    pub mined: Option<u32>,
    pub confirmations: u32,
}

pub struct Outbox {
    _lock: File,
    db: Connection,
    network: Network,
}

impl Outbox {
    pub fn open(root: &Path, network: Network, address: &str) -> Result<Self> {
        // All local restores of this account share a single signed outbox.
        let id = hex::encode(Sha256::digest(address.as_bytes()));
        let lock = File::options()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(root.join(format!("outgoing-{id}.lock")))
            .map_err(|_| IO)?;
        lock.try_lock()
            .map_err(|_| "wallet is in use by another profile")?;
        let db = Connection::open(root.join(format!("outgoing-{id}.sqlite3"))).map_err(|_| IO)?;
        db.execute_batch("PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS payments (
                id INTEGER PRIMARY KEY, txid TEXT UNIQUE NOT NULL, review TEXT NOT NULL,
                bytes BLOB NOT NULL, state TEXT NOT NULL CHECK (state IN ('signed','uncertain','submitted'))
            );
            CREATE INDEX IF NOT EXISTS payments_expiry ON payments(json_extract(review,'$.expiry'));
            CREATE TABLE IF NOT EXISTS integrity (txid TEXT PRIMARY KEY, digest BLOB NOT NULL)
            ").map_err(|_|IO)?;
        Ok(Self {
            db,
            network,
            _lock: lock,
        })
    }

    pub fn latest(&self, ledger: &Ledger) -> Result<Option<Status>> {
        let height = ledger.checked_height()?;
        // A rollback can unmine several payments. A newer mined payment cannot
        // release the reservation held by an older unconfirmed spend.
        let mut stmt = self
            .db
            .prepare("SELECT txid,review,state FROM payments
                      WHERE json_extract(review,'$.expiry') > ?1 OR id=(SELECT MAX(id) FROM payments)
                      ORDER BY id DESC")
            .map_err(|_| IO)?;
        let mut rows = stmt.query([height]).map_err(|_| IO)?;
        let mut latest = None;
        while let Some(row) = rows.next().map_err(|_| IO)? {
            let current = self.status(ledger, height, row)?;
            if !matches!(current.state, "mined" | "expired") {
                return Ok(Some(current));
            }
            latest.get_or_insert(current);
        }
        Ok(latest)
    }

    fn status(&self, ledger: &Ledger, height: u32, row: &rusqlite::Row<'_>) -> Result<Status> {
        let id: String = row.get(0).map_err(|_| IO)?;
        let raw: String = row.get(1).map_err(|_| IO)?;
        let status: String = row.get(2).map_err(|_| IO)?;
        let review: Review = serde_json::from_str(&raw).map_err(|_| MISMATCH)?;
        if review.txid != id
            || review.network != chain(self.network)
            || ledger.network != self.network
        {
            return Err(MISMATCH);
        }
        let txid = TxId::from_hex(&id).map_err(|_| MISMATCH)?;
        let mined = ledger
            .db
            .get_tx_height(txid)
            .map_err(|_| IO)?
            .map(u32::from);
        let state = if mined.is_some() {
            "mined"
        } else if height >= review.expiry {
            "expired"
        } else {
            match status.as_str() {
                "signed" => "signed",
                "uncertain" => "uncertain",
                "submitted" => "submitted",
                _ => return Err(MISMATCH),
            }
        };
        let confirmations = mined.filter(|h| *h <= height).map_or(0, |h| height - h + 1);
        Ok(Status {
            review,
            state,
            mined,
            confirmations,
        })
    }

    pub fn available(&self, ledger: &Ledger) -> Result<()> {
        if let Some(last) = self.latest(ledger)? {
            // Restores or a branch rollback must scan past an already finalized payment
            // before a second one may be built.
            if !matches!(last.state, "mined" | "expired") {
                return Err(LOCKED);
            }
        }
        Ok(())
    }

    pub fn save(&mut self, review: &Review, bytes: &[u8]) -> Result<()> {
        crate::payment::check_deadline(self.network, review.purchase)?;
        validate(review, bytes, self.network)?;
        let json = serde_json::to_string(review).map_err(|_| IO)?;
        let tx = self
            .db
            .transaction_with_behavior(TransactionBehavior::Immediate)
            .map_err(|_| IO)?;
        tx.execute(
            "INSERT INTO payments(txid,review,bytes,state) VALUES(?1,?2,?3,'signed')",
            params![review.txid, json, bytes],
        )
        .map_err(|_| IO)?;
        // The txid does not cover authorizing data. Include the complete proof,
        // signatures and local review in the corruption check for resubmission.
        let digest = checksum(&json, bytes);
        tx.execute(
            "INSERT INTO integrity(txid,digest) VALUES(?1,?2)",
            params![review.txid, digest],
        )
        .map_err(|_| IO)?;
        tx.commit().map_err(|_| IO)?;
        Ok(())
    }

    pub async fn broadcast(
        &self,
        ledger: &Ledger,
        source: &mut Source,
        requested: &str,
        retry: bool,
    ) -> Result<()> {
        let bytes = self.reserve(ledger, source.network, source.tip, requested, retry)?;
        source.submit(bytes).await?;
        self.submitted(requested)
    }

    pub(crate) fn reserve(
        &self,
        ledger: &Ledger,
        network: Network,
        tip: u32,
        requested: &str,
        retry: bool,
    ) -> Result<Vec<u8>> {
        let last = self.latest(ledger)?.ok_or("no signed payment")?;
        let review = &last.review;
        if network != self.network || requested != review.txid {
            return Err(MISMATCH);
        }
        if last.state != "signed" && !(retry && matches!(last.state, "uncertain" | "submitted")) {
            return Err("payment is finalized or requires explicit retry");
        }
        if retry && last.state == "signed" {
            return Err("payment was never submitted");
        }
        if tip != ledger.checked_height()? || tip + 1 < review.target || tip + 1 >= review.expiry {
            return Err("sync required or payment expired");
        }
        let (bytes, digest): (Vec<u8>, [u8; 32]) = self
            .db
            .query_row(
                "SELECT bytes,digest FROM payments JOIN integrity USING(txid) WHERE txid=?1",
                [requested],
                |r| Ok((r.get(0)?, r.get(1)?)),
            )
            .map_err(|_| IO)?;
        if checksum(&serde_json::to_string(review).map_err(|_| IO)?, &bytes) != digest {
            return Err(MISMATCH);
        }
        crate::payment::check_deadline(self.network, review.purchase)?;
        validate(review, &bytes, self.network)?;
        // The state is durable before writing to the network. An interrupted request
        // can only be retried explicitly with the same transaction bytes.
        if self
            .db
            .execute(
                "UPDATE payments SET state='uncertain' WHERE txid=?1 AND state=?2",
                params![requested, last.state],
            )
            .map_err(|_| IO)?
            != 1
        {
            return Err(MISMATCH);
        }
        Ok(bytes)
    }
    pub(crate) fn submitted(&self, requested: &str) -> Result<()> {
        if self
            .db
            .execute(
                "UPDATE payments SET state='submitted' WHERE txid=?1 AND state='uncertain'",
                [requested],
            )
            .map_err(|_| IO)?
            != 1
        {
            return Err(MISMATCH);
        }
        Ok(())
    }
}

fn checksum(review: &str, bytes: &[u8]) -> [u8; 32] {
    Sha256::new()
        .chain_update(review.as_bytes())
        .chain_update([0])
        .chain_update(bytes)
        .finalize()
        .into()
}

fn validate(review: &Review, bytes: &[u8], network: Network) -> Result<()> {
    if review.network != chain(network)
        || bytes.is_empty()
        || bytes.len() > 2_000_000
        || review.fee == 0
        || review.fee > crate::payment::MAX_FEE
        || review.amount == 0
        || review.change == 0
        || !(1..=2).contains(&review.inputs)
        || review
            .target
            .checked_add(zcash_protocol::consensus::default_tx_expiry_delta(
                BranchId::Nu8,
            ))
            != Some(review.expiry)
    {
        return Err(MISMATCH);
    }
    let mut input = bytes;
    let tx = Transaction::read(&mut input, BranchId::Nu8).map_err(|_| MISMATCH)?;
    tx.check_v7_contextual_rules(&network, review.target.into())
        .map_err(|_| MISMATCH)?;
    if !input.is_empty()
        || tx.txid().to_string() != review.txid
        || u32::from(tx.expiry_height()) != review.expiry
        || tx.fee_amount().map(|value| value.into_u64()) != Some(review.fee)
    {
        return Err(MISMATCH);
    }
    Ok(())
}
