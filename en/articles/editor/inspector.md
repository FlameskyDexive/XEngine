# Inspector window

The Inspector edits the selected object's component properties or asset settings. Menu entry: `Window/General/Inspector`; there is also a **Properties** window (`Window/General/Properties`, shortcut Alt+P) that opens a compact floating window focused on editing a single object.

## Editing GameObjects

With a [GameObject](xref:XEngine.Runtime.GameObject) selected, the Inspector shows, top to bottom:

1. **Object header**: the enabled checkbox, name, and other basic information;
2. **Component list**: Transform and the other components; each component has an enabled checkbox and a collapsible panel;
3. **Add Component** button: browses all addable components by category (the same source as the **Component** main menu).

The context menu on a component header offers Reset (restore defaults), Remove (remove the component), and reordering components.

Batch editing of component properties follows multi-object selection: for several objects selected together, a common field edited once applies to all targets; adding a component likewise adds it to every selected object.

Common interactions:

- **Drag-and-drop assignment**: drag an asset from the Project window onto a component's asset slot to complete the reference; dropping a GameObject onto a component field makes the engine automatically find a matching component on it and fill that in.
- **Clicking an asset slot** highlights (pings) the asset in the Project window; **double-clicking an empty slot** opens the asset picker.
- Numeric input fields support **arithmetic evaluation**: type `10+10` or `360/3`; the operators `+ - * / ^` and parentheses are supported, evaluated on Enter.
- Property changes go through unified Undo (Ctrl+Z / Ctrl+Y).

## Multi-object editing

With multiple GameObjects selected together, the Inspector shows a unified property grid for common components: common fields are edited in batch, and fields with differing values keep their own values; the panel header shows how many objects are currently selected.

## Debug mode

The Inspector supports **Debug mode**: instead of each component's custom editor, it shows the raw field grid (including private fields; private fields with `[SerializeField]` are editable, otherwise read-only). Assets can likewise be viewed in Debug mode to see their raw data. This is very useful for troubleshooting serialization issues and confirming whether a field is actually being saved.

## Properties window

`Window/General/Properties` (shortcut Alt+P; the Hierarchy and Project context menus also have a Properties entry) opens an independent inspector host: its content is the target's full property panel, and the top tool strip carries a **Lock toggle** — locked, it pins the current target; unlocked, it follows the main window's selection changes. The top also offers a collapsible **preview area** (mesh/material/prefab assets show a preview picture). Well suited to a side-by-side workflow with the Scene view, tweaking parameters while arranging the scene; shows hint text when there is no target.

## Editing assets

With an asset selected, the Inspector switches to asset inspection:

- **Import Settings**: shows the import parameter panel for the asset type; Save and Reimport saves and reimports, Reimport reimports with the current settings;
- **Asset information**: relative path, GUID, Importer type, main resource type, last modified time; it also lists relationships in both directions — **Dependencies** and **Used By**. Checking Used By before changing or deleting an asset is a good habit;
- **Sub Assets**: meshes/materials embedded in a model appear as sub-entries; you can view their read-only properties or extract them into standalone assets;
- **Mesh preview**: mesh assets have an interactive preview with display modes such as Shaded / UV Checker / UV Layout / Vertex Color / Normals / Tangents / Blendshapes, with wireframe overlay; animated meshes can play a preview and scrub clips on a timeline;
- **Model import tabs**: the import panel for model assets is organized into Model / Rig / Animation / Materials tabs; the command-line capture tool locates tabs the same way (`--select-asset-tab`).

## Related pages

- How custom components render in the Inspector (property serialization and custom editors): [Scenes and GameObjects](../guide/scene-gameobject.md), [Prefabs and serialization](../guide/prefab.md)
- Import settings details: [Asset importing and Importers](../guide/assets-importing.md)
- Locating assets quickly: [Project browser](project-browser.md)
