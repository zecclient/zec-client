use prost::Message;
use std::time::Duration;
use tonic::transport::{Channel, ClientTlsConfig, Endpoint};
use zcash_client_backend::proto::{
    compact_formats::CompactBlock,
    service::{
        BlockId, BlockRange, Empty, LightdInfo, TreeState,
        compact_tx_streamer_client::CompactTxStreamerClient,
    },
};
use zcash_protocol::consensus::{BlockHeight, BranchId, Network, NetworkUpgrade, Parameters};

pub const PUBLIC: &str = "testnet.lwd.zfnd.org:443";
pub const MAIN: &str = "lwd.zfnd.org:443";
pub use zec_client_sdk::chain;
pub fn network_for(tree: &TreeState) -> Result<Network> {
    match tree.network.as_str() {
        "main" => Ok(Network::MainNetwork),
        "test" => Ok(Network::TestNetwork),
        _ => Err("unsupported network"),
    }
}
pub const MAX_BATCH: u32 = 256;
const MAX_BYTES: usize = 16 << 20;
pub type Result<T> = std::result::Result<T, &'static str>;

pub struct Source {
    client: CompactTxStreamerClient<Channel>,
    pub network: Network,
    pub tip: u32,
    pub name: String,
}

fn id(height: u32) -> BlockId {
    BlockId {
        height: height.into(),
        hash: vec![],
    }
}

pub fn check_tip(info: &LightdInfo) -> Result<u32> {
    check_network(info, Network::TestNetwork)
}
pub fn check_network(info: &LightdInfo, network: Network) -> Result<u32> {
    let tip = u32::try_from(info.block_height).map_err(|_| "invalid tip")?;
    let height = BlockHeight::from_u32(tip);
    let branch = BranchId::for_height(&network, height);
    if info.chain_name != chain(network)
        || info.sapling_activation_height
            != u64::from(u32::from(
                network.activation_height(NetworkUpgrade::Sapling).unwrap(),
            ))
        || branch != BranchId::Nu8
        || !info
            .consensus_branch_id
            .eq_ignore_ascii_case(&format!("{:08x}", u32::from(branch)))
        || tip == u32::MAX
    {
        return Err("unexpected network or upgrade");
    }
    Ok(tip)
}

impl Source {
    pub async fn connect(port: u16, allow_once: Option<&str>) -> Result<Self> {
        Self::connect_on(Network::TestNetwork, port, allow_once).await
    }
    pub async fn connect_on(network: Network, port: u16, allow_once: Option<&str>) -> Result<Self> {
        let public = match network {
            Network::MainNetwork => MAIN,
            Network::TestNetwork => PUBLIC,
        };
        let (name, endpoint) = match allow_once {
            None if port >= 1024 => {
                let name = format!("127.0.0.1:{port}");
                let endpoint = Endpoint::from_shared(format!("http://{name}"))
                    .map_err(|_| "invalid local port")?;
                (name, endpoint)
            }
            Some(host) if host == public => (
                public.into(),
                Endpoint::from_shared(format!("https://{public}"))
                    .map_err(|_| "invalid endpoint")?
                    .tls_config(ClientTlsConfig::new().with_webpki_roots())
                    .map_err(|_| "TLS setup failed")?,
            ),
            _ => return Err("invalid source permission"),
        };
        let failure = if allow_once.is_some() {
            "public source unavailable"
        } else {
            "local source unavailable"
        };
        let channel = endpoint
            .connect_timeout(Duration::from_secs(5))
            .timeout(Duration::from_secs(10))
            .connect()
            .await
            .map_err(|_| failure)?;
        let mut client = CompactTxStreamerClient::new(channel).max_decoding_message_size(4 << 20);
        let info = client
            .get_lightd_info(Empty {})
            .await
            .map_err(|_| failure)?
            .into_inner();
        let tip = check_network(&info, network)?;
        Ok(Self {
            client,
            tip,
            name,
            network,
        })
    }
    pub async fn tree(&mut self, height: u32) -> Result<TreeState> {
        let tree = self
            .client
            .get_tree_state(id(height))
            .await
            .map_err(|_| "cannot fetch checkpoint")?
            .into_inner();
        if tree.network != chain(self.network)
            || tree.height != u64::from(height)
            || tree.encoded_len() > 16384
        {
            return Err("unexpected checkpoint");
        }
        Ok(tree)
    }
    pub(crate) async fn transaction(
        &mut self,
        id: &str,
        height: u32,
    ) -> Result<zcash_primitives::transaction::Transaction> {
        const INVALID: &str = "transaction does not match the scan";
        let mut hash = hex::decode(id).map_err(|_| INVALID)?;
        if hash.len() != 32 || height > self.tip {
            return Err(INVALID);
        }
        hash.reverse();
        let raw = self
            .client
            .get_transaction(zcash_client_backend::proto::service::TxFilter {
                hash,
                ..Default::default()
            })
            .await
            .map_err(|_| "cannot fetch transaction")?
            .into_inner();
        let mut input = raw.data.as_slice();
        let tx = zcash_primitives::transaction::Transaction::read(
            &mut input,
            BranchId::for_height(&self.network, height.into()),
        )
        .map_err(|_| INVALID)?;
        if !input.is_empty() || raw.height != u64::from(height) || tx.txid().to_string() != id {
            return Err(INVALID);
        }
        Ok(tx)
    }

    pub(crate) async fn submit(&mut self, bytes: Vec<u8>) -> Result<()> {
        let accepted = self
            .client
            .send_transaction(zcash_client_backend::proto::service::RawTransaction {
                data: bytes,
                height: 0,
            })
            .await
            .map_err(|_| "submission uncertain, sync before retry")?
            .into_inner();
        if accepted.error_code != 0 {
            return Err("node did not accept transaction, sync before retry");
        }
        Ok(())
    }
    pub async fn range(&mut self, start: u32, end: u32) -> Result<Vec<CompactBlock>> {
        if end < start || end - start >= MAX_BATCH || end > self.tip {
            return Err("invalid range");
        }
        let mut stream = self
            .client
            .get_block_range(BlockRange {
                start: Some(id(start)),
                end: Some(id(end)),
                pool_types: vec![],
            })
            .await
            .map_err(|_| "block range unavailable")?
            .into_inner();
        let count = (end - start + 1) as usize;
        let mut blocks = Vec::with_capacity(count);
        let mut bytes = 0;
        while let Some(block) = stream
            .message()
            .await
            .map_err(|_| "block stream interrupted")?
        {
            bytes += block.encoded_len();
            if blocks.len() >= count || bytes > MAX_BYTES {
                return Err("block range too large");
            }
            blocks.push(block);
        }
        if blocks.len() != count {
            return Err("incomplete block range");
        }
        Ok(blocks)
    }
}
