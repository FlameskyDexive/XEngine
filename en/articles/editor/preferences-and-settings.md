# Preferences & Project Settings

The two settings windows have a clear division of labor: **Preferences** stores preferences for "the editor on this machine" (applies across projects), while **Project Settings** stores configuration for "this project" (travels with the project and is exported to builds as needed). Entries: `Window/General/Preferences` and `Window/General/Project Settings` (the Edit menu has same-named entries too).

## Preferences

Category navigation on the left plus a search box on top (filters by setting name, jumping straight to the category containing the match):

| Category | Contents |
|---|---|
| **General** | Theme, font mode, UI language, UI scaling, default project path, autosave, reimport on focus, on-demand rendering, thumbnail size, Hierarchy window behavior and icon mode, etc. |
| **Colors** | Editor colors: the palette and semantic tokens (Semantic Tokens) |
| **External Tools** | External Script Editor (auto-detect or specify the IDE and its launch arguments), Graphics Backend (auto or a specific backend) |
| **GI Cache** | Size and cleanup of the global illumination cache |
| **Diagnostics** | Editor diagnostic toggles and Incremental UI Caching |
| **Shortcuts** | Viewing all shortcuts, rebinding, conflict detection, and Reset All |

### Shortcut rebinding

The Shortcuts page lists every entry by category (Global / Scene / Hierarchy / Project / Graph Editor / Game View, etc.): clicking a binding enters rebind state, where you set the main key and Ctrl/Shift/Alt modifiers; on conflict the affected entries are listed. Overrides persist in the editor settings file, and Reset All restores every default.

### Maintenance

The General category provides maintenance operations (clearing the various editor caches); the GI cache's size limit and clearing live in the GI Cache category.

## Project Settings

The left side lists all settings pages in registration order, with the same search on top; changes take effect immediately and go through unified Undo. Pages marked "export to build" are exported together with player builds.

| Settings page | Contents |
|---|---|
| **General** | Project name, company information, and other basic settings |
| **Editor** | How this project behaves in the editor (colors, etc.) |
| **Player** | Player window defaults: default screen orientation and auto-rotation for the four orientations, Keep Screen On, Target Frame Rate |
| **Tags & Layers** | Tag and Layer definitions; the Hierarchy context menu's Tag/Layer submenus jump here |
| **Packages** | Project-side configuration related to the package manifest |
| **Physics** | Global physics (2D/3D) parameters |
| **Time** | Fixed Timestep (the FixedUpdate step), Max Fixed Iterations, default Time Scale |
| **Audio** | Global audio output and mixing parameters |
| **Assets** | Global asset pipeline behavior |
| **Quality** | Quality levels and each level's pipeline/shadow/anti-aliasing configuration |
| **Graphics** | Graphics settings such as render pipeline asset (Scriptable Render Pipeline asset) assignment |
| **Build** | Build targets and output configuration |
| **AssetBundles** | AssetBundle collector configuration |

Feature packages can register their own settings pages (they appear in the same list). The Graphics page's pipeline assignment pairs with the [Standard Render Pipeline](../guide/rendering-pipeline.md); the Quality and Build pages connect to quality tiers and the build flow respectively (see [Build and publish process](../platforms/build-publish.md)).

## How the two persist

- Preferences live in the **editor-global** settings file (user directory) and survive switching projects;
- Project Settings live **inside the project** (the .xengine project and settings assets) and are committed and distributed with it.

## Related pages

- The pipeline behind Quality/Graphics configuration: [Standard Render Pipeline](../guide/rendering-pipeline.md)
- Using Tags/Layers in physics and navigation: [Physics system](../guide/physics.md), [Navigation system](../guide/navigation.md)
- The full table of shortcut defaults: [Editor overview](overview.md)
