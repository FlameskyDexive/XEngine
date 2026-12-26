# Windows platform

Windows is XEngine's primary development and release platform: the editor itself runs on
Windows, and the desktop player (Windows/Linux/macOS share one desktop pipeline) builds from
here. Other platforms: [Android](android.md) · [HarmonyOS](harmonyos.md) · [iOS](ios.md) ·
[Web & mini-games](web.md).

## Runtime requirements

- Only framework-dependent CoreCLR players require a preinstalled .NET 11 runtime.
- Graphics device: a GPU supporting one of Direct3D 12 / Vulkan / OpenGL (desktop core
  context).

## Graphics backends

On Windows, `GraphicsBackend.Auto` probes in the order **Direct3D12 → Vulkan → OpenGL** and the
first backend that initializes successfully wins; macOS automatically uses Metal, and Linux
automatically uses Vulkan. For diagnostics you can override explicitly:

```bash
MyGame.exe --graphics=d3d12    # or vulkan / opengl / webgpu / webgl2 / null
```

The environment variable `XENGINE_GRAPHICS_BACKEND` is also supported. On desktop, `WebGPU` is
for development and cross-backend comparison and is never picked by Auto; `null` is the
graphics-device-free headless backend for dedicated servers and automated testing.

## Window and input

The desktop player is driven by the `Window` facade: title, size, position, VSync, focus, and
DPI scaling are all cross-platform members. **Note: platform-specific members (such as mobile
safe areas and back-button events) exist on the desktop facade too** — their values are just
empty or their events never fire. Do not fence them off with `#if`; check at runtime uniformly
(see "Platform differences" below).

## Storage paths

| Path | Meaning |
|---|---|
| `Application.DataPath` | Directory of the player executable (project root in the editor) |
| `Application.StreamingAssetsPath` | Read-only assets shipped with the package (`<DataPath>/Content` on desktop) |
| `Application.PersistentDataPath` | Writable, preserved across updates (on Windows, a directory under `%LOCALAPPDATA%` organized by company/product name) |
| `Application.TemporaryCachePath` | Temp directory the system may clean up |

## Headless running

Adding `--headless` (or the Null backend) runs in environments without a window or GPU:
gameplay, physics, and scripts advance as usual, only without rendering. Pair it with
`xengine-cli run-headless` for automated verification — see
[Build & publish](build-publish.md).

## Build and publish

In the Build window, select a desktop profile, set the platform to Windows, and choose a runtime backend.

| Runtime backend | Deployment |
|---|---|
| CoreCLR (JIT) | Uses the installed .NET runtime by default. Self-Contained bundles the runtime and optionally compresses the player into a single file. Both modes use the JIT. |
| NativeAOT | Compiles the player ahead of time and includes the runtime. On Windows, install the Visual Studio Desktop development with C++ workload. |

Build desktop NativeAOT players [on the target operating system](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile).
Check the build log for the target RID and deployment mode, or read `runtimeBackend` in
`package-size-report.json`. Native plugins can still ship as DLLs.

Use Custom Output Directory sets the path for this profile. The editor prompts separately
before replacing a previous player with the same name. It removes obsolete runtime files only
when they still match the previous build inventory. For older builds without an inventory,
use an empty directory the first time you switch backends.

For headless builds use `xengine-cli build --platform desktop`. For the full flow see
[Build & publish](build-publish.md).

## Writing platform differences correctly

Game script compilation carries only `XENGINE` and the version define — **`#if XENGINE_WINDOWS`
is dead code in game code**. Use runtime checks for desktop-specific logic:

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Windows)
{
    // Desktop window-specific logic
}
```

The `ApplicationRuntimePlatform` enum covers Windows / Linux / MacOS / Android / iOS /
HarmonyOS / Browser and detects the **current runtime environment**, so it holds in any build.
