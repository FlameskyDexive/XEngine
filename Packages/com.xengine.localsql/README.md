# `com.xengine.localsql` — Local SQL Storage

Official optional, MIT-licensed cross-platform SQLite3 storage package for XEngine powered by
**SQLite3 Multiple Ciphers** (v2.8.0 / SQLite 3.54.1) with zero external OpenSSL dependency.

## Highlights

- **Whole-database encryption**: ChaCha20-Poly1305 (default AEAD), AES-128-CBC, AES-256-CBC,
  SQLCipher v1–v4 compatibility, Ascon-128, AEGIS, and AES-256-GCM; supports `Rekey`,
  `ExportEncrypted`, and per-database keys on `ATTACH DATABASE`.
- **Cross-platform `.bytes` template workflow**: Author read-only template databases as `.bytes`
  (`TextAsset`) and deploy them atomically to `Application.PersistentDataPath` (with optional
  custom base path, working filename, and `OverwriteIfExists`).
- **NativeAOT-safe dual-track ORM**: Attributes (`[Table]`, `[Column]`, `[PrimaryKey]`,
  `[AutoIncrement]`, `[Indexed]`, `[Unique]`, `[NotNull]`, `[MaxLength]`, `[Default]`, `[Ignore]`),
  explicit `ISqlTableDescriptor<T>` registration for AOT trimming, cached reflection fallback for
  JIT/Editor, and a zero-LINQ fluent `TableQuery<T>`.
- **Zero `System.Data` bloat**: Lightweight `SqlResultTable` / `SqlRow` / `SqlValue` structures.
- **Full SQLite3 power**: Prepared-statement LRU caching, WAL mode, transactions & nested
  savepoints, FTS5 full-text search, R-Tree, math & JSON functions, and BLOBs.
- **Migrations & Typed KV**: `DatabaseMigrationRunner` (`PRAGMA user_version` + encrypted-safe
  pre-upgrade `.bak` backup) and `LocalKeyValueStore` (namespaced typed KV with optional TTL).
- **XTask-native async**: `QueryAsync<T>`, `ExecuteAsync`, `InsertAllAsync`, and
  `RunInTransactionAsync` use `XEngine.Async.XTask` (never `Task`/`Thread`).
- **Editor tooling**: `LocalSqlManager` custom inspector, `LocalSqlBrowserWindow` (unlock encrypted
  DBs, browse tables, run SQL, convert plaintext to encrypted, export CSV/JSON, `VACUUM`),
  `LocalSqlProjectSettings`, `LocalSqlBuildPostProcessor`, and `LocalSqlHarmonyOSContributor`.

## Platform Native Matrix

- **Windows x64**: Built locally via `Native/build-windows.ps1` and copied by `DesktopBuildPipeline`.
- **HarmonyOS (`arm64` / `x86_64`)**: Cross-compiled via `Native/build-harmonyos.ps1` and injected
  into Stage builds by `LocalSqlHarmonyOSContributor`.
- **Linux / macOS / Android / iOS / Web (WASM)**: Build scripts are provided under `Native/`;
  `Web` backend extension is pluggable via `ILocalDatabaseBackend`.

See [`Documentation~/index.md`](Documentation~/index.md) for API usage and recipes.
