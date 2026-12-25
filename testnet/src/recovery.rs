use crate::source::Result;
use age::secrecy::ExposeSecret as _;
use age::{Decryptor, Encryptor, Identity, Recipient, scrypt, secrecy::SecretString};
use prost::Message;
use secrecy::{ExposeSecret, SecretVec};
use std::io::{Read, Write};
use zcash_client_backend::proto::service::TreeState;
use zeroize::Zeroizing;

use zcash_protocol::consensus::Network;
fn prefix(network: Network) -> &'static [u8] {
    match network {
        Network::MainNetwork => b"ZEC Client/mainnet/zip32/v1\n",
        Network::TestNetwork => b"ZEC Client/testnet/zip32/v1\n",
    }
}
const INVALID: &str = "cannot unlock testnet backup";
pub const LIMIT: usize = 32 * 1024;
const COST: u8 = 18;

pub fn password(input: String) -> Result<SecretString> {
    let pass = SecretString::from(input);
    if !(12..=256).contains(&pass.expose_secret().chars().count())
        || pass.expose_secret().trim().chars().count() < 12
    {
        return Err("use 12 to 256 characters for the backup passphrase");
    }
    Ok(pass)
}

pub fn seal(seed: &SecretVec<u8>, tree: &TreeState, pass: SecretString) -> Result<Vec<u8>> {
    let mut recipient = scrypt::Recipient::new(pass);
    recipient.set_work_factor(COST);
    let encryptor = Encryptor::with_recipients(std::iter::once(&recipient as &dyn Recipient))
        .map_err(|_| "cannot encrypt backup")?;
    let mut out = encryptor
        .wrap_output(Vec::new())
        .map_err(|_| "cannot create backup")?;
    out.write_all(prefix(crate::source::network_for(tree)?))
        .and_then(|_| out.write_all(seed.expose_secret()))
        .and_then(|_| out.write_all(&tree.encode_to_vec()))
        .map_err(|_| "cannot write backup")?;
    out.finish().map_err(|_| "cannot finish backup")
}

pub fn open(
    bytes: &[u8],
    pass: SecretString,
    network: Network,
) -> Result<(SecretVec<u8>, TreeState)> {
    let invalid = match network {
        Network::TestNetwork => INVALID,
        Network::MainNetwork => "cannot unlock mainnet backup",
    };
    decode(bytes, pass, network).map_err(|_| invalid)
}
fn decode(
    bytes: &[u8],
    pass: SecretString,
    network: Network,
) -> Result<(SecretVec<u8>, TreeState)> {
    if bytes.len() > LIMIT {
        return Err(INVALID);
    }
    let mut id = scrypt::Identity::new(pass);
    id.set_max_work_factor(COST);
    let reader = Decryptor::new(bytes)
        .map_err(|_| INVALID)?
        .decrypt(std::iter::once(&id as &dyn Identity))
        .map_err(|_| INVALID)?;
    let mut plain = Zeroizing::new(Vec::with_capacity(LIMIT));
    reader
        .take(LIMIT as u64)
        .read_to_end(&mut plain)
        .map_err(|_| INVALID)?;
    let body = plain.strip_prefix(prefix(network)).ok_or(INVALID)?;
    let (seed, tree) = body.split_at_checked(32).ok_or(INVALID)?;
    let tree = TreeState::decode(tree).map_err(|_| INVALID)?;
    if crate::source::network_for(&tree)? != network {
        return Err(INVALID);
    }
    Ok((SecretVec::new(seed.to_vec()), tree))
}
