# Installation & requirements

There are three ways to obtain the XEngine editor and tools: the **XHub installer** (recommended),
**GitHub Releases archives**, and **building from source**.

## System requirements

- **OS**: Windows 10 or later (x64). The player can be built for Windows, Android, HarmonyOS, iOS,
  and Web (see [Platforms and publishing](../platforms/windows.md)).
- **GPU**: a graphics card supporting Vulkan, Direct3D 12, or OpenGL 4.1+; Web targets use
  WebGPU/WebGL2.
- **Building from source**: the [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0);
  Visual Studio 2022 17.8+, VS Code, or Rider all work as an IDE.
- **NuGet dependencies**: all come from nuget.org; the bundled third-party libraries ship as source
  code in the repository's `ThirdParty/` directory.

## Option 1: the XHub installer (recommended)

XHub is a standalone desktop app for project/version management that lets you browse and install
editor versions (multiple versions can coexist):

1. Download and launch XHub (published with the latest Release).
2. Go to the **Installations** page and pick a version to install; installation unpacks and
   registers the editor instance automatically.
3. [Ask AI to create and playtest your first game](ai-first-game.md) or create a project yourself with the Standard 3D template on the **Templates** page.

See the [XHub guide](xhub.md) for details.

## Option 2: GitHub Releases archive

1. Open the **Releases** page of the public repository and download the zip for your platform, for
   example `XEngine-<version>-win-x64.zip`.
2. Extract it to any directory and run `XEngine.Editor.exe` from the root.
3. (Optional) Verify integrity: each Release ships an `xengine-release.json` recording the SHA-256
   of every platform zip; the archive root contains the critical native dependencies
   (`slang-compiler.dll`, `dxcompiler.dll`, `dxil.dll`, `wgpu_native.dll`), and missing ones
   prevent shader compilation or graphics backend initialization.

## Option 3: build from source

```bash
git clone https://github.com/FlameskyDexive/XEngine.git
cd XEngine
dotnet restore XEngine.sln
dotnet build XEngine.sln -c Debug
dotnet run --project XEngine.Editor                 # or: --graphics=vulkan|d3d12|opengl
```

When launched without a project argument, the editor first opens the **launcher window**, where you
can create or select a project; pass `--project <project-path>` to skip the launcher and open a
project directly.

## Graphics backends

The editor and the player share the same RHI abstraction, with six backends: D3D12, Vulkan,
OpenGL, Metal, WebGPU, and WebGL2. On Windows desktop the default is to auto-select an available
backend; you can also specify one explicitly with `--graphics=<backend>`. Switching backends is a
common troubleshooting step when you hit rendering problems (see
[Build and publishing workflow](../platforms/build-publish.md)).
