# wgpu-native

Pinned [wgpu-native](https://github.com/gfx-rs/wgpu-native) binaries used by the desktop
WebGPU graphics backend (`XEngine.Runtime/Graphics/Backends/WebGPU`).

- **Version**: see `VERSION` (currently `v29.0.1.1`)
- **Header**: unified `webgpu.h` (`WGPUStringView`, `WGPUFuture`, `wgpuInstanceWaitAny`)
- **Desktop host**: `DllImport("wgpu_native")`
- **WASM host**: the same C# P/Invoke surface; emdawnwebgpu is linked later by the browser player

This directory vendors **only** the unified `webgpu.h` ABI. wgpu-native extras from `wgpu.h`
(`WGPUInstanceExtras`, native features, …) stay out of the shared binding so the C# backend can
target emdawnwebgpu without a second ABI.

## Layout

```
include/webgpu/webgpu.h          # locked header, do not edit
runtimes/win-x64/native/wgpu_native.dll
VERSION
```

Linux / macOS RIDs are added when those desktop hosts are wired. Do not commit `.lib`, `.pdb`,
or the upstream zip.

## Windows queue and presentation errors

Windows x64 uses the source release at `6aed50955d934ac36049ba8d002034841633ae02`
with [the local patch](queue-errors.patch). The original v29.0.1.1
`wgpuQueueSubmit` aborts its caller when wgpu-core returns an error. The
patch routes the error to the same queue error sink used by buffer writes,
so a driver loss first reported at submission can reach the managed host.
The patch also reports surface configuration, acquisition, presentation
and discard errors. If discard stops at its device-validity check, the
texture still holds the Vulkan swapchain semaphore. Detach the raw image
before releasing the surface to avoid an abort during shutdown.

The 228 exported
symbols and the public header are unchanged. Android and browser players
use their respective upstream libraries.

Two fresh Windows builds with Rust 1.93.0, the locked dependency graph,
MSVC x64 and libclang from NDK 29.0.14206865 produced SHA-256
`FCDDEAE55BA809B3488884EAA863B63CAA8853ABAD81438D932F8036DF87AC6B`. Other toolchain
versions may change the binary. The regression test checks the hash for
the default library. Only pass an explicit path for a known patched candidate.
The test invalidates one isolated logical device and creates a replacement.

```powershell
# Use PowerShell 7 in a Visual Studio x64 developer shell.
# Put libclang and its dependencies on PATH and set LIBCLANG_PATH.
$work = Join-Path $env:TEMP ("xengine-build-" + [guid]::NewGuid())
./Tools/Build-WgpuNativeWindows.ps1 -Workspace $work
dotnet run --file Tools/validate_webgpu_native_loss.cs -- "$work/target/release/wgpu_native.dll"
dotnet run --file Tools/validate_webgpu_native_loss.cs
foreach ($phase in 'submit','acquire','present','resize') {
    foreach ($mode in 'off','on') {
        dotnet run --file Tools/validate_webgpu_native_loss.cs -- --host --loss-at=$phase --render-thread=$mode
    }
}
dotnet run --file Tools/validate_webgpu_recovery.cs
dotnet run --file Tools/validate_webgpu_submissions.cs -- --threaded
```

The hidden host test deliberately loses its own device. It checks for
one main-thread notification, no successful presentation for the failed
frame and orderly shutdown. It does not issue a driver reset.

The script leaves the installed runtime untouched. When refreshing upstream,
verify the source revision, header, patch, native queue test and binary
hash together. Keep the original upstream version string embedded at build
time and document local changes here.

Licenses: wgpu-native is MIT OR Apache-2.0; `webgpu.h` is BSD-3-Clause. See
`THIRD_PARTY_NOTICES.md` in the repo root.
