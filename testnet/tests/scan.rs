mod common;

#[test]
fn failed_checkpoint_write_rolls_back_entire_scan() {
    let folder = tempfile::tempdir().unwrap();
    let (before, batch, end) = common::fixture();
    let mut ledger = zec_testnet::ledger::Ledger::initialize(
        folder.path(),
        &secrecy::SecretVec::new(vec![17; 32]),
        &before,
    )
    .unwrap();
    let saved = ledger.snapshot().unwrap();
    let db = rusqlite::Connection::open(folder.path().join("view.sqlite3")).unwrap();
    db.execute_batch("CREATE TRIGGER no_write BEFORE INSERT ON ext_sync BEGIN SELECT RAISE(ABORT,'injected'); END;").unwrap();
    let tip = end.height as u32;
    assert!(
        ledger
            .apply(&batch, end.clone(), tip, "local", None)
            .is_err()
    );
    drop(ledger);
    let mut reopened = zec_testnet::ledger::Ledger::open(folder.path()).unwrap();
    let same = reopened.snapshot().unwrap();
    assert_eq!(
        (saved.scanned, saved.tip, saved.total),
        (same.scanned, same.tip, same.total)
    );
    db.execute_batch("DROP TRIGGER no_write").unwrap();
    reopened.apply(&batch, end, tip, "local", None).unwrap();
    assert_eq!(reopened.snapshot().unwrap().scanned, Some(tip));
}
use secrecy::SecretVec;
use zec_testnet::{batch::state, ledger::Ledger, source::check_tip};

#[test]
fn real_blocks_survive_restart_and_repair() {
    let folder = tempfile::tempdir().unwrap();
    let (before, batch, end) = common::fixture();
    let tip = end.height as u32;
    let mut ledger =
        Ledger::initialize(folder.path(), &SecretVec::new(vec![17; 32]), &before).unwrap();
    let address = ledger.snapshot().unwrap().address;
    assert!(address.starts_with("utest1"));
    batch
        .verify(&state(&before).unwrap(), &state(&end).unwrap())
        .unwrap();
    ledger
        .apply(&batch, end.clone(), tip, "local", None)
        .unwrap();
    assert!(
        ledger
            .apply(&batch, end.clone(), tip, "other", None)
            .is_err()
    );
    drop(ledger);
    let mut ledger = Ledger::open(folder.path()).unwrap();
    let data = ledger.snapshot().unwrap();
    assert_eq!(data.address, address);
    assert_eq!(data.scanned, Some(tip));
    assert_eq!(data.tip, Some(tip));
    assert_eq!(data.total, 0);
    assert_eq!(data.last_source, "local");
    ledger
        .apply(&batch, end.clone(), tip, "second", Some(&before))
        .unwrap();
    assert_eq!(ledger.snapshot().unwrap().last_source, "second");
    assert_eq!(ledger.snapshot().unwrap().address, address);
}

#[test]
fn malformed_chain_data_is_rejected() {
    let (before, mut blocks, after) = common::fixture();
    let prior = state(&before).unwrap();
    let end = state(&after).unwrap();
    blocks.0[10].prev_hash[0] ^= 1;
    assert!(blocks.verify(&prior, &end).is_err());
    blocks.0[10].prev_hash[0] ^= 1;
    blocks.0[9]
        .chain_metadata
        .as_mut()
        .unwrap()
        .ironwood_commitment_tree_size += 1;
    assert!(blocks.verify(&prior, &end).is_err());
    blocks.0[9]
        .chain_metadata
        .as_mut()
        .unwrap()
        .ironwood_commitment_tree_size -= 1;
    blocks.0[20].height += 1;
    assert!(blocks.verify(&prior, &end).is_err());
    blocks.0[20].height -= 1;
    blocks.0.pop();
    assert!(blocks.verify(&prior, &end).is_err());
    let mut wrong = before;
    wrong.network = "main".into();
    assert!(state(&wrong).is_err());
}

#[test]
fn reject_wrong_branch_and_chain() {
    let mut info = zcash_client_backend::proto::service::LightdInfo {
        chain_name: "test".into(),
        sapling_activation_height: 280000,
        block_height: 4781052,
        consensus_branch_id: "42e13092".into(),
        ..Default::default()
    };
    assert_eq!(check_tip(&info), Ok(4781052));
    info.chain_name = "main".into();
    assert!(check_tip(&info).is_err());
    info.chain_name = "test".into();
    info.consensus_branch_id = "00000000".into();
    assert!(check_tip(&info).is_err());
}
