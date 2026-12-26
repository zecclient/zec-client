#[test]
fn wallet_links_patched_sqlite() {
    // RUSTSEC-2026-0459 was fixed in SQLite 3.54.0. Check the engine that
    // runs queries, including builds that override the bundled library.
    let db = rusqlite::Connection::open_in_memory().unwrap();
    let version: String = db
        .query_row("SELECT sqlite_version()", [], |row| row.get(0))
        .unwrap();
    assert_eq!(version, rusqlite::version());
    assert!(rusqlite::version_number() >= 3_054_000, "SQLite {version}");
}
