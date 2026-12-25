//! Only called with disposable keys from the offline ledger tests.
use super::Plan;
use serde_json::json;
use std::{fs::File, path::PathBuf};
use zec_client_sdk::{Network, Pczt, Refusal, chain};

impl Plan {
    pub(crate) fn check_sdk(&self, mut alternate: Plan) {
        let expected = self.expected();
        let bytes = self.pczt.clone().serialize().unwrap();
        let proposal = Pczt::parse(&bytes).unwrap();
        let receipt = self.review().unwrap();
        assert_eq!(expected.review(&proposal).unwrap(), receipt);
        assert_eq!(receipt.amount, 2_000_000);
        assert_eq!((receipt.fee, receipt.change), (2_000, 2_998_000));

        let other = alternate.pczt.clone().serialize().unwrap();
        assert_eq!(expected.review(&alternate.pczt), Err(Refusal::Amount));
        alternate.intent = self.intent;
        assert!(alternate.review().is_err());

        let mut bad = expected;
        bad.network = match expected.network {
            Network::MainNetwork => Network::TestNetwork,
            Network::TestNetwork => Network::MainNetwork,
        };
        assert_eq!(bad.review(&proposal), Err(Refusal::Network));
        let mut bad = expected;
        bad.target = u32::MAX;
        assert!(bad.review(&proposal).is_err());
        let mut bad = expected;
        bad.target += 1;
        assert_eq!(bad.review(&proposal), Err(Refusal::Expired));
        let mut bad = expected;
        bad.anchor[0] ^= 1;
        assert_eq!(bad.review(&proposal), Err(Refusal::WrongInput));
        let mut bad = expected;
        let duplicate = [expected.nullifiers[0]; 2];
        bad.nullifiers = &duplicate;
        assert_eq!(bad.review(&proposal), Err(Refusal::WrongInput));
        bad.nullifiers = &[];
        assert_eq!(bad.review(&proposal), Err(Refusal::WrongInput));
        let mut bad = expected;
        bad.fee += 1;
        assert_eq!(bad.review(&proposal), Err(Refusal::Fee));
        let mut bad = expected;
        bad.intent.own_change[0] ^= 1;
        assert_eq!(bad.review(&proposal), Err(Refusal::Change));
        let mut bad = expected;
        bad.intent.request.payee[0] ^= 1;
        assert_eq!(bad.review(&proposal), Err(Refusal::Receiver));

        // The gate separately compiles an external consumer and compares its
        // results with the real wallet. No proposal is exported in normal use.
        if let Some(dir) = std::env::var_os("ZEC_REVIEW_CASES") {
            let filename = PathBuf::from(dir).join(format!("{}.json", chain(self.network)));
            let file = File::create_new(filename).unwrap();
            let case = json!({
                "expected": receipt, "other": hex::encode(other),
                "input": {
                    "network": chain(self.network), "target": expected.target,
                    "recipient": self.recipient, "payee": hex::encode(self.intent.request.payee),
                    "amount": self.intent.request.amount, "funds": self.intent.funds,
                    "change_receiver": hex::encode(self.intent.own_change),
                    "fee": self.fee, "max_fee": self.intent.max_fee,
                    "anchor": expected.anchor, "nullifiers": self.nullifiers, "pczt": hex::encode(bytes)
                }
            });
            serde_json::to_writer(file, &case).unwrap();
        }
    }
}
