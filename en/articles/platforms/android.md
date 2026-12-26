# Android platform

The XEngine player supports Android (ARM64 primary, plus x64 and armeabi-v7a targets). The
build host currently must be Windows x64. Other platforms: [Windows](windows.md) ·
[HarmonyOS](harmonyos.md) · [iOS](ios.md) · [Web & mini-games](web.md).

## One-click toolchain install

The build host needs the .NET 11 SDK and its `android` workload. After upgrading,
run Resolve/Lock again to generate a toolchain lock for `net11.0-android`.

After installing the platform module `com.xengine.platform.android`, click **Download & Install
Toolchain** on the platform card in the Build window (or run
`XEngine.Editor --install-platform-tools android --accept-sdk-licenses` on the command line).
All components are downloaded and installed automatically into the managed SDK root
(`%LOCALAPPDATA%\XEngine\PlatformSDKs\android\`):

| Component | Source (direct official channels) |
|---|---|
| JDK 17 (Temurin) | Adoptium distribution |
| cmdline-tools / platform-tools / build-tools / platforms;android-36 / NDK r28 | Fetched from official sources via `sdkmanager` |
| bundletool | Official distribution |

Android SDK licenses must be **explicitly accepted** (checkbox in the editor dialog, or pass
`--accept-sdk-licenses` on the command line); they are never accepted non-interactively by
default. After installation, the resolved JDK/SDK/NDK/bundletool paths are written to editor
settings (only empty slots are filled; user-configured values are not overwritten), then the
usual toolchain Resolve/Lock session runs. The resolver semantics are unchanged — the module
only handles "fetching" and does not replace "validation".

## Build settings

Android builds are carried by the `.buildprofile` (Android platform card). Common items:

- **ApplicationId / VersionCode**: package name and version code.
- **MinSdkVersion / TargetSdkVersion**: defaults 24 / 36.
- **OutputMode**: `ExportProject` (export a re-workable project) / `Apk` / `Aab` (via
  bundletool).
- **Runtime Backend** selects CoreCLR or NativeAOT. For NativeAOT, select one **NativeAOT ABI**
  per build, either `arm64-v8a` or `x86_64`. The current `.buildprofile` stores the choice separately
  from the CoreCLR ABI list. Older single-ABI profiles keep their supported target.
  See [IL Interpreter](../scripting/ilinterpreter.md) for hot updates.
- **Texture compression and size budgets**: maximum texture size and compression quality, plus
  per-category package/managed/native/asset/shader size budgets (builds fail when over
  budget).
- **DeploymentDeviceSerial**: the physical device serial used by Build & Run.

With `ExportProject`, check `runtimeBackend`, `abi` and `runtimeIdentifier` in the generated
`xengine-android-project.json`. Select `Apk` or `Aab` and complete packaging to verify the
native libraries and package.

## Graphics backend

Mobile targets support only **Vulkan** (`Auto` means Vulkan). Shader variants are collected and
packed for the Vulkan target.

## Signing and deployment

- When no release signing is configured, the build automatically generates/reuses a debug
  keystore for signing, so the output installs on devices out of the box.
- **Build & Run** installs and launches through the locked adb, enabling direct on-device
  iteration from inside the editor.

## Runtime behavior

- **Permissions**: runtime permissions use the unified API —
  `PlatformServices.GetPermissionStatus` / `RequestPermissionAsync`
  ([API reference · XEngine.Runtime](xref:XEngine.Runtime)). The engine serializes permission
  prompts into a queue and supports cancellation and status callbacks;
  `ShouldShowPermissionRationale` / `TryOpenApplicationSettings` handle post-denial guidance.
- **Asset paths**: `StreamingAssetsPath` maps to a virtual file system over `assets/` inside
  the APK; `PersistentDataPath` points to the app's private writable directory.
- **Input**: touch input goes through the unified input system, coordinate transforms are
  handled by the platform layer, and game code uses the unified input API (see
  [Input](../guide/input.md)).
- **Screen orientation**: `PlatformServices.TrySetScreenOrientation` sets orientation and the
  auto-rotation policy.

## Writing platform differences correctly

Game script compilation carries only `XENGINE` and the version define — **`#if XENGINE_ANDROID`
is dead code in game code**. Use runtime checks for Android-specific logic:

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Android)
{
    // Android-specific logic (touch UI, permission requests, etc.)
}
```

For the unified build/publish story and per-platform profiles see
[Build & publish](build-publish.md).
