# Windows platform

Windows is XEngine's primary development and release platform: the editor itself runs on
Windows, and the desktop player (Windows/Linux/macOS share one desktop pipeline) builds from
here. Other platforms: [Android](android.md) · [HarmonyOS](harmonyos.md) · [iOS](ios.md) ·
[Web & mini-games](web.md).

## Runtime requirements

- .NET 10 runtime: the player can be built **self-contained** (SelfContained, runtime embedded)
  or framework-dependent; publishing as a single file is optional.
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

Windows builds are produced by the desktop pipeline (the `.buildprofile` carries
SelfContained / PublishTrimmed / target RID and other settings). Build from the Build window,
or build headlessly with `xengine-cli build --platform desktop`. For the full flow see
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
