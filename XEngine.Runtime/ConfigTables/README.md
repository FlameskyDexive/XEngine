# XEngine Config Tables (`XEngine.Runtime.ConfigTables`)

Deterministic Excel (`.xlsx`) to strongly-typed C# + JSON configuration pipeline compatible with Luban-style sheet headers, paired with a zero-LINQ, NativeAOT-safe runtime loader.

## Excel Sheet Layout (Luban-Compatible Headers)

Each worksheet defines one table (sheets starting with `#` or `_` are ignored). Row 1-3 declare the schema:

| Marker | Col B | Col C | Col D | Col E |
| :--- | :--- | :--- | :--- | :--- |
| `##var` | `Id` | `Name` | `Price` | `DropId` |
| `##type` | `int#key` | `string` | `int` | `int#ref?=Drop` |
| `##comment` | Item ID | Display name | Buy price | Optional drop table ID |
| *(data)* | `1001` | `Health Potion` | `50` | `2001` |
| `##` | *(comment row skipped)* | | | |

Drop sheet referencing `Item`:

| Marker | Col B | Col C | Col D |
| :--- | :--- | :--- | :--- |
| `##var` | `Id` | `Name` | `ItemIds` |
| `##type` | `int#key` | `string` | `int[]#ref=Item` |
| `##comment` | Drop group ID | Description | Reward item IDs |
| *(data)* | `2001` | `Starter Pack` | `1001,1002` |

Supported features:
- **Types**: `int`, `long`, `float`, `double`, `bool`, `string`, and `[]` array forms (comma, semicolon, or pipe separated).
- **Primary key**: mark a column with `#key` (supports `int`, `long`, `string`). If omitted, the first valid data column is used.
- **Cross-table references**:
  - `#ref=Table` — required foreign key (missing ID or empty value fails export).
  - `#ref?=Table` — optional foreign key (empty value or `0` resolves to `null`; any other missing ID fails export).
  - Array references (`int[]#ref=Item`) validate every element against `Item.Id`.
- **Comments**: columns with empty `##var` or `##` prefix, and rows whose marker column starts with `##`, are skipped.

## Export Command

```bash
# Export a single workbook or directory of *.xlsx files
xengine-cli config-export \
  --input Data/GameConfig.xlsx \
  --code-out Assets/Scripts/Config/Generated \
  --data-out Assets/ConfigData \
  --namespace Game.Config \
  --class GameConfigDatabase

# Verify in CI that committed outputs match the spreadsheets byte-for-byte
xengine-cli config-export \
  --input Data/GameConfig.xlsx \
  --code-out Assets/Scripts/Config/Generated \
  --data-out Assets/ConfigData \
  --check
```

Use `--init-sample <path.xlsx>` to generate a starter `Item` + `Drop` workbook.

### Determinism & Validation

- Output files are UTF-8 (no BOM) with LF line endings, ordinal-sorted tables, and rows sorted ascending by primary key. No timestamps or random IDs are emitted, so repeated runs produce byte-for-byte identical output.
- Export validates all tables and fails with a non-zero exit code when encountering duplicate primary keys, type mismatches, missing required keys, or invalid scalar/array cross-table references. Every diagnostic reports the exact **table name, 1-based Excel row number, and field name**.

## Runtime Loading

```csharp
using XEngine.Runtime.ConfigTables;
using XEngine.Runtime.Resources;

// Option 1: Load from TextAsset entries (recommended for AssetBundles / packaged games)
GameConfigDatabase db = GameConfigDatabase.LoadFromTextAssets(tableName => LoadTextAsset(tableName));

// Option 2: Load directly from a directory of *.json files
GameConfigDatabase db = GameConfigDatabase.LoadFromDirectory("Assets/ConfigData");

ItemConfig potion = db.Item.Get(1001);
DropConfig? drop = potion.ResolveDropId(db);
if (drop != null)
{
    List<ItemConfig> rewards = drop.ResolveItemIds(db);
}
```

## Optional External Luban Integration

Teams already running full [Luban](https://github.com/focus-creative-games/luban) can keep the same `##var` / `##type` / `##comment` Excel convention, point Luban's JSON/binary exporter at `Assets/ConfigData/`, and load the exported payload via `TextAsset` (with `ConfigTable<TKey, TRecord>` / `ConfigTableJson` or Luban's generated runtime code).
