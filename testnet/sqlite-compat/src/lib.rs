//! Keep one SQLite implementation in the wallet while the upstream Rust
//! database crates still require the 0.35 bindings.
#![forbid(unsafe_code)]

pub use sqlite::*;
