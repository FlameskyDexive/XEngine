# Package Manager

The Package Manager browses, installs, and updates feature packages (`com.xengine.*`). Menu entry: `Window/Package Management/Package Manager`; the window header has a **refresh** button that rebuilds the package catalog.

## Layout

- **Left sidebar**: two sections, Project / Sources; the bottom notes that package resolution is based on `manifest.json + lock`.
- **Middle list**: package names, versions, and status badges; above it are scope filter tabs, a search box, and sort by name ascending/descending.
- **Right details**: four tabs — Details / Versions / Dependencies / built-in samples.

## Filter scopes

| Filter | Meaning |
|---|---|
| All | All packages |
| In Project | Packages already in the current project manifest |
| Updates | Packages with available updates |
| With samples | Packages containing a `Samples~` directory |
| Registry | Packages from the npm registry |
| Built-in | Editor built-in packages |
| Embedded | Locally embedded packages |
| Local | Local path references (`file:`) |
| Git | Packages referenced by Git |

Packages in the list carry explicit states: **Available** (installable), **Installed**, **Installed Transitively** (pulled in as a dependency), **Built-in**, **Update Available**, **Unsupported**.

## Details pages

- **Details** shows the description, versions, documentation links and available actions. Use **Install** to add a package, **Update** or **Change** to switch versions and **Remove** to uninstall an eligible package. Installed registry, Git and built-in packages also offer **Custom**.
- **Versions**: the list of all available versions, with the currently installed one marked Installed; selecting another version switches the install target.
- **Dependencies**: the package's dependency relationships.
- **Built-in samples**: samples bundled with the package, each with an **Import** button that imports it into `Assets/`.

## Customize an installed package

Select an installed package and click **Custom** to move its contents into `Packages/<name>/` in your project.
This keeps the installed version and its `.meta` files even when a newer version is available or selected.
The operation stops if the destination already exists. The editor installation and original Git repository stay unchanged.

Find the package under **Embedded** with the **Custom** label. Click **Show Files** to open its folder and edit the files.
The manifest now uses `embed:<name>`. Custom packages stay out of **Updates**, have no version switcher and are skipped by CLI updates.
Commit the package folder together with `Packages/manifest.json` and `Packages/packages-lock.json` to share your changes.

Click **Remove** to open a confirmation dialog. Choose **Cancel** or press Esc to keep the package.
Confirming removes the project reference and moves the entire folder, including local edits, to `Library/RemovedPackages/`.
Click the success notification to open the backup folder. Save any files you want to keep before clearing `Library`.
If the editor loads the package by default, the project resumes using the built-in version.

## Version resolution rules

Package installs are written to the project's `manifest.json`, and the resolution result is recorded in the lock file. A package is looked up in this order: the project's `Packages/<name>/` (embedded) → editor built-in packages → `Library/PackageCache` (Git/registry cache) → the **npm registry** (official `com.xengine.*` packages have an implicit official source; scoped registries or an explicit `registry:` prefix can also be declared in the manifest; the offline fallback uses the local package cache). If the version pinned in the manifest is higher than the built-in version, resolution goes through the registry with the pinned version.

## Working with the CLI

For headless scenarios (CI, bulk machine setup), the `xengine-cli` package commands perform the same search/install/update/downgrade (see [Package management commands](../getting-started/cli-and-mcp.md)); both write the same manifest.json, and the editor's file watcher re-resolves and mounts packages automatically.

## Related pages

- A quick tour of each official package: [Package index](../packages/index.md)
- Rendering/effects packages: [Rendering and effects packages](../packages/rendering-fx.md)
- Custom packages and manifest details: [Project structure](../getting-started/project-structure.md)
