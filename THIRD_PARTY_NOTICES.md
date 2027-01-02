# Third-Party Notices

This file documents third-party software vendored into this repository.

---

## Anthology (XEngine.* libraries)

- **Source**: https://github.com/XEngine/Anthology
- **Vendored version**: 2.8.6
- **License**: MIT
- **Location in this repo**: `ThirdParty/`

The following libraries from the Anthology monorepo are included as source under
`ThirdParty/` and consumed via `ProjectReference`:

| Package | Path |
|---|---|
| XEngine.Clay | `ThirdParty/Clay/` |
| XEngine.Crumb | `ThirdParty/Crumb/` |
| XEngine.Drift | `ThirdParty/Drift/` |
| XEngine.Echo | `ThirdParty/Echo/` |
| XEngine.Graphite | `ThirdParty/Graphite/` |
| XEngine.Origami | `ThirdParty/Origami/` |
| XEngine.Paper | `ThirdParty/Paper/` |
| XEngine.Photonic | `ThirdParty/Photonic/` |
| XEngine.Quill | `ThirdParty/Quill/` |
| XEngine.Rosetta | `ThirdParty/Rosetta/` |
| XEngine.Scribe | `ThirdParty/Scribe/` |
| XEngine.Slang | `ThirdParty/Slang/` |
| XEngine.Unwrapper | `ThirdParty/Unwrapper/` |
| XEngine.Vector | `ThirdParty/Vector/` |
| XEngine.Wicked | `ThirdParty/Wicked/` |

### Anthology MIT License

```
MIT License

Copyright (c) 2026 Wulferis

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## Slang compiler native binaries

- **Source**: https://github.com/shader-slang/slang
- **Vendored version**: 2026.12 (release tag `v2026.12`)
- **License**: MIT (see https://github.com/shader-slang/slang/blob/master/LICENSE)
- **Location in this repo**: `ThirdParty/Slang/Native/lib/<RID>/`

Pre-built native libraries for 6 RIDs (windows-x64, windows-arm64, linux-x64,
linux-arm64, macos-x64, macos-arm64) are committed to the repository so that the
build does not require network access. Each RID ships three binaries:
`slang-compiler`, `slang-glsl-module`, and `slang-glslang`.

The fetch script at `ThirdParty/Slang/Native/UpdateSources.cs` documents how these
binaries are obtained from the upstream Slang GitHub release.

---

## K4os.Compression.LZ4

- **Source**: https://github.com/MiloszKrajewski/K4os.Compression.LZ4
- **Consumed as**: NuGet package (`K4os.Compression.LZ4`, referenced by `XEngine.Runtime.csproj`)
- **License**: MIT
- **Used for**: LZ4 block compression of the AssetBundle container data region

The AssetBundle system (see `docs/superpowers/specs/2026-07-29-assetbundle-system.md`) uses
`K4os.Compression.LZ4.LZ4Codec` to compress bundle payloads in fixed blocks; decompression is on
demand via the per-block offset table so individual assets can be read without decompressing the
whole bundle.

### K4os.Compression.LZ4 MIT License

```
MIT License

Copyright (c) 2017-2023 Milosz Krajewski
```

---

## Box2D.NET

- **Source**: https://github.com/ikpil/Box2D.NET
- **Consumed as**: vendored source in [ThirdParty/Box2D.NET](ThirdParty/Box2D.NET) with [local changes](ThirdParty/Box2D.NET/PATCHES.md), referenced by `XEngine.Runtime.csproj`
- **Vendored at**: [5efc96d](https://github.com/ikpil/Box2D.NET/tree/5efc96def866edbb4e5a9368d84de5bf8c2dcaca), matching Box2D.NET 3.1.654
- **License**: MIT
- **Used for**: Per-scene Physics2D (`PhysicsWorld2D`, Rigidbody2D, colliders). One engine unit is one meter. Reproducible only for the same platform, library version, and fixed step.

### Box2D.NET MIT License

```
MIT License

Copyright (c) 2022 Erin Catto
Copyright (c) 2025 Choi Ikpil

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## Jitter Physics 2

- **Source**: https://github.com/notgiven688/jitterphysics2
- **Consumed as**: vendored, modified source (`ThirdParty/Jitter2/`, `ProjectReference` from `XEngine.Runtime.csproj`). Previously the `Jitter2` NuGet package.
- **Vendored at**: commit `8bf70b32` (`2.8.9-1-g8bf70b32`)
- **License**: MIT
- **Used for**: Per-scene 3D physics (`PhysicsWorld`, `Rigidbody3D`, colliders, joints, character controller, queries). Local patches are listed in `ThirdParty/Jitter2/PATCHES.md`.

### Jitter2 MIT License

```
MIT License

Copyright (c) Thorben Linneweber and contributors
```

---

## RectpackSharp

- **Source**: https://github.com/ThomasMiz/RectpackSharp
- **Consumed as**: NuGet package (`RectpackSharp` 1.2.0, referenced by `XEngine.Runtime.csproj`)
- **License**: MIT
- **Used for**: Deterministic SpriteAtlas rectangle packing. Rotation is disabled so nine-slice, normal maps, and pixel-perfect sampling stay axis-aligned.

### RectpackSharp MIT License

```
MIT License

Copyright (c) 2020 Thomas Mizrahi
```

---

## Magick.NET

- **Source**: https://github.com/dlemstra/Magick.NET
- **Consumed as**: NuGet package (`Magick.NET-Q16-HDRI-AnyCPU` 14.17.2, referenced by `XEngine.Runtime.csproj`)
- **License**: Apache License 2.0 (https://github.com/dlemstra/Magick.NET/blob/main/License.txt)
- **Used for**: Texture decode and PSD layer names in `PsdImporter`. Layer sprites are not generated in headless imports.

---

## AsepriteDotNet

- **Source**: https://github.com/AristurtleDev/AsepriteDotNet
- **Consumed as**: NuGet package (`AsepriteDotNet` 1.9.1, referenced by `XEngine.Editor.csproj`)
- **License**: MIT
- **Used for**: Aseprite frames, tags, and slices in `AsepriteImporter`. Header-only files fall back to the engine's CPU chunk reader.

### AsepriteDotNet MIT License

```
MIT License

Copyright 2024 Christopher Whitley

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

---

## DotRecast

- **Source**: https://github.com/ikpil/DotRecast (C# port of Recast Navigation / recast4j)
- **Vendored version**: local snapshot of upstream (2026-08-15)
- **License**: zlib
- **Location in this repo**: `ThirdParty/DotRecast/`
- **Used for**: NavMesh baking and runtime pathfinding (`Packages/com.xengine.ai.navigation/`)

Original Recast Navigation: https://github.com/recastnavigation/recastnavigation  
recast4j: https://github.com/ppiastucki/recast4j

Vendored modules: `DotRecast.Core`, `DotRecast.Recast`, `DotRecast.Detour`,
`DotRecast.Detour.TileCache`, `DotRecast.Detour.Crowd`, `DotRecast.Detour.Dynamic`.
The Recast demo, Recast.Toolset, and Detour.Extras trees are not vendored.

Refresh: `powershell -File ThirdParty/DotRecast/UpdateSources.ps1 <DotRecast-checkout>`

### zlib License

```
Copyright (c) 2015 Mikko Mononen memon@inside.org, Piotr Piastucki, choi ikpil ikpil@naver.com
Copyright (c) 2009-2010 Mikko Mononen
Copyright (c) 2015-2021 Piotr Piastucki
Copyright (c) 2023-2024 Choi Ikpil

This software is provided 'as-is', without any express or implied
warranty.  In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
claim that you wrote the original software. If you use this software
in a product, an acknowledgment in the product documentation would be
appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
```

---

## LibTessDotNet

- **Source**: https://github.com/speps/LibTessDotNet (vendored inside Quill)
- **Consumed as**: `ThirdParty/Quill/Quill/External/LibTessDotNet/` (`XEngine.Quill.External.LibTessDotNet`)
- **License**: SGI Free Software License B 2.0 (libtess / libtess2 / LibTessDotNet)
- **Used for**: SpriteShape closed-spline fill triangulation (`SpriteShapeController.Bake`). Edge/corner sprite meshes are a later slice.

---

## wgpu-native

- **Source**: https://github.com/gfx-rs/wgpu-native
- **Vendored version**: v29.0.1.1
- **Location in this repo**: `ThirdParty/wgpu-native/`
- **Used for**: desktop host of the WebGPU graphics backend (`XEngine.Runtime/Graphics/Backends/WebGPU`)
- **License**: MIT OR Apache-2.0 (wgpu-native); BSD-3-Clause (`webgpu.h` from webgpu-native/webgpu-headers)

The C# backend P/Invokes the unified `webgpu.h` ABI. emdawnwebgpu (browser) is expected to implement the same header; wgpu-native extras from `wgpu.h` are not vendored into the binding.

---

## emdawnwebgpu

- **Source**: https://github.com/google/dawn (Emdawnwebgpu package)
- **Vendored version**: v20260814.182433 (`56f332d7`)
- **Location in this repo**: `ThirdParty/emdawnwebgpu_pkg/` (and `ThirdParty/emdawnwebgpu/` WebGPU port headers/glue)
- **Used for**: WASM WebGPU (`webgpu.h` + JS bindings) linked into the browser / WeChat player. .NET 10 `wasm-tools` ships Emscripten 3.1.56, which has no named `emdawnwebgpu` port, so the local package is copied into the generated Player and passed as `--use-port=native/emdawnwebgpu_pkg/emdawnwebgpu.port.py`.
- **License**: BSD 3-Clause (Dawn); some files under Emscripten's MIT / UIUC license (see `webgpu/src/LICENSE`)

---

## Microsoft WebView2

- **Source**: https://www.nuget.org/packages/Microsoft.Web.WebView2
- **Vendored version**: 1.0.4191.47
- **Location in this repo**: `Packages/com.xengine.websurface/Plugins/` (`Microsoft.Web.WebView2.Core.dll`, `WebView2Loader.dll`)
- **Used for**: the WebSurface Windows backend (B2) — in-process WebView2 hosting and the CoreWebView2SharedBuffer CPU frame transport between hosted pages and the engine.
- **License**: MIT (Microsoft.Web.WebView2 SDK). The WebView2 Runtime itself is a separate system component and is not redistributed by this repository.

---

## FFmpeg

- **Source**: https://ffmpeg.org — native builds from https://github.com/BtbN/FFmpeg-Builds
- **Pinned version**: n8.1 (ABI majors: avutil 60, swresample 6, swscale 9, avcodec 62, avformat 62, avfilter 11); C# bindings: FFmpeg.AutoGen 8.1.0 (NuGet)
- **Location in this repo**: `Libraries/{win-x64,linux-x64,openharmony-arm64,osx-arm64,osx-x64}/native/` (per-RID shared libraries), per-RID license text in `Libraries/{rid}/native/FFmpeg-LICENSE.txt`, provenance and ABI notes in `Libraries/FFmpeg-README.md`
- **Used for**: the video playback module (`XEngine.Runtime/Video/`) — demuxing, software decoding, and RGBA conversion for VideoPlayer/VideoClip.
- **License**: LGPL (dynamic linking; GPL and `--enable-nonfree` components are disabled). `win-x64`, `linux-x64`, and `openharmony-arm64` ship the LGPLv3 text in `FFmpeg-LICENSE.txt`; `osx-arm64` and `osx-x64` ship LGPLv2.1 (`COPYING.LGPLv2.1`). FFmpeg source is available from https://ffmpeg.org/download.html; the build configuration (`ffmpeg -version` banner and BtbN build scripts) is documented by the upstream build repository and `Libraries/FFmpeg-README.md`. FFmpeg is a trademark of Fabrice Bellard.

---

## DirectX Shader Compiler (DXC)

- **Source**: https://github.com/microsoft/DirectXShaderCompiler
- **Vendored version**: `v1.9.2602.24` (official Windows x64 release with SPIR-V CodeGen enabled)
- **Location in this repo**: `ThirdParty/DXC/windows-x64/` (`dxc.exe`, `dxcompiler.dll`, `dxil.dll`, `dxv.exe`)
- **License**: University of Illinois / NCSA Open Source License (LLVM), MIT, and Microsoft license texts shipped verbatim at `ThirdParty/DXC/windows-x64/LICENSE-LLVM.txt`, `LICENSE-MIT.txt`, and `LICENSE-MS.txt`.
- **Used for**: HLSL/DXIL compilation and legacy SPIR-V shader compilation fallback on Windows.

---

## miniaudio (`libminiaudioex`)

- **Source**: https://github.com/mackron/miniaudio (native wrapper binaries)
- **Location in this repo**: `Libraries/{android-arm,android-arm64,ios-arm64,iossimulator-arm64,linux-arm,linux-arm64,linux-x64,openharmony-arm64,osx-arm64,osx-x64,win-x64,win-x86}/native/`
- **License**: Dual-licensed — Public Domain (Unlicense) OR MIT No Attribution (`MIT-0`). Verbatim text shipped at `Libraries/MINI_AUDIO_LICENSE`.
- **Used for**: Audio playback and mixing backend.

---

## meshoptimizer

The host tool `Tools/VirtualGeometry/xengine-clusters` builds regional hierarchies using
[meshoptimizer v1.3](https://github.com/zeux/meshoptimizer/tree/v1.3), including
`demo/clusterlod.h`. CMake verifies the archive and copies its [MIT license](https://github.com/zeux/meshoptimizer/blob/v1.3/LICENSE.md)
beside the compiler as `meshoptimizer-LICENSE.md`. Include that file when distributing
the compiler. The player reads baked data and has no dependency on the host library.

Copyright (c) 2016-2026 Arseny Kapoulkine

---

## Additional core NuGet dependencies

| Package | Version | License | Role |
|---|---|---|---|
| `Silk.NET` / `Silk.NET.{Core,Maths,OpenGL,Vulkan,Vulkan.Extensions.*}` | 2.23.0 | MIT | Windowing, input, OpenGL and Vulkan bindings (`XEngine.Runtime.csproj`) |
| `Silk.NET.OpenAL.Soft.Native` | 1.23.1 | LGPL-2.0-or-later (dynamic linking) | OpenAL Soft native runtime (`XEngine.Runtime.csproj`) |
| `Vortice.Direct3D12` / `Vortice.DXGI` | 3.6.2 | MIT | Direct3D 12 and DXGI bindings (`XEngine.Runtime.csproj`) |
| `StbImageSharp` | 2.30.15 | Unlicense / MIT-0 | Pure-C# image decoding (`XEngine.Runtime.csproj`) |
| `FFmpeg.AutoGen` | 8.1.0 | LGPL-3.0-or-later | P/Invoke bindings for FFmpeg (`XEngine.Runtime.csproj`) |
| `Avalonia` / `Avalonia.Desktop` / `Avalonia.Themes.Fluent` | 11.3.22 | MIT | Cross-platform desktop UI framework for `XHub` |
| `CommunityToolkit.Mvvm` | 8.4.2 | MIT | MVVM helpers for `XHub` |
| `ModelContextProtocol` | 2.0.0 | MIT | MCP stdio server transport (`Tools/XEngine.Ai.Host`, `Tools/XEngine.Ai.Server`) |
| `Microsoft.CodeAnalysis.*` / `Microsoft.Build.*` / `System.Reflection.MetadataLoadContext` | 4.8.0–17.14.28 | MIT | Roslyn scripting, analyzers, MSBuild workspace, metadata inspection |
| `ImGui.NET` | 1.91.6.1 | MIT | UI prototype runner (`Tools/XEngine.UiPrototype.Runner`) |
| `Microsoft.Diagnostics.Tracing.TraceEvent` | 3.1.21 | MIT | ETW trace reader (`Tools/XEngine.UiTrace`) |

---

## Embedded third-party source & shader files in `XEngine.Runtime`

| File | Upstream / Author | License |
|---|---|---|
| `XEngine.Runtime/AnimationCurve.cs` | MonoGame / The Mono.Xna Team (`Curve.cs` adaptation) | MIT |
| `XEngine.Runtime/Assets/Defaults/FastNoiseLite.glsl` | Jordan Peck and Contributors (2023) | MIT |
| `XEngine.Runtime/Assets/Defaults/SMAA.glsl`, `SMAA.hlsl` | Jorge Jimenez, Jose I. Echevarria, Belen Masia, Fernando Navarro, Diego Gutierrez (`iryoku/smaa`, 2013) | MIT |
| `XEngine.Runtime/Assets/Defaults/SimplexNoise4D.glsl` | Ian McEwan, Ashima Arts / Stefan Gustavson (`webgl-noise`, 2011) | MIT |

---

## Fonts and icon fonts shipped with the editor

The editor embeds its UI fonts into `XEngine.Editor.dll` (`<EmbeddedResource Include="Resources\**" />`
in `XEngine.Editor.csproj`); the built editor is packaged recursively by the installer, so every file
below ships inside the editor binary/payload. Versions and copyright lines are read from each font's
`name` table (Tools: `Build/dump_font_names.py` is regenerable; identification recorded in the
2026-12-18 IP-E1 evidence). The SIL Open Font License 1.1 texts for each family sit next to the
shipped fonts in `XEngine.Editor/Resources/`.

### Font Awesome 6 Free (icon font and glyph names)

- **Source**: https://github.com/FortAwesome/Font-Awesome (tag `6.4.0`)
- **Version**: 6.4.0 (font name table: "Font Awesome version: 6.4.0")
- **Copyright**: "Copyright (c) Font Awesome" (font name table); licence header: "Copyright (c) 2023 Fonticons, Inc. (https://fontawesome.com) with Reserved Font Name: 'Font Awesome'."
- **License**: font files — SIL Open Font License 1.1 (SPDX: `OFL-1.1`); icons and glyph names — Creative Commons Attribution 4.0 International (SPDX: `CC-BY-4.0`)
- **Location in this repo**: `XEngine.Editor/Resources/fa-regular-400.ttf`, `XEngine.Editor/Resources/fa-solid-900.ttf` (embedded fallback icon fonts, `XEngine.Editor/Core/EditorApplication.cs`); glyph names and code points in `XEngine.Editor/Theming/EditorIcons.cs` are taken from upstream `metadata/icons.yml` (6.x). The editor draws its chrome from its own vector art plus these Font Awesome glyphs.
- **Licence text**: `XEngine.Editor/Resources/LICENSE-FontAwesome.txt` (verbatim upstream `LICENSE.txt` at tag 6.4.0)
- **Attribution (required by CC BY 4.0 / OFL 1.1)**: "Font Awesome Free" icon fonts and glyph names are Copyright (c) Fonticons, Inc. (https://fontawesome.com), used here unmodified; icons/glyph names under CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/), fonts under SIL OFL 1.1 (https://openfontlicense.org). Licence text shipped at `XEngine.Editor/Resources/LICENSE-FontAwesome.txt`. Brand icons are trademarks of their respective owners and are not used by XEngine.

### Geist

- **Source**: https://github.com/vercel/geist-font
- **Version**: 1.800 (font name table `fontRevision` 1.800)
- **Copyright**: "Copyright 2024 The Geist Project Authors (https://github.com/vercel/geist-font)" (font name table); upstream licence header: "Copyright (c) 2023 Vercel, in collaboration with basement.studio"
- **License**: SIL Open Font License 1.1 (SPDX: `OFL-1.1`)
- **Location in this repo**: `XEngine.Editor/Resources/Geist-Regular.ttf`, `Geist-Medium.ttf`, `Geist-SemiBold.ttf`, `Geist-Bold.ttf` (editor UI face); byte-identical copies ship as `XEngine.Runtime/Assets/Defaults/Geist-Regular.ttf` (runtime default font) and `Packages/com.xengine.xgui/Runtime/Resources/DefaultFont.ttf` (xgui package default font)
- **Licence text**: `XEngine.Editor/Resources/LICENSE-Geist.txt` (verbatim upstream `LICENSE.txt`)

### JetBrains Mono

- **Source**: https://github.com/JetBrains/JetBrainsMono
- **Version**: 2.211 (font name table)
- **Copyright**: "Copyright 2020 The JetBrains Mono Project Authors (https://github.com/JetBrains/JetBrainsMono)" (font name table and upstream `OFL.txt` header)
- **License**: SIL Open Font License 1.1 (SPDX: `OFL-1.1`)
- **Location in this repo**: `XEngine.Editor/Resources/JetBrainsMono-Regular.ttf`, `JetBrainsMono-Medium.ttf` (editor monospace/IDE text)
- **Licence text**: `XEngine.Editor/Resources/LICENSE-JetBrainsMono.txt` (verbatim upstream `OFL.txt`)

### Space Grotesk

- **Source**: https://github.com/floriankarsten/space-grotesk (tag `2.0.0`)
- **Version**: 2.000 (font name table)
- **Copyright**: "Copyright 2020 The Space Grotesk Project Authors (https://github.com/floriankarsten/space-grotesk)" (font name table and upstream `OFL.txt` header)
- **License**: SIL Open Font License 1.1 (SPDX: `OFL-1.1`)
- **Location in this repo**: `XEngine.Editor/Resources/SpaceGrotesk-Bold.ttf` (editor display face)
- **Licence text**: `XEngine.Editor/Resources/LICENSE-SpaceGrotesk.txt` (verbatim upstream `OFL.txt` at tag 2.0.0)

### Audiowide

- **Source**: https://github.com/google/fonts (`ofl/audiowide`)
- **Version**: 1.003 (font name table)
- **Copyright**: "Copyright (c) 2012 by Brian J. Bonislawsky DBA Astigmatic (AOETI) (astigma@astigmatic.com), with Reserved Font Name 'Audiowide'" (font name table and upstream `OFL.txt` header)
- **License**: SIL Open Font License 1.1 (SPDX: `OFL-1.1`)
- **Location in this repo**: `XEngine.Editor/Resources/Audiowide-Regular.ttf` (XENGINE wordmark/logo face, `XEngine.Editor/Core/EditorApplication.cs`)
- **Licence text**: `XEngine.Editor/Resources/LICENSE-Audiowide.txt` (verbatim upstream `OFL.txt`)

### Inter

- **Source**: https://github.com/rsms/inter
- **Version**: 3.009, `git-2c0637eac` (font name table)
- **Copyright**: "Copyright 2019 The Inter project authors" (font name table); upstream licence header: "Copyright (c) 2016 The Inter Project Authors (https://github.com/rsms/inter)"
- **License**: SIL Open Font License 1.1 (SPDX: `OFL-1.1`)
- **Location in this repo**: `XEngine.Editor/Resources/Inter-Regular.ttf`, `Inter-SemiBold.ttf` (editor UI face)
- **Licence text**: `XEngine.Editor/Resources/Inter-LICENSE.txt` (pre-existing in-repo copy; content-identical to upstream `LICENSE.txt`)

### Roboto Mono

- **Source**: https://github.com/googlefonts/robotomono
- **Version**: 3.000 (font name table)
- **Copyright**: "Copyright 2015 The Roboto Mono Project Authors (https://github.com/googlefonts/robotomono)" (font name table)
- **License**: Apache License 2.0 (SPDX: `Apache-2.0`). The shipped file's own `name` table declares "Licensed under the Apache License, Version 2.0" — v3.000 predates the upstream project's move to OFL-1.1, so Apache-2.0 is the licence of record for this copy.
- **Location in this repo**: `XEngine.Editor/Resources/ConsoleRobotoMono-Regular.ttf` (console face)
- **Licence text**: `XEngine.Editor/Resources/ConsoleRobotoMono-LICENSE.txt` (pre-existing in-repo copy; content-identical to https://www.apache.org/licenses/LICENSE-2.0.txt)

### Fonts vendored inside Anthology sample trees (not built, not shipped)

Vendored Anthology libraries (see above) carry sample projects with additional fonts that are not
referenced by any engine/editor build and do not ship in installers. The Microsoft-supplied Arial
7.00 / Consolas 7.00 files bundled by the upstream Paper and Scribe samples and the licence-less
"Alamak!" Quill demo font were **removed** in IP-E1b (2026-12-18); the affected samples were
repointed to permissively licensed fonts already present in the repository:

- `ThirdParty/Paper/Samples/Shared/EmbeddedResources/` — Geist Regular (`OFL-1.1`, byte-identical
  copy of `XEngine.Editor/Resources/Geist-Regular.ttf`) embedded by the Paper demo, with its
  licence text (`LICENSE-Geist.txt`) next to the font; Font Awesome 6 Free regular/solid copies
  (see above) remain embedded as fallback icon fonts.
- `ThirdParty/Scribe/Samples/RaylibTest/Fonts/` — Geist Regular/Bold and JetBrains Mono Regular
  (`OFL-1.1`, byte-identical copies of the files under `XEngine.Editor/Resources/` and
  `ThirdParty/Origami/Samples/OpenTK/Fonts/`), each with its `LICENSE-*.txt` in the same folder.
  The sample has no italic face; italic demo styles fall back to the Geist regular/bold faces.
- `ThirdParty/Quill/Samples/Common/Fonts/` — Roboto 3.009 (`OFL-1.1` per its `name` table) and
  Space Grotesk Medium (`OFL-1.1`, byte-identical copy of
  `ThirdParty/Origami/Samples/OpenTK/Fonts/SpaceGrotesk-Medium.ttf`, with `LICENSE-SpaceGrotesk.txt`
  next to it); the Quill samples use Roboto for body text and Space Grotesk as the second demo face.
- Duplicate Geist / JetBrains Mono / Space Grotesk / Font Awesome copies also sit in the Origami
  and Paper sample folders (all `OFL-1.1` / OFL+CC-BY families registered above).

These copies are recorded here for completeness of the source-synced surface audit.
