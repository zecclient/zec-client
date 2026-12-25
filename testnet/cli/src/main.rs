//! Offline developer commands. Wallet data never belongs in command arguments.
use serde_json::json;
use sha2::{Digest, Sha256};
use std::{
    env,
    fs::File,
    io::{self, Read},
    process::ExitCode,
};
use zec_client_sdk::{
    Intent, Output, Refusal, Request,
    json::{self, Error},
};

const HELP: &str = "ZEC Client developer tools

  zec example [--reject] [--json]   Check synthetic amounts and outputs
  zec review [--json]               Read one V7 review request from stdin
  zec verify ZIP SHA256 [--json]    Compare a local archive with a trusted digest

Exit 0 on success, 1 on rejection and 2 on invalid input or a file error.
Amounts are in zatoshis. A matching digest alone cannot establish authorship.";

enum Outcome {
    Payment(String, u64, u64, u64),
    Verified,
    Rejected(Refusal),
    Mismatch,
    Invalid(&'static str),
}

fn example(reject: bool) -> Outcome {
    let intent = Intent {
        request: Request {
            payee: [1; 43],
            amount: 2_000_000,
        },
        funds: 3_000_000,
        own_change: [2; 43],
        max_fee: 2_000,
    };
    let outputs = [
        Output {
            receiver: intent.request.payee,
            value: intent.request.amount,
        },
        Output {
            receiver: intent.own_change,
            value: if reject { 997_999 } else { 998_000 },
        },
    ];
    match intent.check(2_000, &outputs) {
        Ok(x) => Outcome::Payment("example".into(), x.payment, x.fee, x.change),
        Err(reason) => Outcome::Rejected(reason),
    }
}

fn review() -> Outcome {
    match json::read(io::stdin().lock()) {
        Ok(x) => Outcome::Payment(x.network, x.amount, x.fee, x.change),
        Err(Error::Refused(reason)) => Outcome::Rejected(reason),
        Err(Error::Size) => Outcome::Invalid("Invalid input size"),
        Err(Error::Input) => Outcome::Invalid("Invalid input"),
    }
}

fn verify(path: &str, digest: &str) -> Outcome {
    let mut expected = [0; 32];
    if hex::decode_to_slice(digest, &mut expected).is_err() {
        return Outcome::Invalid("Expected a 64-digit SHA-256 digest");
    }
    let Ok(mut file) = File::open(path) else {
        return Outcome::Invalid("Cannot open archive");
    };
    if !file.metadata().is_ok_and(|m| m.is_file()) {
        return Outcome::Invalid("Expected a regular file");
    }
    let mut hasher = Sha256::new();
    let mut block = [0; 65536];
    loop {
        match file.read(&mut block) {
            Ok(0) => break,
            Ok(n) => hasher.update(&block[..n]),
            Err(e) if e.kind() == io::ErrorKind::Interrupted => continue,
            Err(_) => return Outcome::Invalid("Cannot read archive"),
        }
    }
    if hasher.finalize()[..] == expected {
        Outcome::Verified
    } else {
        Outcome::Mismatch
    }
}

fn print_result(outcome: Outcome, machine: bool) -> ExitCode {
    let (code, message) = match outcome {
        Outcome::Payment(network, payment, fee, change) => {
            if machine {
                println!(
                    "{}",
                    json!({"ok":true, "network":network, "payment":payment,"fee":fee,"change":change})
                );
            } else {
                println!(
                    "Review passed ({network})\nPayment  {payment} zats\nFee      {fee} zats\nChange   {change} zats"
                );
            }
            return ExitCode::SUCCESS;
        }
        Outcome::Verified => {
            if machine {
                println!("{}", json!({"ok":true,"verified":true}));
            } else {
                println!("Archive matches the supplied SHA-256 digest.");
            }
            return ExitCode::SUCCESS;
        }
        Outcome::Mismatch => (1, "SHA-256 mismatch".to_string()),
        Outcome::Rejected(reason) if machine => (1, format!("{reason:?}")),
        Outcome::Rejected(reason) => (
            1,
            match reason {
                Refusal::Network => "Network or upgrade differs from the request",
                Refusal::Receiver => "Recipient differs from the approved address",
                Refusal::Amount => "Payment amount differs from the request",
                Refusal::Fee => "Fee differs from the expected fee or exceeds the limit",
                Refusal::Funding => "Selected funds cannot cover the payment, fee and change",
                Refusal::Change => "Change amount or receiver differs from the expected change",
                Refusal::WrongInput => "Selected notes or anchor differ from the request",
                Refusal::Expired => "Expiry height does not match the target",
                Refusal::ExtraEffect => "Unexpected transaction effects",
                _ => "Invalid proposal",
            }
            .to_string(),
        ),
        Outcome::Invalid(error) => (2, error.to_string()),
    };
    if machine {
        println!("{}", json!({"ok":false,"error":message}));
    } else if code == 1 {
        eprintln!("Rejected ({message})");
    } else {
        eprintln!("{message}");
    }
    ExitCode::from(code)
}

fn main() -> ExitCode {
    let mut args: Vec<_> = env::args_os().skip(1).collect();
    let machine = args.last().is_some_and(|s| s == "--json");
    if machine {
        args.pop();
    }
    let Some(words) = args.iter().map(|a| a.to_str()).collect::<Option<Vec<_>>>() else {
        return print_result(Outcome::Invalid("Invalid arguments"), machine);
    };
    let result = match words.as_slice() {
        ["--help"] | ["-h"] if !machine => {
            println!("{HELP}");
            return ExitCode::SUCCESS;
        }
        ["--version"] if !machine => {
            println!("zec {}", env!("CARGO_PKG_VERSION"));
            return ExitCode::SUCCESS;
        }
        ["example"] => example(false),
        ["example", "--reject"] => example(true),
        ["review"] => review(),
        ["verify", path, digest] => verify(path, digest),
        _ => Outcome::Invalid("Invalid arguments. Run zec --help"),
    };
    print_result(result, machine)
}
