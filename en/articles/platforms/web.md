# Web & mini-game platforms

The XEngine player can be built for the **browser (WebAssembly)** as well as the **WeChat
mini-game** and **Douyin mini-game** containers. All three share one Web pipeline
(.NET 10 + browser-wasm), distinguished by the build profile's sub-target. Other platforms:
[Windows](windows.md) · [Android](android.md) · [HarmonyOS](harmonyos.md) · [iOS](ios.md).

## Toolchain

Web targets need the **wasm-tools** workload of the .NET 10 SDK:

```bash
dotnet workload install wasm-tools
```

Build & Run to mini-game containers also needs the corresponding developer tools' CLI:

| Target | Requirement | Located via |
|---|---|---|
| WeChat mini-game | WeChat DevTools | Default install path, or the `WECHAT_DEVTOOLS_CLI` environment variable |
| Douyin mini-game | Douyin DevTools | The `DOUYIN_DEVTOOLS_CLI` environment variable or `PATH` |

Use `XEngine.Editor --verify-web-toolchain` for a toolchain health check (workload, plus
location and version of both CLIs).

## Build settings

Web builds are carried by the `.buildprofile` (Web platform card). Common items:

- **SubTarget**: `Browser` / `WeChat` / `Douyin`.
- **GraphicsMode**: `WebGpuWithWebGL2Fallback` (default, probed at runtime) or `WebGL2Only`.
- **ApplicationId**: the mini-game's app id (`WeChatAppId` / `DouyinAppId`; not needed when
  building the Browser target).
- **CanvasSelector**: page canvas selector (default `#canvas`).
- **DeviceOrientation**: landscape/portrait (mini-game containers).
- **UseBrotliWasmOnly**: Brotli-compressed wasm delivery.
- **CdnBaseUrl**: asset CDN prefix, for hosting content on a static CDN.
- **MaxTextureSize / texture variant formats**: texture downgrading for Web/mini-game targets.
- **ExportProject mode**: export only the relocatable player project and skip publish
  (handy for running your own CI/CD or integrating your own page).

## Graphics backends

- **WebGPU** (built into browsers) is preferred, falling back to **WebGL 2.0 / OpenGL ES 3.0**
  when probing fails.
- **Douyin mini-games force WebGL2** (the build also disables WASM SIMD for container
  compatibility); WeChat uses WebGPU when the WebGPU preview is available, otherwise it falls
  back to WebGL2.
- On desktop, `--graphics=webgl2` uses the same backend for development-time comparison.

## Build output and adaptation

The Browser target produces a standard `wwwroot` (with `_framework`) via
`dotnet publish -p:IsBrowserTarget=true`, ready for static hosting. The WeChat/Douyin targets
generate the corresponding mini-game project and adaptation layer on top of the publish output:
the adapters use the host-provided WebAssembly instantiation interface (`WXWebAssembly` /
`TTWebAssembly`) to load the wasm and present it on a WebGL2 canvas.

## Mini-game platform API

Mini-game container capabilities are exposed through the unified entry point
`MiniGamePlatform` (`XEngine.Runtime.Platforms.Browser` namespace): container type
(`PlatformKind`), safe area, memory warning events (`OnMemoryWarning`), short/long vibration,
keep-screen-on, update checks, and asset cache clearing. The browser target and both mini-game
containers implement the same interface, so game code needs no forks.

## Size and loading

Web/mini-game targets constrain assets by mobile budgets: maximum texture size and texture
variant formats downgrade at import time, wasm is delivered Brotli-compressed, and content can
be hosted entirely on a CDN. Put dynamically loaded assets into the AssetBundle collection
configuration (see [AssetBundle & build collection](../guide/assetbundles.md)) and deliver them
from the CDN prefix.

## Writing platform differences correctly

Game script compilation carries only `XENGINE` and the version define — **`#if XENGINE_WEB` is
dead code in game code**. Use runtime checks for Web/mini-game-specific logic:

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Browser)
{
    // Web / mini-game-specific logic
}
```

Distinguish mini-game container sub-types with `MiniGamePlatform.PlatformKind`
(Browser / WeChat / Douyin). For the unified build/publish story see
[Build & publish](build-publish.md).
