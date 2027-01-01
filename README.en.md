<div align="center">

<img src="docs/readme/logo.png" width="128" alt="XEngine logo" />

# XEngine

**An AI-native 2D/3D game engine written in pure C# on .NET 11.**

[简体中文](README.md) · **English**

[![Release](https://img.shields.io/badge/release-V1.3.0f1-blue?style=flat-square)](#-project-status)
[![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com)
[![Language](https://img.shields.io/badge/language-C%23-239120?style=flat-square)](https://learn.microsoft.com/dotnet/csharp/)
[![Backends](https://img.shields.io/badge/RHI-D3D12%20%C2%B7%20D3D11%20%C2%B7%20Vulkan%20%C2%B7%20OpenGL%20%C2%B7%20Metal%20%C2%B7%20WebGPU%20%C2%B7%20WebGL2-informational?style=flat-square)](#-graphics--rendering)

🎉 **V1.3.0f1 (XHub 0.1.6) — introduces Virtual Geometry page streaming & Surface Cache GI (comparable to Unreal Engine 5 Nanite / Lumen), the full 14-package DOTS data-oriented stack, and 58 documented public packages.**

</div>

---

### 🤖 [Make your first game with AI, no terminal required](en/articles/getting-started/ai-first-game.md)

[Install the XEngine editor](en/articles/getting-started/installation.md), open an **empty folder** in a coding assistant that can edit local files and run commands, and paste this prompt. The full editor includes the tools. No separate CLI installation or PATH setup is needed.

```text
Locate the bundled tools/xengine-cli (.exe on Windows) via XHub's
installations.json or the XEngine editor installation. Use its full path.
If you can't locate it, ask where I installed the editor.
Create CrystalRun in this folder and open
the editor. Preserve existing files. Run the commands yourself. Read the new
project's AGENTS.md and make a game where I move with WASD to collect three
crystals. Show progress, a win message and an R key restart. Save, enter Play,
simulate input and check movement, scoring, winning and restarting. Read the
logs, fix problems and retest. Return the project path, how to play, screenshots
of the start and win states, and results for each check. Explain any gaps.
```

**[Copy prompts for existing projects, playtesting and troubleshooting →](en/articles/getting-started/ai-first-game.md)**

---

### 🎬 Live Rendering Demo (Paris Streets)

<img src="docs/readme/paris-streets-preview.gif" width="100%" alt="XEngine Paris Streets live rendering preview — real-time GI, geometry clusters and high-detail materials" />

<div align="center"><sub>XEngine Paris Streets live demo preview · 1920×1080 ultra-HD keyframes (30 frames · 192 colors) · Real-time GI, geometry clusters & high-detail materials</sub></div>

> 📺 **[Watch the full 1080p60 demo video on Bilibili (BV1Ky2SzJEVA)](https://www.bilibili.com/video/BV1Ky2SzJEVA/)**
>
> <sub>Note: GitHub README strips external <code>&lt;iframe&gt;</code> embeds, so Bilibili links cannot play inline directly on GitHub; the HD GIF above previews the full clip — click through to watch the full 1080p60 video on Bilibili.</sub>

---

<img src="docs/readme/xengine-lvbu.gif" width="100%" alt="XEngine Lvbu live demo — high-resolution 3D rendering and combat" />

<div align="center"><sub>XEngine live demo · High-resolution 3D rendering and character combat</sub></div>

---

### 🧊 DOTS Large-World Voxel Demo ([`com.xengine.dots.voxelworld`](Packages/com.xengine.dots.voxelworld/))

<img src="docs/readme/dots-voxelworld-demo.gif" width="100%" alt="XEngine DOTS large-world voxel demo — 20-biome hang-glider flythrough, day/night lighting and massive ECS entities" />

<div align="center"><sub>XEngine DOTS large-world voxel stress demo (Vulkan · 20-biome glider flythrough · day / sunset / moonlit lava transitions) · unmanaged <code>VoxelSlabPool</code> (99.6%+ reuse), AVX2 terrain generation &amp; 2-level frustum culling, parallel greedy meshing with 4-corner AO · up to 105M+ voxels &amp; 85k+ ECS entities at R=32 with <code>0 B/frame</code> steady-state alloc</sub></div>

> 📦 **[Read `com.xengine.dots.voxelworld` docs & runner modes](Packages/com.xengine.dots.voxelworld/README.md)** · **[All 14 DOTS packages → `docs/packages.md`](docs/packages.md)**

---

### 📱 WeChat / Douyin Mini-Game Demos

| WeChat Mini Game | Douyin Mini Game |
|:-:|:-:|
| <img src="docs/readme/minigame-wechat.gif" width="100%" alt="XEngine WeChat mini-game demo" /> | <img src="docs/readme/minigame-douyin.gif" width="100%" alt="XEngine Douyin mini-game demo" /> |
| WebGL2 rendering, 4-stage loading screen, AssetBundle subpackages & local save | Subpackage discovery, concurrency retry, DPR clamp, soft keyboard & WebGL2 rendering |

---

<img src="docs/readme/editor-overview.gif" width="100%" alt="XEngine Editor — Vulkan backend, 2D action project with Spine 3.8 skeletal animation and virtual controls" />

<div align="center"><sub>XEngine Editor · Vulkan backend · 2D action project with Spine 3.8 skeletal animation and virtual controls</sub></div>

<img src="docs/readme/sanguo-editor-scene.png" width="100%" alt="A full-scale 3D level open in the XEngine editor" />

<div align="center"><sub>A full-scale 3D level open in the editor over Vulkan: real-time GI, terrain, vegetation and LODs, with per-object Inspector authoring.</sub></div>

<img src="docs/readme/render-alignment.png" width="100%" alt="Ground materials before and after the rendering alignment pass" />

<div align="center"><sub>Rendering alignment audit: ground materials before vs after the fix, in D3D12 Full and Scene-view preview — pixel-level audits keep the Standard Render Pipeline honest.</sub></div>

---

## 🎮 What is XEngine

XEngine is an **open source, MIT-licensed real-time 2D/3D engine** — runtime, editor and toolchain —
written entirely in modern C# on .NET 11 / CoreCLR. See **[README.md](README.md)** for the full Chinese documentation, **[docs/features.md](docs/features.md)** for the module inventory, and **[docs/packages.md](docs/packages.md)** for all 58 built-in & public optional packages with Unity ecosystem mappings.

## 🌍 Platform support

| Platform | Status | Notes |
|---|---|---|
| **Windows** | ✅ Shipping | `.exe` installer and `.zip`; editor and player (D3D12 / D3D11 / Vulkan / OpenGL; `wgpu_native` ships on `win-x64`) |
| **Linux** | ✅ Shipping | Editor `.zip` and player (Vulkan / OpenGL); `linux-arm64` omits FFmpeg |
| **macOS** | ✅ Shipping | Editor `.app.zip` (unsigned — clear Gatekeeper quarantine on first launch); player & Metal backend in bring-up |
| **Android** | ✅ Shipping | Prebuilt Runtime payloads (`ExportProject` + direct APK / AAB, CoreCLR & NativeAOT) and `--build-and-run` with Vulkan |
| **WeChat / Douyin mini games** | ✅ Accepted | M1–M8 architecture and DevTools/recording acceptance: WebGL2 lighting & instancing, soft keyboard & saves, 4-tier AssetBundle subpackages, LRU cache, ASTC/ETC2 negotiation, Tier 1/2 quick-game RPK support |
| **HarmonyOS** | 🔧 In progress | Vulkan RHI baseline, NAPI host, Hvigor project generation, .NET 11 NativeAOT pipeline |
| **iOS** | 🔧 In progress | Metal backend landed and the simulator path is verified; signed IPA and the real-device lifecycle matrix await Mac hardware |
| **WASM (standalone)** | 🔧 In progress | WebGPU backend landed; the browser WASM player is produced by the Web build pipeline |

## 📌 Project status

**V1.3.0f1 (XHub 0.1.6) — MIT open source stable release.** Highlights include **Virtual Geometry page streaming & Surface Cache GI** (comparable in concept to Unreal Engine 5 Nanite & Lumen; see **[docs/world-rendering.md](docs/world-rendering.md)**), the **14-package DOTS stack** (with zero-overhead `EcsLoopHooks`, zero-alloc `delegate*` jobs, and `DOTS0001–0005` analyzers), Profiler 2.0, Memory Profiler, multi-scene `SceneManager`, Prefab Variants, headless CLI captures, and **58 public packages** (including `localsql`, `savesystem`, `tile3d`, `xtween`, `gas`, `nodeplay`, and `xgui` 0.2.1; see **[docs/packages.md](docs/packages.md)**).

## 🌐 Server Framework Ecosystem

- **[FlameskyDexive/ET-XEngine](https://github.com/FlameskyDexive/ET-XEngine)** — Full **ET11 server & networking framework port** for XEngine on `.NET 11`, supporting both state sync and lockstep frame sync.

## 💖 Donate

XEngine is a hobby project maintained in one person's spare time. Improving the engine takes a steady supply of high-end LLM tokens — if you would like to chip in for the token bill, it is greatly appreciated.

| Alipay | WeChat Pay |
|:-:|:-:|
| <img src="docs/readme/donate-alipay.jpg" width="250" alt="Alipay QR code" /> | <img src="docs/readme/donate-wechat.jpg" width="250" alt="WeChat Pay QR code" /> |

## 📜 License

XEngine is distributed under the **MIT License** — see [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## 💬 Community

Join the XEngine QQ Group (**`1106962336`**):

<div align="center">
  <img src="docs/readme/qq-group.png" width="230" alt="XEngine QQ Group 1106962336" />
</div>
