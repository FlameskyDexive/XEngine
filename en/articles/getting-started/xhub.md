# XHub guide

XHub is XEngine's standalone desktop app for project/version management: discover and install
editor versions, create projects from templates, manage platform build toolchains, and launch the
editor.

## Main interface

The main navigation on the left is **Projects / Installations / Templates**, with
**Downloads / Settings** at the bottom.

## Installations: editor version management

- **Discovery**: reads the GitHub Releases list and release manifests of the public repository.
- **Download**: pick a version to download (progress shows on the Downloads page).
- **Install**: unpacks and registers an editor instance (`InstallationRecord`); multiple versions
  coexist without interfering with each other.
- **Launch**: start the editor from the installed list and open a project; launch progress is
  reported through lifecycle events.

## Templates: creating projects from templates

The Templates page currently offers the *Standard 3D* template: it generates the default
Standard Render Pipeline configuration (pipeline/renderer/Volume) and a sample scene. Template
creation reuses the editor's project creation flow, and the output matches the project structure
described in [Your first game](first-game.md).

## Projects: project management

The Projects page lists created/opened projects and can launch the corresponding installed
editor in one click.

## Modules: platform build toolchains

Each installed editor instance can install **platform build toolchain** modules on demand:

- **Android**: JDK / SDK / NDK (including license consent and sdkmanager automation);
- **HarmonyOS**: ohos-sdk (including the clang cross-compilation toolchain and the hdc deployment
  tool);
- **iOS**: locates the local Xcode and performs build preflight checks (no downloads needed).

See [Android platform](../platforms/android.md),
[HarmonyOS platform](../platforms/harmonyos.md), and
[iOS platform](../platforms/ios.md) for details.

## Downloads / Settings

The Downloads page shows in-progress download tasks; the Settings page manages XHub's own
preferences (install root directory, network, etc.).
