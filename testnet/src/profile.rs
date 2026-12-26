use crate::{
    ledger::Ledger,
    recovery,
    source::{Result, Source},
};
use crate::{outbox::Outbox, payment::Review};
use secrecy::SecretVec;
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{self, File},
    io::{Read, Write},
    path::Path,
};
use zcash_protocol::consensus::Network;
use zeroize::Zeroize;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Request {
    op: String,
    profile: String,
    port: Option<u16>,
    allow_once: Option<String>,
    password: Option<String>,
    backup: Option<String>,
    recipient: Option<String>,
    purchase: Option<crate::payment::Purchase>,
    amount: Option<u64>,
    txid: Option<String>,
}

impl Drop for Request {
    fn drop(&mut self) {
        self.password.zeroize()
    }
}
const IO: &str = "profile storage unavailable";
const BACKUP: &str = "recovery.age";

fn read_backup(dir: &Path) -> Result<Vec<u8>> {
    let file = File::open(dir.join(BACKUP)).map_err(|_| IO)?;
    let mut bytes = Vec::new();
    file.take(recovery::LIMIT as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| IO)?;
    if bytes.len() > recovery::LIMIT || !bytes.starts_with(b"age-encryption.org/v1\n") {
        return Err(IO);
    }
    Ok(bytes)
}

#[cfg(windows)]
fn storage_root(root: &Path) -> Result<std::path::PathBuf> {
    use std::path::{Component, Prefix};

    // SQLite needs extended paths even if only the payment filename exceeds
    // MAX_PATH. Preserve the logical directory when Windows redirects app data.
    let path = std::path::absolute(root).map_err(|_| IO)?;
    let Some(Component::Prefix(prefix)) = path.components().next() else {
        return Err(IO);
    };
    let text = path.to_str().ok_or(IO)?;
    match prefix.kind() {
        Prefix::Disk(_) => Ok(format!(r"\\?\{text}").into()),
        Prefix::UNC(..) => Ok(format!(r"\\?\UNC\{}", &text[2..]).into()),
        _ => Ok(path),
    }
}

fn valid(name: &str) -> bool {
    (1..=32).contains(&name.len())
        && name
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
}

pub async fn execute(root: &Path, input: &[u8]) -> Result<Value> {
    execute_on(root, input, Network::TestNetwork, None).await
}
pub type Approval = fn(&Review) -> Result<(Review, String)>;
pub async fn execute_on(
    root: &Path,
    input: &[u8],
    network: Network,
    approval: Option<Approval>,
) -> Result<Value> {
    let mut request: Request = serde_json::from_slice(input).map_err(|_| "invalid request")?;
    if !valid(&request.profile) {
        return Err("use 1 to 32 letters, digits, dashes or underscores");
    }
    let name = request.profile.to_ascii_lowercase();
    let port = request.port.unwrap_or(9067);
    let allow = request.allow_once.as_deref();
    let op = request.op.as_str();
    let new = matches!(op, "create" | "restore");
    let send = matches!(op, "broadcast" | "retry");
    if !matches!(
        op,
        "sync"
            | "repair"
            | "status"
            | "open"
            | "export"
            | "memo"
            | "create"
            | "restore"
            | "review"
            | "broadcast"
            | "retry"
    ) || (!new && op != "open" && request.password.is_some())
        || (op != "restore" && request.backup.is_some())
        || (!matches!(
            op,
            "create" | "sync" | "repair" | "broadcast" | "retry" | "memo"
        ) && allow.is_some())
        || (op == "review") != request.amount.is_some()
        || (op == "review") != request.recipient.is_some()
        || (op != "review" && request.purchase.is_some())
        || (send || op == "memo") != request.txid.is_some()
    {
        return Err("invalid operation");
    }
    #[cfg(windows)]
    let root: &Path = &storage_root(root)?;
    fs::create_dir_all(root).map_err(|_| IO)?;
    let dir = root.join(format!("profile-{name}"));
    let lock = File::options()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(root.join(format!("profile-{name}.lock")))
        .map_err(|_| IO)?;
    lock.try_lock().map_err(|_| "profile busy")?;
    let mut result = json!({"ok":true,"profile":name,"network":crate::source::chain(network),"source":null,"blocks":0,"payment":null});
    if new {
        if dir.exists() {
            return Err("profile already exists");
        }
        let pass = recovery::password(request.password.take().ok_or("passphrase required")?)?;
        let (seed, tree, bytes, source) = if op == "create" {
            let mut source = Source::connect_on(network, port, allow).await?;
            let from = source.tip - 64;
            let tree = source.tree(from).await?;
            crate::batch::state_on(&tree, network)?;
            let mut bytes = vec![0u8; 32];
            rand::fill(bytes.as_mut_slice());
            let seed = SecretVec::new(bytes);
            let encrypted = recovery::seal(&seed, &tree, pass)?;
            (seed, tree, encrypted, Some(source))
        } else {
            let bytes = hex::decode(request.backup.as_deref().ok_or("backup required")?)
                .map_err(|_| "invalid backup")?;
            let (seed, tree) = recovery::open(&bytes, pass, network)?;
            (seed, tree, bytes, None)
        };
        let stage = tempfile::Builder::new()
            .prefix("import-")
            .tempdir_in(root)
            .map_err(|_| IO)?;
        let mut file = File::create_new(stage.path().join(BACKUP)).map_err(|_| IO)?;
        file.write_all(&bytes)
            .and_then(|()| file.sync_all())
            .map_err(|_| IO)?;
        drop(file);
        let mut ledger = Ledger::initialize(stage.path(), &seed, &tree)?;
        drop(seed);
        if let Some(mut source) = source {
            result["blocks"] = ledger.sync(stage.path(), &mut source, false).await?.into();
            result["source"] = source.name.into();
        }
        result["wallet"] = json!(ledger.snapshot()?);
        result["history"] = json!(ledger.recent(stage.path())?);
        drop(ledger);
        fs::rename(stage.path(), &dir).map_err(|_| IO)?;
    } else {
        let mut ledger = Ledger::open_on(&dir, network)?;
        if op == "open" {
            let pass = recovery::password(request.password.take().ok_or("passphrase required")?)?;
            let (seed, _) = recovery::open(&read_backup(&dir)?, pass, network)?;
            ledger.verify_seed(&seed)?;
        }
        if op == "memo" {
            let id = request.txid.as_deref().ok_or("payment ID required")?;
            result["memos"] = json!(ledger.read_memo(&dir, id, port, allow).await?);
            return Ok(result);
        }
        let initial = ledger.snapshot()?;
        let mut outbox = Outbox::open(root, network, &initial.address)?;
        if op == "sync" || op == "repair" || send {
            if send {
                let last = outbox.latest(&ledger)?.ok_or("no signed payment")?;
                if request.txid.as_deref() != Some(last.review.txid.as_str()) {
                    return Err("wrong payment ID");
                }
            }
            let mut source = Source::connect_on(network, port, allow).await?;
            result["blocks"] = ledger.sync(&dir, &mut source, op == "repair").await?.into();
            if send {
                outbox
                    .broadcast(
                        &ledger,
                        &mut source,
                        request.txid.as_deref().ok_or("payment ID required")?,
                        op == "retry",
                    )
                    .await?;
            }
            result["source"] = source.name.into();
        } else if op == "review" {
            outbox.available(&ledger)?;
            crate::payment::check_deadline(network, request.purchase)?;
            let mut plan = ledger.plan(
                request.recipient.as_deref().ok_or("address required")?,
                request.amount.ok_or("amount required")?,
            )?;
            plan.purchase = request.purchase;
            let review = plan.review()?;
            let Some(confirm) = approval else {
                return Ok(json!({"ok":true,"review":review}));
            };
            let (approved, password) = confirm(&review)?;
            let password = recovery::password(password)?;
            if approved != review {
                return Err("approval changed");
            }
            let encrypted = read_backup(&dir)?;
            let (seed, _) = recovery::open(&encrypted, password, network)?;
            outbox.available(&ledger)?;
            let bytes = plan.sign(&ledger, &approved, &seed)?;
            drop(seed);
            outbox.save(&approved, &bytes)?;
        } else if op == "export" {
            result["backup"] = hex::encode(read_backup(&dir)?).into();
        }
        let mut snapshot = if matches!(op, "open" | "status" | "export" | "review") {
            initial
        } else {
            ledger.snapshot()?
        };
        let pending = outbox.latest(&ledger)?;
        if pending
            .as_ref()
            .is_some_and(|p| !matches!(p.state, "mined" | "expired"))
        {
            snapshot.spendable = 0
        }
        result["wallet"] = json!(snapshot);
        result["history"] = json!(ledger.recent(&dir)?);
        result["payment"] = json!(pending);
    }
    Ok(result)
}

#[cfg(windows)]
#[test]
fn storage_paths_preserve_drive_and_share_roots() {
    for (input, expected) in [
        (r"C:/data/./profiles", r"\\?\C:\data\profiles"),
        (r"\\server\share\profiles", r"\\?\UNC\server\share\profiles"),
    ] {
        let root = storage_root(Path::new(input)).unwrap();
        assert_eq!(root, Path::new(expected));
        assert_eq!(storage_root(&root).unwrap(), root);
    }
}
