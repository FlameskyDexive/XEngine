# Changelog

## [0.1.0] - 2027-01-01

- Initial release of `com.xengine.savesystem`.
- Multi-slot `SaveSlotManager` supporting create, list, overwrite, load, and delete with atomic writes and preserved originals on failure.
- Dual-format `SaveSerializer` supporting both JSON and Binary envelopes carrying magic header, format version, timestamp, and SHA-256 checksum.
- Zero-reflection, zero-LINQ `SaveDocument` and `SavePayload` data model for NativeAOT, WASM, and mobile trimming compatibility.
- Distinct failure diagnostics via `SaveStatus` (`Ok`, `NotFound`, `Corrupted`, `IncompatibleVersion`, `IoError`, `InvalidSlot`).
- Stable-ID scene state capture/restore via `SaveableEntity`, `ISaveable`, and `SaveSceneCoordinator`.
- Optional `Samples~/LocalSqlAdapter/LocalSqlSaveStorage.cs` adapter integrating with `com.xengine.localsql` (`LocalDatabase`) for transactional, optionally encrypted SQLite3 save-slot storage.
