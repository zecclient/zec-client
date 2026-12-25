//! Local line protocol. Payment arguments are accepted only on standard input.
use serde_json::{Value, json};
use std::{
    env,
    fs::{self, File},
    io::{self, BufRead, Read, Write},
    path::{Path, PathBuf},
};
use zec_core::review::Refusal;
use zec_lab::{
    Failure, Lab,
    source::{Checkpoint, Connection, LIGHT, read_tip},
};
use zec_regtest::{FEE_CAP, HEIGHT, journal::Error};

const VERSION: &str = env!("CARGO_PKG_VERSION");
const HELP: &str = "ZEC Client | offline regtest lab\nCommands on stdin\n  status\n  review 0.02 [fee_cap_zats]\n  request <regtest_zip321_uri> [fee_cap_zats]\n  approve <reviewed_txid>\n  cancel\n  confirm\n  rescan\n  rollback\n  outage\n  wait\n  allow lab-light\n  local\n  new\n  open <session>\n  quit\nOne synthetic input per session. There is no broadcast or mainnet mode.";

struct Client {
    root: PathBuf,
    _lease: File,
    id: u64,
    lab: Result<Lab, Failure>,
    connection: Connection,
}

fn active(root: &Path) -> Result<u64, Failure> {
    let p = root.join("active");
    if !p.try_exists()? {
        return Ok(1);
    }
    if fs::metadata(&p)?.len() > 20 {
        return Err(Failure::Storage);
    }
    fs::read_to_string(p)?.parse().map_err(|_| Failure::Storage)
}

fn emit(item: Value) {
    println!("{item}");
    let _ = io::stdout().flush();
}

fn failure(error: Failure) -> Value {
    json!({"event":"error","reason":format!("{error:?}")})
}

impl Client {
    fn open() -> Result<Self, Failure> {
        let root = env::var_os("ZEC_LAB_HOME")
            .map(PathBuf::from)
            .or_else(|| {
                env::var_os("LOCALAPPDATA")
                    .map(|p| PathBuf::from(p).join("ZecClient").join("Regtest"))
            })
            .ok_or(Failure::Storage)?;
        fs::create_dir_all(&root)?;
        let lease = File::options()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .open(root.join("session.lock"))?;
        lease
            .try_lock()
            .map_err(|_| Failure::Journal(Error::Busy))?;
        let id = active(&root)?;
        let lab = Lab::open(&root.join(id.to_string()));
        Ok(Self {
            root,
            id,
            lab,
            _lease: lease,
            connection: Connection::default(),
        })
    }

    fn switch(&mut self, id: Option<u64>) -> Result<(), Failure> {
        let chosen = if let Some(id) = id {
            if id == self.id {
                return Ok(());
            }
            if id == 0 || !self.root.join(id.to_string()).is_dir() {
                return Err(Failure::Storage);
            }
            id
        } else {
            let next = fs::read_dir(&self.root)?
                .filter_map(|entry| entry.ok()?.file_name().to_str()?.parse::<u64>().ok())
                .max()
                .unwrap_or(0)
                .checked_add(1)
                .ok_or(Failure::Storage)?;
            fs::create_dir(self.root.join(next.to_string()))?;
            next
        };
        let replacement = Lab::open(&self.root.join(chosen.to_string()))?;
        let tmp = self.root.join("active.tmp");
        let mut f = File::create(&tmp)?;
        write!(f, "{chosen}")?;
        f.sync_all()?;
        drop(f);
        fs::rename(tmp, self.root.join("active"))?;
        self.id = chosen;
        self.lab = Ok(replacement);
        self.connection = Connection::default();
        Ok(())
    }

    fn command(&mut self, line: &str) -> Result<Value, Failure> {
        let args: Vec<_> = line.split_ascii_whitespace().collect();
        match args.as_slice() {
            ["new"] => self.switch(None)?,
            ["open", id] => self.switch(Some(id.parse().map_err(|_| Failure::Storage)?))?,
            ["help"] => return Ok(json!({"event":"help","usage":HELP})),
            _ => (),
        }
        let lab = self.lab.as_mut().map_err(|e| e.clone())?;
        let mut receipt = None;
        let st = lab.snapshot();
        let expected = Checkpoint::lab(st.height, st.transfer.as_ref().map(|(id, _)| id.as_str()));
        // Source drills share the same simulated chain tip. The synthetic light
        // server is lazy and receives only the public height and included ID.
        let connection = &mut self.connection;
        if matches!(
            args.first(),
            Some(&("approve" | "review" | "request" | "confirm" | "rollback" | "rescan"))
        ) {
            connection.require_connected()?;
        }
        match args.as_slice() {
            ["outage"] | ["wait"] => {
                connection.disconnect();
                lab.cancel();
            }
            ["allow", name] => {
                let mut id = String::new();
                connection.allow_light(name, &expected, || {
                    read_tip(&self.root.join(self.id.to_string()), &mut id)
                })?;
                lab.cancel();
            }
            ["local"] => {
                connection.disconnect();
                let mut id = String::new();
                let local = read_tip(&self.root.join(self.id.to_string()), &mut id)?;
                connection.reconnect(&expected, &local)?;
                lab.cancel();
            }
            ["new"] | ["open", _] | ["status"] => lab.cancel(),
            ["review" | "request", value] | ["review" | "request", value, _] => {
                lab.cancel();
                let uri = if args[0] == "review" {
                    format!("zcash:{}?amount={value}", lab.recipient())
                } else {
                    value.to_string()
                };
                let cap = args
                    .get(2)
                    .map(|v| v.parse::<u64>())
                    .transpose()
                    .map_err(|_| Refusal::Fee)?
                    .unwrap_or(FEE_CAP);
                let r = lab.review(&uri, cap)?;
                return Ok(json!({"event":"review","session":self.id,"txid":r.txid,
                    "recipient":r.payee,"expiry":r.expiry,"amount":r.amounts.payment,"fee":r.amounts.fee,"change":r.amounts.change}));
            }
            ["approve", id] => {
                let r = lab.approve(id, |s| {
                    emit(json!({"event":"progress","stage":format!("{s:?}")}));
                    true
                })?;
                receipt = Some(
                    json!({"sign_us":r.signing.as_micros(),"key_us":r.key_setup.as_micros(),
                    "prove_us":r.proving.as_micros(),"verify_us":r.verification.as_micros(),"bytes":r.bytes}),
                );
            }
            ["cancel"] => lab.cancel(),
            ["confirm"] => lab.confirm()?,
            ["rollback"] => lab.rollback()?,
            ["rescan"] => lab.rescan()?,
            _ => {
                lab.cancel();
                return Err(Failure::Payment(Refusal::Request));
            }
        }
        let s = lab.snapshot();
        let state = if s.height == HEIGHT {
            "confirmed"
        } else if s.transfer.is_some() {
            "pending"
        } else {
            "ready"
        };
        Ok(
            json!({"event":"status","session":self.id,"source":format!("{:?}",connection.route()),
            "simulated":true,"fallback":LIGHT,"light_checks":connection.checks(),"state":state,"height":s.height,"alice":s.alice,
            "bob":s.bob,"reserved":s.reserved,"recipient":lab.recipient(),"metrics":receipt,
            "transfer":s.transfer.as_ref().map(|(id,a)|json!({"txid":id,"amount":a.payment,"fee":a.fee,"change":a.change}))}),
        )
    }
}

fn main() {
    let args: Vec<_> = env::args().skip(1).collect();
    if args == ["--version"] {
        println!("zec-lab {VERSION}");
        return;
    }
    if args == ["--help"] {
        println!("{HELP}");
        return;
    }
    if !args.is_empty() {
        eprintln!("Use --help. Commands belong on stdin.");
        std::process::exit(2)
    }
    let mut client = Client::open().unwrap_or_else(|e| {
        emit(failure(e));
        std::process::exit(1)
    });
    let mut input = io::stdin().lock();
    let mut failed = false;
    loop {
        let mut line = String::new();
        match std::io::Read::by_ref(&mut input)
            .take(1025)
            .read_line(&mut line)
        {
            Ok(0) => break,
            Ok(n) if n <= 1024 => (),
            _ => {
                emit(failure(Failure::Payment(Refusal::Request)));
                std::process::exit(2)
            }
        }
        if line.trim() == "quit" {
            break;
        }
        match client.command(&line) {
            Ok(result) => emit(result),
            Err(e) => {
                failed = true;
                if matches!(
                    e,
                    Failure::Journal(
                        Error::Interrupted
                            | Error::Corrupt
                            | Error::Storage
                            | Error::Proof
                            | Error::Verify
                            | Error::Sign
                    ) | Failure::InvalidBlock
                        | Failure::Storage
                ) && !line.starts_with("open ")
                {
                    client.lab = Err(e.clone());
                }
                emit(failure(e))
            }
        }
    }
    if failed {
        std::process::exit(1)
    }
}
