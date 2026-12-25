//! One cold and one warm round trip in independent temporary lab directories.
use std::fs;
use zec_regtest::{
    Account, FEE_CAP, HEIGHT,
    authorize::Stage,
    bob_address,
    journal::{Error, Journal},
};
fn main() {
    let alice = Account::alice();
    let amount = include_str!("../../fixtures/transfer.txt")
        .split_whitespace()
        .next()
        .unwrap();
    let uri = format!("zcash:{}?amount={amount}", bob_address());
    for key in ["cold", "warm"] {
        // Independent one-shot labs isolate signer variance from the much
        // longer proof. Signed proposals are discarded before proof generation.
        let mut sign_us = [0; 21];
        for sample in &mut sign_us[..20] {
            let dir = tempfile::tempdir().unwrap();
            let p = alice.propose(&uri, FEE_CAP).unwrap();
            let review = alice.review(&p, HEIGHT).unwrap();
            let j = Journal::open(dir.path()).unwrap();
            let mut start = None;
            let result = alice.authorize(p, &review, HEIGHT, &j, |stage| match stage {
                Stage::Signing => {
                    start = Some(std::time::Instant::now());
                    true
                }
                Stage::PreparingKey => {
                    *sample = start.unwrap().elapsed().as_micros();
                    false
                }
                _ => panic!("unexpected stage"),
            });
            assert!(matches!(result, Err(Error::Interrupted)));
            assert!(*sample > 0);
        }
        let dir = tempfile::tempdir().unwrap();
        let p = alice.propose(&uri, FEE_CAP).unwrap();
        let r = alice.review(&p, HEIGHT).unwrap();
        let j = Journal::open(dir.path()).unwrap();
        let mut stages = vec![];
        let mut notify = |s| {
            stages.push(s);
            true
        };
        let proved = alice.prove(p, &r, HEIGHT, &j, &mut notify).unwrap();
        let mut check_us = [0; 21];
        for elapsed in &mut check_us[..20] {
            let start = std::time::Instant::now();
            proved.verify().unwrap();
            *elapsed = start.elapsed().as_micros();
        }
        let receipt = proved.save(notify).unwrap();
        check_us[20] = receipt.verification.as_micros();
        check_us.sort_unstable();
        assert_eq!(
            stages,
            [
                Stage::Signing,
                Stage::PreparingKey,
                Stage::Proving,
                Stage::Verifying,
                Stage::Saving
            ]
        );
        assert_eq!(receipt.txid, r.txid);
        drop(j);
        let j = Journal::open(dir.path()).unwrap();
        let tx = j.pending().unwrap().unwrap();
        assert_eq!(tx.txid().to_string(), r.txid);
        let retry = alice.propose(&uri, FEE_CAP).unwrap();
        let approval = alice.review(&retry, HEIGHT).unwrap();
        assert!(matches!(
            alice.authorize(retry, &approval, HEIGHT, &j, |_| panic!("duplicate signer")),
            Err(Error::AlreadyReserved)
        ));
        let file = dir.path().join("pending.tx");
        let mut bytes = fs::read(&file).unwrap();
        *bytes.last_mut().unwrap() ^= 1;
        fs::write(file, bytes).unwrap();
        assert!(matches!(j.pending(), Err(Error::Corrupt)));
        sign_us[20] = receipt.signing.as_micros();
        sign_us.sort_unstable();
        println!(
            "{key} {} {} {} {} {}",
            sign_us[10],
            receipt.key_setup.as_micros(),
            receipt.proving.as_micros(),
            check_us[10],
            receipt.bytes
        );
    }
}
