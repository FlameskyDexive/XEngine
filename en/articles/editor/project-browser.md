# Project browser

The Project window browses all of the project's assets: the `Assets/` directory and the contents of installed packages (Packages). Menu entry: `Window/General/Project`.

## Folders and navigation

- The left side is a **folder tree** rooted at Assets and Packages, including a **Favorites** area; the right side is the content view of the current folder.
- The breadcrumb lists every level from `Assets` down to the current directory and can be clicked to jump; the tool strip provides back/forward navigation.
- Double-clicking an asset opens it with the associated tool: scripts go to the IDE, scenes/prefabs to the editor, and shader graphs, effect graphs, etc. to their own visual windows.

## View options

Adjustable from the context menu or the view menu (View Options):

- **One Column / Two Columns**: a single-column tree or a two-column "tree + content" layout;
- **List / Grid View**: list or thumbnail grid, with adjustable thumbnail size;
- **Show Extensions**: show file extensions;
- **Sort By**: by name, ascending/descending;
- **Filter**: filter problem assets by **import errors / import warnings**, show hidden files, **Show Hidden Packages**, group by type (Group By Type).

The search box supports name filtering, and searches can be **saved as Saved Searches** (stored in project settings, available across sessions; when reopened with stale content it asks whether to overwrite).

## Creating assets

Right-click a folder or empty space → **Create** (the same source as the `Assets/Create` main menu): Folder, Prefab, C# Script, Assembly Definition, Shader, Shader Graph (Lit / Unlit), Animation Clip, Sprite Atlas, Standard Pipeline Asset (with Renderer), etc.; feature packages append their own entries. The context menu also has **Import New Asset** to import through the system file dialog.

## Context menu reference

| Entry | Description |
|---|---|
| Open / Show in Explorer | Open the asset / locate it in the system file manager |
| Properties | Opens the Properties floating window to inspect the asset |
| Add to Favorites / Remove from Favorites | Favorite or unfavorite folders and searches |
| Create / Import New Asset | Create new / import from outside |
| Rename / Delete | Rename / delete (deleting shows a confirmation dialog) |
| Copy Path / Copy Physical Path / Copy GUID | Copy the asset's relative path / system path / GUID |
| Reimport (Reimport All) | Reimport the selected assets / all assets |
| Export Package | Packs the selected assets (including whole folders) into a `.xenginepackage` file, re-importable via Assets → Import Package |

## Moving, renaming, and GUIDs

- **Drag** files and folders to move them; dragging a model or prefab into the Scene viewport creates an object directly, and dropping it on an Inspector slot completes the reference assignment.
- On move/rename the engine keeps references intact through the GUID in `.meta` (`AssetRef` fields in scenes, prefabs, and materials all resolve by GUID), so no dangling references are produced.
- Exception: **script files do not yet support renaming inside the editor** — the class-name/file-name convention would break the code, so rename them together with the class name in the IDE.

## Relationship with packages

The Packages subtree shows the contents of installed packages read-only; you can search and view inside it (modifying packages goes through the Package Manager — see the [Package Manager](package-manager.md)). The project can also directly import assets in external engine formats (such as Unity `.prefab`/`.mat`/`.mesh` YAML), sniffed and converted by the unityimporter package — this is an [import compatibility](../guide/assets-importing.md) capability, unrelated to the runtime.

## Related pages

- .meta and GUID rules: [Project structure](../getting-started/project-structure.md)
- The various importers and their parameters: [Asset importing and Importers](../guide/assets-importing.md)
- The asset panel in the Inspector: [Inspector window](inspector.md)
