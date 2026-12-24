# Prefabs and Serialization

A prefab (`.prefab`) is a reusable GameObject template: store an edited object tree as an asset, instantiate it any number of times in any scene, and let each instance override properties locally. All XEngine source assets — scenes, prefabs, materials, and more — use the in-house **Echo** text serialization format: human-readable, visible in `git diff`, and directly patchable by hand or by tooling.

## The Echo Text Format

Open any `.scene` or `.prefab` and you see JSON-shaped text with type annotations:

- `$type` records the full type name of every node; deserialization rebuilds objects by type;
- `$id` handles shared and circular references (an object appearing in multiple places is serialized only once);
- every GameObject / component has an `Identifier` (GUID), the stable address used for editing, patching, and cross-asset references;
- asset references are persisted as GUIDs (`AssetRef<T>`); moving assets is handled by the editor and `xengine-cli asset-move` with GUID redirection — renaming a file directly breaks the links.

The root of a `.scene` file is a GameObject **array** (a scene can have multiple root objects); the root of a `.prefab` is a **single** GameObject with its children nested in `Children`. Serialization implementations are generated at compile time by a source generator, so the runtime carries zero reflection overhead; the binary import caches under `Library/cache/{guid}.asset` and bundle payloads reuse the same Echo codec (see [Project Structure](../getting-started/project-structure.md)).

## Prefab Assets

`PrefabAsset` (`XEngine.Runtime.Resources.PrefabAsset`) holds a serialized object tree (`GameObjectData`). It distinguishes two origins:

- **Hand-authored prefabs**: drag objects from the scene into the Project window in the editor, or create them from the Create menu — fully editable;
- **Model-import artifacts**: prefabs generated automatically when importing glTF / FBX and other models (see [Asset Importing and Importers](assets-importing.md)) — read-only as a whole; edit the source model file and re-import.

Instantiation:

```csharp
var prefab = ...;                 // obtain the PrefabAsset through the asset system
GameObject? go = prefab.Instantiate();
scene.Add(go);                    // the instance already carries PrefabAssetId; adding it to the scene activates it
```

## Instance Identity and Nesting

`Instantiate` issues **new GUIDs** to every object and component in the instance tree while recording the template's original GUIDs as `SourceIdentifier`. As a result:

- two instances never share identifiers, so ID-addressed lookups and editor UI never cross-talk;
- overrides remain addressable — an instance's `PrefabAssetId` points back to the template asset, and `SourceIdentifier` points to the corresponding node in the template;
- nested prefabs are supported naturally: a subtree in the instance tree that already carries another `PrefabAssetId` (an inner prefab instance) is not re-stamped by the outer one.

## Property Overrides

Changes made on an instance relative to the template are stored as a `PropertyOverride` list on the **scene-side** instance object, not written into the `.prefab`:

- `Path` — the address of the overridden field: component fields take the form `{component Identifier}.{field path}`, and GameObject-level fields take the form `$.{field name}`;
- `Value` — an Echo value node;
- `Reason` — an optional human/AI note explaining **why** the change was made (an art decision, gameplay tuning, or a fix), handy when reading back later;
- `ModifiedAtUtcTicks` — when the change was made.

The GameObject also records `PrefabComponentCount` / `PrefabChildCount` snapshots to detect when the template has gained components or children that the instance has not yet synced; `ClearPrefabDataRecursive` reverts an instance tree back to plain objects. The editor's prefab overrides panel adds and removes overrides and applies/reverts them; see [Inspector](../editor/inspector.md).

## Offline Prefab Editing

`.prefab` is Echo text, and `xengine-cli` provides offline read/write (no editor launch):

```bash
# Read the hierarchy: root + recursive subtree, transforms, components
xengine-cli prefab-hierarchy --project <project path> --prefab Assets/Prefabs/Enemy.prefab

# Patch fields (the root or any descendant can be targeted; --dry-run previews without writing)
xengine-cli prefab-object-patch --project <project path> --prefab Assets/Prefabs/Enemy.prefab \
  --object <GameObject-identifier> \
  --patches '[{"path":"Transform/_localPosition/Y","value":"5"}]' \
  --idempotency-key <unique key> --intent "Raise the foundation to avoid clipping"
```

Key points:

- changing the **template** affects every instance that has not overridden that field;
- changing a **specific instance** means editing the scene-side property overrides (PropertyOverride), not the `.prefab` file;
- `--idempotency-key` guarantees repeated runs do not apply twice; every change is written to the operation journal (`.xengine/journal/`) together with `--intent`, and `journal-query` can replay and trace it — see [xengine-cli and MCP](../getting-started/cli-and-mcp.md).

## Relationship with Scenes

- Scene serialization additionally includes environment settings (sky, ambient light, fog, GI, baked lighting); a prefab holds only the object tree;
- scenes referencing prefabs and prefabs nesting prefabs all go through GUIDs;
- at build time prefabs enter bundles or pak as ordinary assets (see [AssetBundle and Packaging Collection](assetbundles.md));
- for writing component behavior see [Scenes and GameObjects](scene-gameobject.md) and [C# Scripting](../scripting/csharp.md).
