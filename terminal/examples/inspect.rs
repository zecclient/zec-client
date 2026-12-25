#[path = "../../core/benches/support/mod.rs"]
mod support;
fn main() {
    let data = include_bytes!("../../fixtures/dry.json");
    support::measure(1, 1, || {
        let response = serde_json::from_slice(std::hint::black_box(data)).unwrap();
        let signed = zec_inspect::quote::verify(&response).unwrap();
        assert_eq!(signed["amountIn"], "1000000000");
        let receiver = zec_inspect::inspect(signed["recipient"].as_str().unwrap()).unwrap();
        assert_eq!(receiver["canRequest"], true);
    });
}
