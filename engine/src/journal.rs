//! One synthetic input per directory. A reservation is never rolled back.
//! If a process dies before commit the next process cannot spend that input.
use crate::{HEIGHT, network};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{Read, Write},
    path::{Path, PathBuf},
};
use zcash_primitives::transaction::Transaction;

#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub enum Error {
    Busy,
    Storage,
    Corrupt,
    Interrupted,
    AlreadyReserved,
    Approval,
    Sign,
    Proof,
    Verify,
}

pub struct Journal {
    dir: PathBuf,
    _lease: File,
}

fn read(path: &Path, limit: u64) -> Result<Option<Vec<u8>>, Error> {
    match File::open(path) {
        Ok(f) => {
            let mut bytes = Vec::new();
            f.take(limit + 1)
                .read_to_end(&mut bytes)
                .map_err(|_| Error::Storage)?;
            if bytes.len() as u64 > limit {
                return Err(Error::Corrupt);
            }
            Ok(Some(bytes))
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(_) => Err(Error::Storage),
    }
}

fn write_new(path: &Path, data: &[u8]) -> Result<(), Error> {
    let mut f = File::create_new(path).map_err(|_| Error::Storage)?;
    f.write_all(data)
        .and_then(|()| f.sync_all())
        .map_err(|_| Error::Storage)
}

impl Journal {
    pub fn open(dir: &Path) -> Result<Self, Error> {
        fs::create_dir_all(dir).map_err(|_| Error::Storage)?;
        let file = File::options()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .open(dir.join("lab.lock"))
            .map_err(|_| Error::Storage)?;
        file.try_lock().map_err(|_| Error::Busy)?;
        Ok(Self {
            dir: dir.to_owned(),
            _lease: file,
        })
    }

    pub(crate) fn reserve(&self, txid: &str) -> Result<(), Error> {
        if self.pending()?.is_some() {
            return Err(Error::AlreadyReserved);
        }
        write_new(&self.dir.join("reserved"), txid.as_bytes())
    }

    pub(crate) fn commit(&self, tx: &Transaction) -> Result<usize, Error> {
        let mut bytes = vec![0; 32];
        tx.write(&mut bytes).map_err(|_| Error::Verify)?;
        let hash = Sha256::digest(&bytes[32..]);
        bytes[..32].copy_from_slice(&hash);
        let tmp = self.dir.join("pending.tmp");
        write_new(&tmp, &bytes)?;
        fs::rename(tmp, self.dir.join("pending.tx")).map_err(|_| Error::Storage)?;
        Ok(bytes.len() - 32)
    }

    // A checksum detects torn writes. The lab trusts its local directory.
    pub fn pending(&self) -> Result<Option<Transaction>, Error> {
        let id = read(&self.dir.join("reserved"), 64)?;
        let data = read(&self.dir.join("pending.tx"), 1 << 20)?;
        let (id, bytes) = match (id, data) {
            (None, None) => return Ok(None),
            (Some(_), None) => return Err(Error::Interrupted),
            (None, Some(_)) => return Err(Error::Corrupt),
            (Some(id), Some(bytes)) => (id, bytes),
        };
        if bytes.len() <= 32 || Sha256::digest(&bytes[32..])[..] != bytes[..32] {
            return Err(Error::Corrupt);
        }
        let mut reader = &bytes[32..];
        let tx = Transaction::read_and_validate_v7_at(&mut reader, &network(), HEIGHT.into())
            .map_err(|_| Error::Corrupt)?;
        if !reader.is_empty() || tx.txid().to_string().as_bytes() != id {
            return Err(Error::Corrupt);
        }
        Ok(Some(tx))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn lock_and_recovery_fail_closed() {
        let dir = tempfile::tempdir().unwrap();
        let open = || Journal::open(dir.path());
        let j = open().unwrap();
        assert!(matches!(open(), Err(Error::Busy)));
        assert!(j.pending().unwrap().is_none());
        j.reserve(&"a".repeat(64)).unwrap();
        drop(j);
        let j = open().unwrap();
        assert_eq!(j.reserve("again"), Err(Error::Interrupted));
        write_new(&dir.path().join("pending.tmp"), b"torn").unwrap();
        assert!(matches!(j.pending(), Err(Error::Interrupted)));
        write_new(&dir.path().join("pending.tx"), b"bad").unwrap();
        assert!(matches!(j.pending(), Err(Error::Corrupt)));
    }
}
