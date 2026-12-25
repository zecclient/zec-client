//! Read one unsigned proposal and the caller's trusted context from a private pipe.
use std::{io, process::ExitCode};
use zec_client_sdk::json::{self, Error};

fn main() -> ExitCode {
    match json::read(io::stdin().lock()) {
        Ok(result) => {
            println!(
                "{}",
                serde_json::json!({"payment": result.amount, "fee": result.fee, "change": result.change})
            );
            ExitCode::SUCCESS
        }
        Err(Error::Refused(reason)) => {
            eprintln!("{reason:?}");
            ExitCode::FAILURE
        }
        Err(error) => {
            eprintln!(
                "{}",
                if error == Error::Size {
                    "Invalid input size"
                } else {
                    "Invalid input"
                }
            );
            ExitCode::from(2)
        }
    }
}
