use crate::{
    ledger::Ledger,
    recovery,
    source::{Result, Source},
};
use secrecy::SecretVec;
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{self, File},
    io::Write,
    path::Path,
};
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
}

impl Drop for Request {
    fn drop(&mut self) {
        self.password.zeroize()
    }
}
const IO: &str = "profile storage unavailable";
const BACKUP: &str = "recovery.age";
fn valid(name: &str) -> bool {
    (1..=32).contains(&name.len())
        && name
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
}

pub async fn execute(root: &Path, input: &[u8]) -> Result<Value> {
    let mut request: Request = serde_json::from_slice(input).map_err(|_| "invalid request")?;
    if !valid(&request.profile) {
        return Err("use 1 to 32 letters, digits, dashes or underscores");
    }
    let name = request.profile.to_ascii_lowercase();
    let port = request.port.unwrap_or(9067);
    let allow = request.allow_once.as_deref();
    let dir = root.join(format!("profile-{name}"));
    let op = request.op.as_str();
    let new = matches!(op, "create" | "restore");
    if !matches!(
        op,
        "sync" | "repair" | "status" | "export" | "create" | "restore"
    ) || (!new && request.password.is_some())
        || (op != "restore" && request.backup.is_some())
        || (!matches!(op, "create" | "sync" | "repair") && allow.is_some())
    {
        return Err("invalid operation");
    }
    fs::create_dir_all(root).map_err(|_| IO)?;
    let lock = File::options()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(root.join(format!("profile-{name}.lock")))
        .map_err(|_| IO)?;
    lock.try_lock().map_err(|_| "profile busy")?;
    let mut result = json!({"ok":true,"profile":name,"network":"test","source":null,"blocks":0});
    if new {
        if dir.exists() {
            return Err("profile already exists");
        }
        let pass = recovery::password(request.password.take().ok_or("passphrase required")?)?;
        let (seed, tree, bytes, source) = if op == "create" {
            let mut source = Source::connect(port, allow).await?;
            let from = source.tip - 64;
            let tree = source.tree(from).await?;
            crate::batch::state(&tree)?;
            let mut bytes = vec![0u8; 32];
            rand::fill(bytes.as_mut_slice());
            let seed = SecretVec::new(bytes);
            let encrypted = recovery::seal(&seed, &tree, pass)?;
            (seed, tree, encrypted, Some(source))
        } else {
            let bytes = hex::decode(request.backup.as_deref().ok_or("backup required")?)
                .map_err(|_| "invalid backup")?;
            let (seed, tree) = recovery::open(
                &bytes,
                pass,
                zcash_protocol::consensus::Network::TestNetwork,
            )?;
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
        drop(ledger);
        fs::rename(stage.path(), &dir).map_err(|_| IO)?;
    } else {
        let mut ledger = Ledger::open(&dir)?;
        if op == "sync" || op == "repair" {
            let mut source = Source::connect(port, allow).await?;
            result["blocks"] = ledger.sync(&dir, &mut source, op == "repair").await?.into();
            result["source"] = source.name.into();
        } else if op == "export" {
            let path = dir.join(BACKUP);
            if path.metadata().map_err(|_| IO)?.len() > recovery::LIMIT as u64 {
                return Err(IO);
            }
            let bytes = fs::read(path).map_err(|_| IO)?;
            if !bytes.starts_with(b"age-encryption.org/v1\n") {
                return Err(IO);
            }
            result["backup"] = hex::encode(bytes).into();
        }
        result["wallet"] = json!(ledger.snapshot()?);
    }
    Ok(result)
}
