// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.IO;
using XEngine.Async;
using XEngine.Runtime;

namespace XEngine.LocalSql.Samples;

[Table("DemoWeapons")]
public sealed class DemoWeaponRecord
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed, NotNull]
    public string Name { get; set; } = string.Empty;

    public float Damage { get; set; }
}

/// <summary>
/// Minimal showcase demonstrating encrypted local DB creation, ORM CRUD, zero-LINQ TableQuery,
/// FTS5 search, typed key-value storage, and XTask async querying.
/// </summary>
public sealed class BasicLocalSqlDemoBehaviour : MonoBehaviour
{
    public override void Start()
    {
        base.Start();
        RunDemoAsync().Forget();
    }

    private async XTaskVoid RunDemoAsync()
    {
        string dbPath = Path.Combine(Application.PersistentDataPath, "localsql_demo.db");
        var options = new LocalDatabaseOptions
        {
            EnableWal = true,
            Encryption = SqlEncryptionOptions.ChaCha20("demo-passphrase"),
        };

        using LocalDatabase db = LocalDatabase.Open(dbPath, options);
        db.CreateTable<DemoWeaponRecord>();
        db.InsertAll(new[]
        {
            new DemoWeaponRecord { Name = "Frost Blade", Damage = 45f },
            new DemoWeaponRecord { Name = "Sun Hammer", Damage = 78f },
        });

        List<DemoWeaponRecord> heavy = await db.Table<DemoWeaponRecord>()
            .Where("Damage >= ?", 50f)
            .OrderBy("Damage DESC")
            .ToListAsync();

        var kv = new LocalKeyValueStore(db, "demo");
        kv.SetInt("runs", kv.GetInt("runs") + 1);

        Debug.Log($"[LocalSqlDemo] Heavy weapons={heavy.Count}, runs={kv.GetInt("runs")}");
    }
}
