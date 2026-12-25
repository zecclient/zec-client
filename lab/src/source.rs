//! A deterministic outage drill. Neither source owns a transport. A source
//! adapter must run inside the authorized closure, including any DNS lookup.
use std::{
    fs::File,
    io::{ErrorKind, Read},
    path::Path,
};
use zec_regtest::HEIGHT;

/// Reads only the test block identifier, independently of cached wallet state.
pub fn read_tip<'a>(dir: &Path, id: &'a mut String) -> Result<Checkpoint<'a>, Fault> {
    match File::open(dir.join("block")) {
        Err(e) if e.kind() == ErrorKind::NotFound => Ok(Checkpoint::lab(HEIGHT - 1, None)),
        Err(_) => Err(Fault::Offline),
        Ok(f) => {
            id.clear();
            f.take(65).read_to_string(id).map_err(|_| Fault::Fork)?;
            if id.len() != 64 || !id.bytes().all(|b| b.is_ascii_hexdigit()) {
                return Err(Fault::Fork);
            }
            Ok(Checkpoint::lab(HEIGHT, Some(id.as_str())))
        }
    }
}

pub const LIGHT: &str = "lab-light";

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub enum Route {
    #[default]
    Local,
    Waiting,
    Light,
}

#[derive(Debug, Copy, Clone, PartialEq, Eq)]
pub enum Fault {
    NoConsent,
    Offline,
    WrongNetwork,
    WrongUpgrade,
    Behind,
    Fork,
    Stale,
}

#[derive(Clone)]
pub struct Checkpoint<'a> {
    pub network: &'a str,
    pub upgrade: &'a str,
    pub height: u32,
    pub included: Option<&'a str>,
}

impl<'a> Checkpoint<'a> {
    pub fn lab(height: u32, txid: Option<&'a str>) -> Self {
        Self {
            network: "regtest",
            upgrade: "NU8",
            height,
            included: txid.filter(|_| height == HEIGHT),
        }
    }

    fn validate(&self, reply: &Self) -> Result<(), Fault> {
        if self.network != reply.network {
            return Err(Fault::WrongNetwork);
        }
        if self.upgrade != reply.upgrade {
            return Err(Fault::WrongUpgrade);
        }
        if reply.height < self.height {
            return Err(Fault::Behind);
        }
        // The lab has one possible block. Anything past that boundary is unknown.
        if reply.height != self.height || reply.included != self.included {
            return Err(Fault::Fork);
        }
        Ok(())
    }
}

#[derive(Default)]
pub struct Connection {
    route: Route,
    epoch: u64,
    remote_checks: u64,
}

impl Connection {
    pub fn route(&self) -> Route {
        self.route
    }
    pub fn checks(&self) -> u64 {
        self.remote_checks
    }
    pub fn ticket(&self) -> u64 {
        self.epoch
    }

    pub fn disconnect(&mut self) {
        self.epoch += 1;
        self.route = Route::Waiting;
    }

    pub fn require_connected(&self) -> Result<(), Fault> {
        if self.route == Route::Waiting {
            Err(Fault::Offline)
        } else {
            Ok(())
        }
    }

    pub fn validate_reply(
        &self,
        ticket: u64,
        expected: &Checkpoint,
        received: &Checkpoint,
    ) -> Result<(), Fault> {
        if ticket != self.epoch {
            return Err(Fault::Stale);
        }
        expected.validate(received)
    }

    pub fn allow_light<'a>(
        &mut self,
        name: &str,
        expected: &Checkpoint,
        contact: impl FnOnce() -> Result<Checkpoint<'a>, Fault>,
    ) -> Result<(), Fault> {
        if self.route != Route::Waiting || name != LIGHT {
            return Err(Fault::NoConsent);
        }
        self.epoch += 1;
        self.remote_checks += 1;
        let received = contact()?;
        self.validate_reply(self.ticket(), expected, &received)?;
        self.route = Route::Light;
        Ok(())
    }

    pub fn reconnect(&mut self, expected: &Checkpoint, local: &Checkpoint) -> Result<(), Fault> {
        self.disconnect();
        self.validate_reply(self.ticket(), expected, local)?;
        self.route = Route::Local;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_remote_work_before_consent_or_after_restart() {
        let mut c = Connection::default();
        let cp = Checkpoint::lab(HEIGHT - 1, None);
        assert_eq!(
            c.allow_light(LIGHT, &cp, || panic!("remote")),
            Err(Fault::NoConsent)
        );
        let old = c.ticket();
        c.disconnect();
        assert_eq!(c.require_connected(), Err(Fault::Offline));
        assert_eq!(
            c.allow_light("unknown", &cp, || panic!("remote")),
            Err(Fault::NoConsent)
        );
        assert_eq!(c.checks(), 0);
        c.allow_light(LIGHT, &cp, || Ok(cp.clone())).unwrap();
        assert_eq!(c.validate_reply(old, &cp, &cp), Err(Fault::Stale));
        assert_eq!(c.route(), Route::Light);
        assert_eq!(c.checks(), 1);
        assert_eq!(
            c.allow_light(LIGHT, &cp, || panic!("remote")),
            Err(Fault::NoConsent)
        );
        c.reconnect(&cp, &cp).unwrap();
        assert_eq!(c.route(), Route::Local);
        c.disconnect();
        let mut restarted = Connection::default();
        assert_eq!(restarted.route(), Route::Local);
        assert_eq!(
            restarted.allow_light(LIGHT, &cp, || panic!("remote")),
            Err(Fault::NoConsent)
        );
    }

    #[test]
    fn check_each_direction_before_resuming() {
        let cp = Checkpoint::lab(HEIGHT, Some("confirmed"));
        for (bad, reason) in [
            (
                Checkpoint {
                    network: "testnet",
                    ..cp.clone()
                },
                Fault::WrongNetwork,
            ),
            (
                Checkpoint {
                    upgrade: "NU7",
                    ..cp.clone()
                },
                Fault::WrongUpgrade,
            ),
            (Checkpoint::lab(HEIGHT - 1, None), Fault::Behind),
            (Checkpoint::lab(HEIGHT, Some("conflict")), Fault::Fork),
            (Checkpoint::lab(HEIGHT + 1, None), Fault::Fork),
        ] {
            let mut c = Connection::default();
            c.disconnect();
            assert_eq!(c.allow_light(LIGHT, &cp, || Ok(bad.clone())), Err(reason));
            assert_eq!(c.route(), Route::Waiting);
            c.allow_light(LIGHT, &cp, || Ok(cp.clone())).unwrap();
            assert_eq!(c.reconnect(&cp, &bad), Err(reason));
            assert_eq!(c.route(), Route::Waiting);
        }
    }
}
