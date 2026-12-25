//! Synthetic shielded blocks shared by the ledger tests and the loopback driver.
use orchard::{
    Note, NoteVersion,
    note::{ExtractedNoteCommitment, RandomSeed, Rho},
    note_encryption::{IronwoodDomain, IronwoodNoteEncryption},
    tree::MerkleHashOrchard,
    value::NoteValue,
};
use zcash_client_backend::proto::{
    compact_formats::{CompactBlock, CompactOrchardAction, CompactTx},
    service::TreeState,
};
use zcash_keys::address::UnifiedAddress;
use zcash_note_encryption::Domain;
use zcash_primitives::{merkle_tree::write_commitment_tree, transaction::Transaction};
use zcash_protocol::consensus::Network;
use zec_testnet::batch::Batch;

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

pub fn child(last: &CompactBlock, end: &mut TreeState, label: u8) -> CompactBlock {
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

pub fn fund(net: Network, addr: &str, batch: &mut Batch, end: &mut TreeState) {
    let receiver = UnifiedAddress::decode(&net, addr).unwrap();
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
        end,
        CompactTx {
            index: 900,
            txid: vec![28; 32],
            ironwood_actions: vec![action],
            ..Default::default()
        },
    );
    for label in 100..116 {
        batch.0.push(child(batch.0.last().unwrap(), end, label));
    }
}

pub fn mine(batch: &Batch, end: &TreeState, tx: &Transaction) -> (Batch, TreeState) {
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
    (Batch(vec![block]), paid)
}
