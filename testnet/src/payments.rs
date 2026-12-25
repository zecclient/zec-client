use crate::{batch::Batch, common, ledger::Ledger, outbox::Outbox, source::chain};
use orchard::{
    Note, NoteVersion,
    note::{ExtractedNoteCommitment, RandomSeed, Rho},
    note_encryption::{IronwoodDomain, IronwoodNoteEncryption},
    tree::MerkleHashOrchard,
    value::NoteValue,
};
use secrecy::SecretVec;
use zcash_client_backend::proto::{
    compact_formats::{CompactBlock, CompactOrchardAction, CompactTx},
    service::TreeState,
};
use zcash_keys::address::UnifiedAddress;
use zcash_note_encryption::Domain;
use zcash_primitives::{merkle_tree::write_commitment_tree, transaction::Transaction};
use zcash_protocol::consensus::{BranchId, Network};

fn append(block: &mut CompactBlock, end: &mut TreeState, tx: CompactTx) {
    let mut tree = end.ironwood_tree().unwrap();
    for action in &tx.ironwood_actions {
        tree.append(MerkleHashOrchard::from_cmx(&action.cmx().unwrap()))
            .unwrap();
    }
    let mut encoded = Vec::new();
    write_commitment_tree(&tree, &mut encoded).unwrap();
    end.ironwood_tree = hex::encode(encoded);
    block
        .chain_metadata
        .as_mut()
        .unwrap()
        .ironwood_commitment_tree_size += tx.ironwood_actions.len() as u32;
    block.vtx.push(tx);
}

fn child(last: &CompactBlock, end: &mut TreeState, label: u8) -> CompactBlock {
    end.height += 1;
    end.time += 25;
    end.hash = hex::encode([label; 32]);
    CompactBlock {
        height: end.height,
        time: end.time,
        prev_hash: last.hash.clone(),
        hash: vec![label; 32],
        chain_metadata: last.chain_metadata,
        ..Default::default()
    }
}

fn transfer(net: Network) {
    let (mut before, mut batch, mut end) = common::fixture();
    before.network = chain(net).into();
    end.network = chain(net).into();
    let a = tempfile::tempdir().unwrap();
    let b = tempfile::tempdir().unwrap();
    let seed = SecretVec::new(vec![43; 32]);
    let other = SecretVec::new(vec![92; 32]);
    let mut payer = Ledger::initialize(a.path(), &seed, &before).unwrap();
    let mut payee = Ledger::initialize(b.path(), &other, &before).unwrap();
    let addr = payer.snapshot().unwrap().address;
    let recipient = payee.snapshot().unwrap().address;
    let receiver = UnifiedAddress::decode(&net, &addr).unwrap();
    let rho = Rho::from_bytes(&[5; 32]).unwrap();
    let note = Note::from_parts(
        *receiver.orchard().unwrap(),
        NoteValue::from_raw(5_000_000),
        rho,
        RandomSeed::from_bytes([27; 32], &rho).unwrap(),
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
    let last = batch.0.last_mut().unwrap();
    last.hash = vec![99; 32];
    end.hash = hex::encode([99; 32]);
    append(
        last,
        &mut end,
        CompactTx {
            index: 900,
            txid: vec![28; 32],
            ironwood_actions: vec![action],
            ..Default::default()
        },
    );
    for label in 100..116 {
        batch
            .0
            .push(child(batch.0.last().unwrap(), &mut end, label));
    }
    for ledger in [&mut payer, &mut payee] {
        ledger
            .apply(&batch, end.clone(), end.height as u32, "local", None)
            .unwrap();
    }
    assert_eq!(payer.snapshot().unwrap().spendable, 5_000_000);
    assert!(payer.plan(&addr, 1).is_err());
    for amount in [0, 4_998_000, 5_000_000, u64::MAX] {
        assert!(payer.plan(&recipient, amount).is_err());
    }
    let mut out = Outbox::open(a.path(), net, &addr).unwrap();
    assert!(Outbox::open(a.path(), net, &addr).is_err());
    out.available(&payer).unwrap();
    let plan = payer.plan(&recipient, 2_000_000).unwrap();
    let mut changed = plan.review().unwrap();
    changed.fee += 1;
    assert_eq!(
        plan.sign(&payer, &changed, &seed).unwrap_err(),
        "approval changed"
    );
    let plan = payer.plan(&recipient, 2_000_000).unwrap();
    let review = plan.review().unwrap();
    assert_eq!(
        plan.sign(&payer, &review, &other).unwrap_err(),
        "wrong wallet backup"
    );
    let plan = payer.plan(&recipient, 2_000_000).unwrap();
    let review = plan.review().unwrap();
    assert_eq!((review.fee, review.change), (2000, 2_998_000));
    let bytes = plan.sign(&payer, &review, &seed).unwrap();
    let tx = Transaction::read(bytes.as_slice(), BranchId::Nu8).unwrap();
    assert_eq!(tx.txid().to_string(), review.txid);
    assert!(out.save(&changed, &bytes).is_err());
    assert!(out.save(&review, &bytes[..bytes.len() - 1]).is_err());
    out.save(&review, &bytes).unwrap();
    assert!(out.save(&review, &bytes).is_err());
    drop(out);
    let out = Outbox::open(a.path(), net, &addr).unwrap();
    assert!(out.available(&payer).is_err());
    assert_eq!(out.latest(&payer).unwrap().unwrap().state, "signed");
    let id = &review.txid;
    let tip = end.height as u32;
    assert!(out.reserve(&payer, net, tip, "wrong", false).is_err());
    assert!(out.reserve(&payer, net, tip + 1, id, false).is_err());
    assert!(out.reserve(&payer, net, tip, id, true).is_err());
    assert!(out.submitted(id).is_err());
    assert_eq!(out.reserve(&payer, net, tip, id, false).unwrap(), bytes);
    drop(out);
    let out = Outbox::open(a.path(), net, &addr).unwrap();
    assert_eq!(out.latest(&payer).unwrap().unwrap().state, "uncertain");
    assert!(out.reserve(&payer, net, tip, id, false).is_err());
    assert_eq!(out.reserve(&payer, net, tip, id, true).unwrap(), bytes);
    out.submitted(id).unwrap();
    assert!(out.reserve(&payer, net, tip, id, false).is_err());
    let mut paid = end.clone();
    let mut block = child(batch.0.last().unwrap(), &mut paid, 116);
    let actions = tx
        .ironwood_bundle()
        .unwrap()
        .actions()
        .iter()
        .map(CompactOrchardAction::from)
        .collect();
    append(
        &mut block,
        &mut paid,
        CompactTx {
            index: 1,
            txid: tx.txid().as_ref().to_vec(),
            ironwood_actions: actions,
            ..Default::default()
        },
    );
    let mined = Batch(vec![block]);
    let tip = paid.height as u32;
    for (ledger, path) in [(&mut payer, a.path()), (&mut payee, b.path())] {
        ledger
            .apply(&mined, paid.clone(), tip, "local", None)
            .unwrap();
        let history = serde_json::to_value(ledger.recent(path).unwrap()).unwrap();
        assert_eq!(history[0]["txid"], review.txid);
        assert_eq!(history[0]["confirmations"], 1);
    }
    assert_eq!(payer.snapshot().unwrap().total, review.change);
    assert_eq!(payee.snapshot().unwrap().total, review.amount);
    assert_eq!(out.latest(&payer).unwrap().unwrap().state, "mined");
    assert!(out.reserve(&payer, net, tip, id, true).is_err());
    out.available(&payer).unwrap();
    let mut fork = end.clone();
    let empty = Batch(vec![child(batch.0.last().unwrap(), &mut fork, 117)]);
    for ledger in [&mut payer, &mut payee] {
        ledger
            .apply(&empty, fork.clone(), tip, "fork", Some(&end))
            .unwrap();
    }
    assert_eq!(payee.snapshot().unwrap().total, 0);
    assert!(out.available(&payer).is_err());
    assert_eq!(out.latest(&payer).unwrap().unwrap().state, "submitted");
    let mut expired = Vec::new();
    while fork.height < review.expiry.into() {
        expired.push(child(
            expired.last().unwrap_or(&empty.0[0]),
            &mut fork,
            expired.len() as u8 + 118,
        ));
    }
    payer
        .apply(&Batch(expired), fork, review.expiry, "fork", None)
        .unwrap();
    assert_eq!(out.latest(&payer).unwrap().unwrap().state, "expired");
    assert!(out.reserve(&payer, net, review.expiry, id, true).is_err());
    out.available(&payer).unwrap();
}

#[test]
fn mainnet_offline_payment() {
    transfer(Network::MainNetwork);
}

#[test]
fn testnet_offline_payment() {
    transfer(Network::TestNetwork);
}
