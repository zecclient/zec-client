use crate::{
    batch::{Batch, state_on},
    source::{MAX_BATCH, Result, Source, network_for},
};
use prost::Message;
use rand::rngs::ThreadRng;
use rusqlite::{Connection, OpenFlags, params};
use secrecy::SecretVec;
use serde::Serialize;
use std::path::Path;
use zcash_client_backend::{
    data_api::{
        AccountBirthday, WalletRead, WalletWrite, chain::scan_cached_blocks,
        wallet::ConfirmationsPolicy,
    },
    proto::service::TreeState,
};
use zcash_client_sqlite::{WalletDb, util::SystemClock, wallet::init::init_wallet_db};
use zcash_keys::keys::UnifiedAddressRequest;
use zcash_protocol::consensus::Network;

pub(crate) type Db = WalletDb<Connection, Network, SystemClock, ThreadRng>;
const DB: &str = "cannot read wallet database";
const CHECKPOINT: &str = "checkpoint mismatch";
const FORK: &str = "source disagrees with saved chain";
const FILE: &str = "view.sqlite3";

#[derive(Serialize, Debug)]
#[serde(rename_all = "camelCase")]
pub struct Snapshot {
    pub address: String,
    pub birthday: u32,
    pub scanned: Option<u32>,
    pub tip: Option<u32>,
    pub total: u64,
    pub last_receive: Option<u32>,
    pub spendable: u64,
    pub last_source: String,
}

pub struct Ledger {
    pub(crate) db: Db,
    pub(crate) network: Network,
    checkpoint: TreeState,
    last_source: String,
}

#[derive(Serialize)]
pub struct Activity {
    txid: String,
    height: u32,
    delta: i64,
    confirmations: u32,
}

fn checkpoint(conn: &Connection) -> Result<(TreeState, String)> {
    let (raw, source): (Vec<u8>, String) = conn
        .query_row(
            "SELECT tree, source FROM ext_sync ORDER BY height DESC LIMIT 1",
            [],
            |row| Ok((row.get(0)?, row.get(1)?)),
        )
        .map_err(|_| DB)?;
    Ok((TreeState::decode(raw.as_slice()).map_err(|_| DB)?, source))
}

impl Ledger {
    pub fn initialize(folder: &Path, seed: &SecretVec<u8>, origin: &TreeState) -> Result<Self> {
        let network = network_for(origin)?;
        let birthday = AccountBirthday::from_parts(state_on(origin, network)?, None);
        let path = folder.join(FILE);
        if path.exists() {
            return Err("profile already exists");
        }
        let mut db =
            WalletDb::for_path(&path, network, SystemClock, rand::rng()).map_err(|_| DB)?;
        init_wallet_db(&mut db, None).map_err(|_| "cannot initialize wallet")?;
        let (id, _) = db
            .create_account(crate::source::chain(network), seed, &birthday, None)
            .map_err(|_| "cannot create account")?;
        if !db.validate_seed(id, seed).map_err(|_| DB)? {
            return Err("account verification failed");
        }
        let conn = Connection::open(&path).map_err(|_| DB)?;
        conn.execute("CREATE TABLE ext_sync(height INTEGER PRIMARY KEY, tree BLOB NOT NULL, source TEXT NOT NULL)",[]).map_err(|_|DB)?;
        conn.execute(
            "INSERT INTO ext_sync VALUES(?1,?2,'')",
            params![origin.height, origin.encode_to_vec()],
        )
        .map_err(|_| DB)?;
        Ok(Self {
            db,
            network,
            checkpoint: origin.clone(),
            last_source: String::new(),
        })
    }

    pub fn open(folder: &Path) -> Result<Self> {
        Self::open_on(folder, Network::TestNetwork)
    }
    pub fn open_on(folder: &Path, network: Network) -> Result<Self> {
        let path = folder.join(FILE);
        let conn = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_WRITE)
            .map_err(|_| "profile unavailable")?;
        let (checkpoint, last_source) = checkpoint(&conn)?;
        if network_for(&checkpoint)? != network {
            return Err("wrong wallet network");
        }
        rusqlite::vtab::array::load_module(&conn).map_err(|_| DB)?;
        let db = WalletDb::from_connection(conn, network, SystemClock, rand::rng());
        let ledger = Self {
            db,
            network,
            checkpoint,
            last_source,
        };
        ledger.checked_height()?;
        Ok(ledger)
    }

    pub(crate) fn verify_seed(&self, seed: &SecretVec<u8>) -> Result<()> {
        let ids = self.db.get_account_ids().map_err(|_| DB)?;
        let [account] = ids.as_slice() else {
            return Err(DB);
        };
        if !self.db.validate_seed(*account, seed).map_err(|_| DB)? {
            return Err("wrong wallet backup");
        }
        Ok(())
    }

    pub(crate) fn checked_height(&self) -> Result<u32> {
        let prior = state_on(&self.checkpoint, self.network)?;
        let height = prior.block_height();
        match self.db.block_fully_scanned().map_err(|_| DB)? {
            Some(meta)
                if meta.block_height() == height && meta.block_hash() == prior.block_hash() =>
            {
                Ok(height.into())
            }
            None if self.db.get_wallet_birthday().map_err(|_| DB)? == Some(height + 1) => {
                Ok(height.into())
            }
            _ => Err(CHECKPOINT),
        }
    }

    pub fn snapshot(&mut self) -> Result<Snapshot> {
        let keys = self.db.get_unified_full_viewing_keys().map_err(|_| DB)?;
        if keys.len() != 1 {
            return Err(DB);
        }
        let (id, key) = keys.iter().next().ok_or(DB)?;
        let (address, _) = key
            .default_address(UnifiedAddressRequest::ORCHARD)
            .map_err(|_| "cannot derive receiver")?;
        let birthday = self
            .db
            .get_wallet_birthday()
            .map_err(|_| DB)?
            .ok_or(DB)?
            .into();
        let scanned = self
            .db
            .block_fully_scanned()
            .map_err(|_| DB)?
            .map(|m| m.block_height().into());
        let summary = self
            .db
            .get_wallet_summary(ConfirmationsPolicy::default())
            .map_err(|_| DB)?;
        let balance = summary.as_ref().and_then(|s| s.account_balances().get(id));
        let tip = self.db.chain_height().map_err(|_| DB)?.map(u32::from);
        // A reorg moves a received note back to pending in the SDK. Only show
        // net effects mined on the scanned branch of this single-account wallet.
        let (total, last_receive): (u64, Option<u32>) = self
            .db
            .transactionally_with_extension(|_, ext| {
                ext.query_row(
                    "SELECT COALESCE(SUM(account_balance_delta),0),
                          MAX(CASE WHEN account_balance_delta>0 THEN mined_height END)
                          FROM v_transactions WHERE mined_height<=?1",
                    [scanned],
                    |r| Ok((r.get(0)?, r.get(1)?)),
                )
            })
            .map_err(|_| DB)?;
        let spendable = if scanned.is_some() && scanned == tip {
            balance.map_or(0, |b| b.spendable_value().into_u64())
        } else {
            0
        };
        if spendable > total {
            return Err("inconsistent mined balance");
        }
        Ok(Snapshot {
            address: address.encode(&self.network),
            birthday,
            scanned,
            tip,
            total,
            last_receive,
            spendable,
            last_source: self.last_source.clone(),
        })
    }

    // Fetch a full transaction only for a receipt selected from local history.
    // Decrypt in memory. No memo content is written to the history database.
    pub(crate) async fn read_memo(
        &self,
        folder: &Path,
        txid: &str,
        port: u16,
        allow: Option<&str>,
    ) -> Result<Vec<String>> {
        use zcash_client_backend::{TransferType, decrypt_transaction};
        use zcash_protocol::memo::Memo;
        let receipt = self
            .recent(folder)?
            .into_iter()
            .find(|row| row.txid == txid && row.delta > 0)
            .ok_or("choose a recent incoming transaction")?;
        let tip = self.checked_height()?;
        let mut source = Source::connect_on(self.network, port, allow).await?;
        let tx = source.transaction(txid, receipt.height).await?;
        let keys = self.db.get_unified_full_viewing_keys().map_err(|_| DB)?;
        let decrypted = decrypt_transaction(
            &self.network,
            Some(receipt.height.into()),
            Some(tip.into()),
            &tx,
            &keys,
        );
        Ok(decrypted
            .orchard_outputs()
            .iter()
            .chain(decrypted.ironwood_outputs())
            .filter(|note| note.transfer_type() == TransferType::Incoming)
            .filter_map(|note| match Memo::try_from(note.memo()) {
                Ok(Memo::Text(text)) => Some(text.to_string()),
                _ => None,
            })
            .take(8)
            .collect())
    }

    pub(crate) fn recent(&self, folder: &Path) -> Result<Vec<Activity>> {
        let tip = self.checked_height()?;
        let conn = Connection::open_with_flags(folder.join(FILE), OpenFlags::SQLITE_OPEN_READ_ONLY)
            .map_err(|_| DB)?;
        let mut stmt = conn
            .prepare(
                "SELECT txid, mined_height, account_balance_delta
                 FROM v_transactions WHERE mined_height <= ?1
                 ORDER BY mined_height DESC, txid LIMIT 25",
            )
            .map_err(|_| DB)?;
        stmt.query_map([tip], |r| {
            let txid = zcash_primitives::transaction::TxId::from_bytes(r.get(0)?).to_string();
            let height: u32 = r.get(1)?;
            Ok(Activity {
                txid,
                height,
                delta: r.get(2)?,
                confirmations: tip - height + 1,
            })
        })
        .map_err(|_| DB)?
        .collect::<rusqlite::Result<Vec<_>>>()
        .map_err(|_| DB)
    }

    pub fn apply(
        &mut self,
        batch: &Batch,
        end: TreeState,
        tip: u32,
        source: &str,
        rewind: Option<&TreeState>,
    ) -> Result<()> {
        let current = self.checked_height()?;
        if tip < current || end.height > u64::from(tip) || end.height < u64::from(current) {
            return Err("source is behind");
        }
        let prior = state_on(rewind.unwrap_or(&self.checkpoint), self.network)?;
        let height = prior.block_height();
        if rewind.is_some()
            && (u32::from(height) >= current || current - u32::from(height) > MAX_BATCH)
        {
            return Err(FORK);
        }
        batch.verify(&prior, &state_on(&end, self.network)?)?;
        self.db
            .transactionally_with_extension(
                |db, ext| -> std::result::Result<(), Box<dyn std::error::Error>> {
                    if rewind.is_some() {
                        db.truncate_to_chain_state(prior.clone())?;
                        ext.execute("DELETE FROM ext_sync WHERE height>?1", [u32::from(height)])?;
                    }
                    db.update_chain_tip(tip.into())?;
                    let count = batch.0.len();
                    scan_cached_blocks(&self.network, batch, db, height + 1, &prior, count)?;
                    let meta = db.block_fully_scanned()?.ok_or(CHECKPOINT)?;
                    if u64::from(u32::from(meta.block_height())) != end.height
                        || meta.block_hash().0 != batch.0[count - 1].hash[..]
                    {
                        return Err(CHECKPOINT.into());
                    }
                    ext.execute(
                        "INSERT INTO ext_sync VALUES(?1,?2,?3)",
                        params![end.height, end.encode_to_vec(), source],
                    )?;
                    ext.execute(
                        "DELETE FROM ext_sync WHERE height<?1",
                        [end.height.saturating_sub(MAX_BATCH.into())],
                    )?;
                    Ok(())
                },
            )
            .map_err(|_| "scan failed, saved state unchanged")?;
        self.checkpoint = end;
        self.last_source = source.into();
        Ok(())
    }

    pub async fn sync(&mut self, folder: &Path, source: &mut Source, repair: bool) -> Result<u32> {
        if source.network != self.network {
            return Err("wrong wallet network");
        }
        let height = self.checked_height()?;
        let tip = source.tip;
        if tip < height
            || self
                .db
                .chain_height()
                .map_err(|_| DB)?
                .is_some_and(|saved| u32::from(saved) > tip)
        {
            return Err("source is behind");
        }
        let remote = source.tree(height).await?;
        let mut rewind = None;
        if !same_chain(&self.checkpoint, &remote)? {
            if !repair {
                return Err(FORK);
            }
            let saved = {
                let conn = Connection::open_with_flags(
                    folder.join(FILE),
                    OpenFlags::SQLITE_OPEN_READ_ONLY,
                )
                .map_err(|_| DB)?;
                let mut stmt = conn
                    .prepare(
                        "SELECT tree FROM ext_sync WHERE height<?1 ORDER BY height DESC LIMIT 8",
                    )
                    .map_err(|_| DB)?;
                stmt.query_map([height], |r| r.get::<_, Vec<u8>>(0))
                    .map_err(|_| DB)?
                    .collect::<std::result::Result<Vec<_>, _>>()
                    .map_err(|_| DB)?
            };
            for bytes in saved {
                let local = TreeState::decode(bytes.as_slice()).map_err(|_| DB)?;
                if same_chain(&local, &source.tree(local.height as u32).await?)? {
                    rewind = Some(local);
                    break;
                }
            }
            if rewind.is_none() {
                return Err("no recent shared checkpoint");
            }
        } else if height == tip {
            return Ok(0);
        }
        let start = rewind.as_ref().map_or(height, |t| t.height as u32) + 1;
        let end = tip.min(start.saturating_add(MAX_BATCH - 1));
        let after = source.tree(end).await?;
        let batch = Batch(source.range(start, end).await?);
        self.apply(&batch, after, tip, &source.name, rewind.as_ref())?;
        Ok(end - start + 1)
    }
}

fn same_chain(a: &TreeState, b: &TreeState) -> Result<bool> {
    let net = network_for(a)?;
    let a = state_on(a, net)?;
    let b = state_on(b, net)?;
    Ok(a.block_height() == b.block_height()
        && a.block_hash() == b.block_hash()
        && a.final_sapling_tree() == b.final_sapling_tree()
        && a.final_orchard_tree() == b.final_orchard_tree()
        && a.final_ironwood_tree() == b.final_ironwood_tree())
}
