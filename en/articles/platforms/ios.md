# iOS platform

The XEngine player supports iOS (ios-arm64 device target and iossimulator-arm64 simulator
target). iOS signing, publishing, and device installation **must be done on macOS + Xcode**;
a Windows host can complete everything except the final signing/publishing. Other platforms:
[Windows](windows.md) · [Android](android.md) · [HarmonyOS](harmonyos.md) ·
[Web & mini-games](web.md).

## Toolchain: locate only, never download

Xcode is under Apple's license and cannot be redistributed, so the iOS platform module
(`com.xengine.platform.ios`) is a **locator + preflight module** that downloads nothing:

- Locate chain: `xcode-select -p` → the `DEVELOPER_DIR` environment variable → `xcodebuild` on
  the `PATH`, with `xcodebuild -version` validating the minimum version.
- Hosts with only the command-line tools but no full Xcode are reported as "degraded", with
  install guidance.
- On a Windows host the module drives the **signing preflight checklist**: Xcode location
  status, signing plan validity (`.mobileprovision` parsing works on Windows already), and size
  budgets — everything except the final signing/publishing can be prepared in advance.
- Command-line entry: `XEngine.Editor --install-platform-tools ios` (runs the locator only).

## Build settings

iOS builds are carried by the `.buildprofile` (iOS platform card). Common items:

- **ApplicationId**: application identifier (bundle id).
- **TeamId / SigningCertificate / ProvisioningProfilePath**: the signing trio; Debug uses
  automatic signing + an Apple Development certificate, Release must explicitly specify a
  provisioning profile.
- **UseSimulator**: build the simulator variant targeting `iossimulator-arm64` (interpreter
  enabled, convenient for development-time compatibility).
- **DeploymentDeviceUdid**: the target device for Build & Run.
- **Size budgets**: per-category package/managed/native/asset/shader budgets; builds fail when
  over budget.

## Build flow

- Player source generation is cross-platform: you get a relocatable `net11.0-ios` project
  (UIKit view controller + Metal layer host).
- Device builds use AOT; simulator builds enable the interpreter.
- Publishing and installation happen on macOS: `dotnet publish -r ios-arm64` → codesign →
  `xcrun devicectl` installs to the device. Xcode is located via `DEVELOPER_DIR` /
  `xcode-select`; minimum version 16.0.
- On non-Mac hosts the build generates the sources and reports the missing Mac steps with a
  clear error (never a half-finished executable).

## Graphics backend

On iOS **Metal is the only backend** (`Auto` means Metal). Shader variants are collected and
packed for the Metal target.

## Storage paths

`Application.PersistentDataPath` points to the app's Documents directory (preserved with the
app, included in backups); read-only package assets and caches go through the platform virtual
file system, and game code always uses the `Application` path APIs.

## Writing platform differences correctly

Game script compilation carries only `XENGINE` and the version define — **`#if XENGINE_IOS` is
dead code in game code**. Use runtime checks for iOS-specific logic:

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.iOS)
{
    // iOS-specific logic (notch/Dynamic Island safe areas, haptics, etc.)
}
```

Mobile window information such as safe areas is read through the same `Window` members on all
platforms (empty values on desktop); do not split code with conditional compilation. For the
unified build/publish story see [Build & publish](build-publish.md).
