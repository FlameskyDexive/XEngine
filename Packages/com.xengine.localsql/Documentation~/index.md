# Local SQL Storage (`com.xengine.localsql`) Documentation

## Quick Start

```csharp
using XEngine.LocalSql;

var options = new LocalDatabaseOptions
{
    EnableWal = true,
    Encryption = SqlEncryptionOptions.ChaCha20("strong-passphrase"),
};

using var db = LocalDatabase.Open(Path.Combine(Application.PersistentDataPath, "save.db"), options);
db.CreateTable<PlayerRecord>();
db.Insert(new PlayerRecord { Name = "Hero", Level = 10 });

var top = db.Table<PlayerRecord>()
    .Where("Level >= ?", 5)
    .OrderBy("Level DESC")
    .Limit(10)
    .ToList();
```

## Deploying a `.bytes` Template Database

Add a `LocalSqlManager` component to a GameObject, assign a `.bytes` `TextAsset`, configure
`ChangeWorkingName` / `OverrideBasePath` / `OverwriteIfExists`, and (for encrypted databases)
assign `EncryptionKeyProvider` in code so plain passphrases are never stored in `.scene` files.

## Typed Key-Value Store

```csharp
var kv = new LocalKeyValueStore(db, defaultNamespace: "settings");
kv.SetInt("volume", 80);
kv.SetString("locale", "zh-CN", ttl: TimeSpan.FromDays(30));
int volume = kv.GetInt("volume", 100);
```

## Whole-Database Encryption, Rekey & Export

- Open encrypted DB: pass `SqlEncryptionOptions` to `LocalDatabase.Open` / `OpenFromTemplate`.
- Encrypt a plaintext DB or rotate password: `db.Rekey(SqlEncryptionOptions.ChaCha20("new-key"))`.
- Decrypt back to plaintext: `db.Rekey(null)`.
- Export a plaintext template to an encrypted file: `db.ExportEncrypted(outPath, encOptions)`.
- Attach another DB (same or different key): `db.AttachDatabase("cfg", path, cfgEncOptions)`.

## NativeAOT Mapping

Register explicit `ISqlTableDescriptor<T>` implementations via `SqlMapperRegistry.Register<T>(desc)`
before querying on NativeAOT targets (HarmonyOS, Android, iOS) to guarantee trimming safety and
zero reflection.
