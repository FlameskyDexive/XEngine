# Changelog

## 0.1.0 — 2027-01-01
- Initial release of `com.xengine.localsql`.
- Bundled SQLite3 Multiple Ciphers v2.8.0 (SQLite 3.54.1) amalgamation with FTS5, R-Tree, JSON,
  math functions, and whole-database encryption (ChaCha20-Poly1305 default).
- Added Windows x64 (`xengine_sqlite3mc.dll`) and HarmonyOS arm64/x86_64 (`libxengine_sqlite3mc.so`)
  native builds plus Linux/macOS/Android/iOS/WASM build scripts.
- Implemented `LocalDatabase`, `LocalDatabase.Async` (`XTask`), `LocalSqlManager`,
  `SqlResultTable`, dual-track ORM + zero-LINQ `TableQuery<T>`, `DatabaseMigrationRunner`,
  `LocalKeyValueStore`, and OrigamiUI Editor tooling (`LocalSqlBrowserWindow`, Inspector,
  Project Settings, build post-processor, and HarmonyOS Stage contributor).
