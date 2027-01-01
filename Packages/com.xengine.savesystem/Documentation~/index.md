# `com.xengine.savesystem` — Save System

Lightweight, zero-native-dependency multi-slot save system for XEngine with dual **JSON / Binary** serialization, format versioning, SHA-256 integrity verification, distinct failure reporting, stable-ID scene state restoration, and an optional **`com.xengine.localsql`** storage backend.

## Core Concepts

- **`SavePayload` / `SaveDocument`**: Zero-reflection, zero-LINQ structured data bag storing player data and per-entity scene states (`int`, `long`, `float`, `double`, `bool`, `string`, `byte[]`, `int[]`, `string[]`, nested `SaveDocument`). The exact same `SavePayload` writes and reads identically in `SaveFormat.Json` and `SaveFormat.Binary`.
- **`SaveSlotManager`**: Manages isolated slots (`Create`, `List`, `Exists`, `Save`, `Load`, `Delete`) backed by any `ISaveStorage`:
  - Returns `SaveResult<T>` with distinct `SaveStatus`: `Ok`, `NotFound`, `Corrupted`, `IncompatibleVersion`, `IoError`, `InvalidSlot`.
  - Default `FileSaveStorage` writes to a temp file and atomically replaces the target slot; reading a corrupted or incompatible save never alters or deletes the original file.
- **`SaveableEntity` / `ISaveable` / `SaveSceneCoordinator`**: Attach `SaveableEntity` with a stable `EntityId` to scene GameObjects (such as chests or doors), implement `ISaveable` on gameplay components, then call `SaveSceneCoordinator.CaptureScene(scene, payload)` and `SaveSceneCoordinator.RestoreScene(scene, payload)` across restarts and scene reloads.

## Optional `com.xengine.localsql` Backend

Projects that also install `com.xengine.localsql` can include `Samples~/LocalSqlAdapter/LocalSqlSaveStorage.cs` and pass it into `SaveSlotManager`:

```csharp
using XEngine.LocalSql;
using XEngine.SaveSystem;
using XEngine.SaveSystem.LocalSql;

using var db = LocalDatabase.Open(saveDbPath, new LocalDatabaseOptions
{
    Encryption = SqlEncryptionOptions.ChaCha20("your-secret-key"),
});
var storage = new LocalSqlSaveStorage(db);
var manager = new SaveSlotManager(storage, currentFormatVersion: 1);
```

This keeps `com.xengine.savesystem` lightweight and Web/MiniGame-ready (zero native dependencies by default) while letting desktop/mobile games opt into SQLite3 Multiple Ciphers encryption, ACID transactions, and inspection via `LocalSqlBrowserWindow`.
