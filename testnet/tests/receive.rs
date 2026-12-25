mod common;

use orchard::{
    Note, NoteVersion,
    note::{ExtractedNoteCommitment, RandomSeed, Rho},
    note_encryption::{IronwoodDomain, IronwoodNoteEncryption},
    tree::MerkleHashOrchard,
    value::NoteValue,
};
use secrecy::SecretVec;
use zcash_client_backend::proto::compact_formats::{CompactOrchardAction, CompactTx};
use zcash_keys::address::UnifiedAddress;
use zcash_note_encryption::Domain;
use zcash_primitives::merkle_tree::write_commitment_tree;
use zcash_protocol::consensus::TEST_NETWORK;
use zec_testnet::ledger::Ledger;

#[test]
fn incoming_note_reorg_and_rescan() {
    let folder = tempfile::tempdir().unwrap();
    let (before, mut batch, mut end) = common::fixture();
    let tip = end.height as u32;
    let mut ledger =
        Ledger::initialize(folder.path(), &SecretVec::new(vec![87; 32]), &before).unwrap();
    let address =
        UnifiedAddress::decode(&TEST_NETWORK, &ledger.snapshot().unwrap().address).unwrap();
    assert!(address.transparent().is_none() && address.sapling().is_none());
    // Add an encrypted test note to the last compact block. This is scanner input only.
    let rho = Rho::from_bytes(&[3; 32]).unwrap();
    let note = Note::from_parts(
        *address.orchard().unwrap(),
        NoteValue::from_raw(2_000_000),
        rho,
        RandomSeed::from_bytes([17; 32], &rho).unwrap(),
        NoteVersion::V3,
    )
    .unwrap();
    let cmx = ExtractedNoteCommitment::from(note.commitment());
    let enc = IronwoodNoteEncryption::new(None, note, [0u8; 512]);
    let action = CompactOrchardAction {
        nullifier: rho.to_bytes().to_vec(),
        cmx: cmx.to_bytes().to_vec(),
        ephemeral_key: IronwoodDomain::epk_bytes(enc.epk()).0.to_vec(),
        ciphertext: enc.encrypt_note_plaintext().as_ref()[..52].to_vec(),
    };
    let mut tree = end.ironwood_tree().unwrap();
    tree.append(MerkleHashOrchard::from_cmx(&cmx)).unwrap();
    let mut encoded = Vec::new();
    write_commitment_tree(&tree, &mut encoded).unwrap();
    end.ironwood_tree = hex::encode(encoded);
    end.hash = "ea".repeat(32);
    let last = batch.0.last_mut().unwrap();
    last.hash = vec![0xea; 32];
    last.chain_metadata
        .as_mut()
        .unwrap()
        .ironwood_commitment_tree_size += 1;
    last.vtx.push(CompactTx {
        index: 900,
        txid: vec![27; 32],
        ironwood_actions: vec![action],
        ..Default::default()
    });
    ledger
        .apply(&batch, end.clone(), tip, "local", None)
        .unwrap();
    assert_eq!(ledger.snapshot().unwrap().total, 2_000_000);
    assert_eq!(ledger.snapshot().unwrap().last_receive, Some(tip));
    drop(ledger);
    let mut ledger = Ledger::open(folder.path()).unwrap();
    let (_, clean, no_note) = common::fixture();
    ledger
        .apply(&clean, no_note, tip, "other", Some(&before))
        .unwrap();
    assert_eq!(ledger.snapshot().unwrap().total, 0);
    assert_eq!(ledger.snapshot().unwrap().last_receive, None);
    ledger
        .apply(&batch, end.clone(), tip, "local", Some(&before))
        .unwrap();
    assert_eq!(ledger.snapshot().unwrap().total, 2_000_000);
    ledger
        .apply(&batch, end, tip, "local", Some(&before))
        .unwrap();
    assert_eq!(ledger.snapshot().unwrap().total, 2_000_000);
}
