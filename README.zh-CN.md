<div align="center">

<img src="docs/readme/logo.png" width="128" alt="XEngine logo" />

# XEngine

**用纯 C# / .NET 11 打造的 AI 原生 2D/3D 游戏引擎。**

**简体中文** · [English](README.en.md)

[![Release](https://img.shields.io/badge/release-V1.3.0f1-blue?style=flat-square)](#-项目状态)
[![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com)
[![Language](https://img.shields.io/badge/language-C%23-239120?style=flat-square)](https://learn.microsoft.com/dotnet/csharp/)
[![Backends](https://img.shields.io/badge/RHI-D3D12%20%C2%B7%20D3D11%20%C2%B7%20Vulkan%20%C2%B7%20OpenGL%20%C2%B7%20Metal%20%C2%B7%20WebGPU%20%C2%B7%20WebGL2-informational?style=flat-square)](#-图形与渲染)

🎉 **V1.3.0f1（XHub 0.1.6）—— 正式上线对标虚幻引擎 Nanite / Lumen 的下一代世界渲染管线（Virtual Geometry 分页流送 + Surface Cache GI）、完整 DOTS 数据导向技术栈（14 个公开包），以及 58 个公开第一方包生态。**

</div>

---

### 🤖 [用 AI 做第一个游戏，无需命令行](articles/getting-started/ai-first-game.md)

[安装 XEngine 编辑器](articles/getting-started/installation.md) 后，在能操作本机文件、执行命令的 AI 编程助手里打开一个**空文件夹**，复制下面这段话。完整编辑器自带工具，无需单独安装 CLI 或配置环境变量。

```text
请从 XHub 的 installations.json 或编辑器安装目录找到随附的 tools/xengine-cli
（Windows 带 .exe），用完整路径调用。找不到时请问我编辑器装在哪里。
在当前文件夹下新建 CrystalRun 工程并启动编辑器，不覆盖已有文件。
自己执行命令，读取新工程的 AGENTS.md，做一个用 WASD 移动、收集三颗水晶的小游戏。
显示收集进度，集齐后显示胜利，按 R 重开。保存后进入 Play，模拟按键验证移动、
计分、胜利和重开，检查日志，修复问题并复测。最后给我工程路径、试玩方法、
开局和胜利截图，以及逐项测试结果。没测到的请标明原因。
```

**[已有工程加功能、只试玩找问题、连接排障 → 复制完整提示词](articles/getting-started/ai-first-game.md)**

---

### 🎬 实机渲染演示（Paris Streets）

<img src="docs/readme/paris-streets-preview.gif" width="100%" alt="XEngine Paris Streets 实机渲染预览 —— 实时全局光照、几何簇与高细节材质" />

<div align="center"><sub>XEngine Paris Streets 实机演示预览 · 1920×1080 超清关键帧（30 帧 · 192 色） · 实时全局光照、几何簇与高细节材质</sub></div>

> 📺 **[前往 Bilibili 观看完整 1080p60 实机演示视频（BV1Ky2SzJEVA）](https://www.bilibili.com/video/BV1Ky2SzJEVA/)**
>
> <sub>说明：GitHub README 会过滤外部 <code>&lt;iframe&gt;</code>，Bilibili 外链无法直接在 GitHub 主页内嵌播放；以上高清 GIF 为全片预览，点击链接观看完整 1080p60 原画视频。</sub>

---

<img src="docs/readme/xengine-lvbu.gif" width="100%" alt="XEngine 吕布实机演示 —— 高清 3D 渲染与战斗表现" />

<div align="center"><sub>XEngine 实机演示 · 高清 3D 渲染与角色战斗表现</sub></div>

---

### 🧊 DOTS 大世界体素演示（[`com.xengine.dots.voxelworld`](Packages/com.xengine.dots.voxelworld/)）

<img src="docs/readme/dots-voxelworld-demo.gif" width="100%" alt="XEngine DOTS 大世界体素演示 —— 20 生物群系滑翔飞行、昼夜光照切换与海量 ECS 实体" />

<div align="center"><sub>XEngine DOTS 大世界体素压测演示（Vulkan · 20 生物群系滑翔 · 昼夜 / 点光 / 熔岩切换） · 无托管 <code>VoxelSlabPool</code>（99.6%+ 复用）、AVX2 地形生成与双层视锥剔除、并行 Greedy Meshing 与 4 角 AO · R=32 最高 105M+ 体素 / 85k+ ECS 实体 / <code>0 B/帧</code> 稳态分配</sub></div>

> 📦 **[查看 `com.xengine.dots.voxelworld` 包说明与运行模式](Packages/com.xengine.dots.voxelworld/README.md)** · **[全部 DOTS 14 包清单 → `docs/packages.md`](docs/packages.md)**

---

### 📱 微信 / 抖音小游戏实机演示

| 微信小游戏 | 抖音小游戏 |
|:-:|:-:|
| <img src="docs/readme/minigame-wechat.gif" width="100%" alt="XEngine 微信小游戏运行演示" /> | <img src="docs/readme/minigame-douyin.gif" width="100%" alt="XEngine 抖音小游戏运行演示" /> |
| 微信开发者工具 / 真机链路：WebGL2 渲染、四阶段首屏加载、AssetBundle 分包与本地存档 | 抖音小游戏链路：分包发现、并发限流重试、DPR 限幅、软键盘与 WebGL2 渲染 |

---

<img src="docs/readme/editor-overview.gif" width="100%" alt="XEngine 编辑器 —— Vulkan 后端、基于 Spine 3.8 骨骼动画与虚拟手柄的 2D 动作示例工程" />

<div align="center"><sub>XEngine 编辑器 · Vulkan 后端 · 基于 Spine 3.8 骨骼动画与虚拟手柄的 2D 动作示例工程</sub></div>

<img src="docs/readme/sanguo-editor-scene.png" width="100%" alt="XEngine 编辑器中打开的大型 3D 关卡" />

<div align="center"><sub>编辑器中的完整 3D 关卡（Vulkan）：实时 GI、地形、植被与 LOD，Inspector 逐对象编辑。</sub></div>

<img src="docs/readme/render-alignment.png" width="100%" alt="地面材质渲染对齐前后的对比" />

<div align="center"><sub>渲染对齐审计：地面材质修复前后对比（D3D12 Full 与 Scene 视图预览）——像素级审计让 Standard Render Pipeline 始终可信。</sub></div>

---

## 🎮 XEngine 是什么

XEngine 是一个**开源（MIT 协议）的实时 2D/3D 引擎** —— 运行时、编辑器与工具链 —— 全部以现代 C#
编写，运行于 .NET 11 / CoreCLR。它采用开发者熟悉的组件化心智模型（GameObject + MonoBehaviour、
Scene/Hierarchy/Inspector/Project/Console/Game 视图、预制体、`.meta` GUID 资产），让熟悉组件式引擎的
开发者无需重学基础即可上手 —— 同时保持小巧、可读、可魔改，且没有引擎授权费。

两点核心设计决定了它的定位：

- **引擎把 AI Agent 当作一等公民设计。** MCP 内建于内核而非外挂插件。Agent 可以读取和编辑场景、
  资产、动画图、着色器与代码，运行工程、截图并验证结果 —— 全程经过类型化、风险分级的工具面。
- **所有源资产都是人类可读的文本。** 场景、预制体、Shader Graph、Effect Graph、Timeline 与设置都是
  `git diff` 可显示、Agent 可安全编辑的文本。

```csharp
using XEngine.Runtime;
using XEngine.Vector;

public class Spinner : MonoBehaviour
{
    public float DegreesPerSecond = 90f;

    public override void Update()
    {
        Transform.Rotate(new Float3(0f, DegreesPerSecond * Time.DeltaTime, 0f));
    }
}
```

**规模：** 约 63 万行第一方 C#（含内置 `ThirdParty/` 共约 95 万行）、4,200 个 C# 文件与 58 个内置/公开可选包（4 个默认内置 + 54 个按需安装）。
完整模块清单见 **[docs/features.zh-CN.md](docs/features.zh-CN.md)**，全部包介绍与 Unity 生态映射见 **[docs/packages.md](docs/packages.md)**。

## ✨ 核心亮点

- 🤖 **AI 原生设计** —— 双 MCP 通道：127 个离线 Host 工具（游戏工程版 125 个，`xengine-cli`）加 20+
  个编辑器内运行时工具（`--serve`），带四级 `RiskLevel`、`dryRun` 预演、哈希预检、幂等键与过程感知日志；
  `cli/skills/` 内置 47 份创作技能文档。
- 📝 **文本优先的资产** —— `.scene`、`.prefab`、`.shadergraph`、`.vfx`、`.timeline`、
  `.volumeprofile` 全部是可 diff 的文本；合并冲突可读，Agent 可精准打补丁。
- 🎨 **一套 RHI，七个后端** —— D3D12 · D3D11 · Vulkan · OpenGL · Metal · WebGPU · WebGL2 共享同一抽象层，
  配套 Standard Render Pipeline（Forward+、STP、SSGI、DDGI / SurfaceCache 实时 GI、Virtual Geometry、硬件光线追踪、Shader Graph）。
- 📱 **小游戏生态深度适配** —— 面向国内主流小游戏平台，提供平台注册表、模块化 PAL、零依赖 WebGL2 首屏四阶段进度条、
  四层 AssetBundle 分发与 LRU 磁盘缓存治理、多格式压缩纹理（ASTC / ETC2）能力协商与功能模块声明式裁剪。
- ⚡ **实测驱动的性能** —— 零分配 `XTask` 异步、在编译期捕获热路径分配与误用的 Roslyn 分析器
  （PR0001–PR0011）、性能基准工程、字节级截图回归。
- 🧱 **自包含的第三方依赖** —— 配套库以源码内置 `ThirdParty/`；NuGet 依赖仅来自
  nuget.org，无私有包源。

## 🌍 平台支持

| 平台 | 状态 | 说明 |
|---|---|---|
| **Windows** | ✅ 已发布 | `.exe` 安装包与 `.zip`；编辑器与播放器（D3D12 / D3D11 / Vulkan / OpenGL；`wgpu_native` 仅含 `win-x64`） |
| **Linux** | ✅ 已发布 | 编辑器 `.zip` 与播放器（Vulkan / OpenGL）；`linux-arm64` 暂缺 FFmpeg |
| **macOS** | ✅ 已发布 | 编辑器 `.app.zip`（未签名，首次运行需解除 Gatekeeper 隔离属性）；播放器与 Metal 后端接入中 |
| **Android** | ✅ 已发布 | 编辑器内置预构建 Runtime 载荷（支持 `ExportProject` 与直出 APK / AAB，CoreCLR & NativeAOT）及 `--build-and-run`（Vulkan）；macOS 宿主打包 APK 链路已实现（待 Mac 真机验证） |
| **微信 / 抖音小游戏** | ✅ 已验收 | 完成 M1–M8 架构升级与微信/抖音开发者工具录屏验收：支持 WebGL2 光照与实例合批、软键盘/本地存档、四层 AssetBundle 分包、CDN 并发限流重试、LRU 磁盘缓存、ASTC/ETC2 纹理协商与 Tier 1/Tier 2 快游戏 RPK 扩展 |
| **鸿蒙 HarmonyOS** | 🔧 进行中 | Vulkan RHI 基线、NAPI 宿主、Hvigor 工程生成、HAP/APP 打包；.NET 11 NativeAOT 管线已升级，兼容性验收进行中 |
| **iOS** | 🔧 进行中 | Metal 后端已落地，模拟器链路已通；签名 IPA 与真机生命周期矩阵待 Mac 实机验证 |
| **WASM（独立）** | 🔧 进行中 | WebGPU 后端已落地；浏览器 WASM 播放器由 Web 构建管线产出 |

在桌面构建配置中，**图形后端** 同时适用于 CoreCLR 和 NativeAOT。Windows 可选 Vulkan、Direct3D 12、Direct3D 11 以及兼容回退组合（Vulkan + D3D11、D3D12 + D3D11），
Linux 使用 Vulkan，macOS 可选 Metal 或 Vulkan。选择 **自动检测** 时，macOS 在有 Metal 编译器的情况下
使用 Metal，其余情况使用 Vulkan。如果既找不到匹配的预编译运行库，也找不到引擎源码，构建日志会提示
播放器将使用编辑器的完整运行库，可能包含额外的图形后端。

## 🧱 架构

```
XEngine.sln                            # 缩略图 —— 打开可见完整工程图
├── XEngine.Runtime/                   # 运行时核心 —— 可独立发布，零编辑器依赖
├── XEngine.Editor/ (+ .UI, .UI.Rendering)   # 编辑器可执行程序与 UI 框架
├── XHub/                              # 独立工程、版本与游戏库管理器（Windows，支持自更新与版本切换）
├── Installer/                         # Windows 安装器脚本
├── Tools/                             # Analyzers · Ai.Host (MCP CLI) · Ai.Server · Ai.Gateway ·
│                                      # Data.Provenance · PackageRegistry · Benchmarks · ffmpeg · 平台工具链
├── Packages/                          # 58 个内置与公开可选包（详见 docs/packages.md）
├── ThirdParty/                        # 内置源码：Echo · Vector · Paper/Origami · Quill/Scribe ·
│                                      # Clay · Photonic/Unwrapper · Jitter2 · Slang · Rosetta · DotRecast
├── Libraries/                         # 按 RID 的原生库（FFmpeg、miniaudio）
├── cli/skills/                        # Agent 创作技能
└── docs/                              # 功能清单（features.zh-CN.md）与截图
```

## 🚀 快速开始

**官方文档** —— 使用指南、编辑器手册与 API 参考见 <https://flameskydexive.github.io/XEngine/>。

- [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) 与支持 Vulkan、D3D12、D3D11 或
  OpenGL 4.1+ 的 GPU（IDE：Visual Studio 17.8+、VS Code 或 Rider）

```bash
dotnet restore XEngine.sln
dotnet build XEngine.sln -c Debug
dotnet run --project XEngine.Editor                 # 或：--graphics=vulkan|d3d12|d3d11|opengl
```

在 macOS 上，安装了 Homebrew 的 `vulkan-loader` 和 `molten-vk` 后，可在仓库根目录运行
`sh Tools/run-editor-vulkan-macos.sh`。脚本会编译编辑器并通过 Vulkan 打开内置项目选择器。
追加 `--project "/项目路径"` 可直接打开项目。构建和运行日志保存在 `Build/Logs/vulkan-*.log`。

**接入 AI Agent** —— [直接复制创作和测试提示词](articles/getting-started/ai-first-game.md)，或查看
[xengine 与 MCP](articles/getting-started/cli-and-mcp.md) 配置编辑器自动连接。各工作流见 [AI 技能目录](cli/skills/README.md)。
NuGet 依赖来自 nuget.org，配套库以源码形式内置 `ThirdParty/`。

## 📌 项目状态

**V1.3.0f1（XHub 0.1.6）—— 正式开源版本（Stable）。** 重点落地**Virtual Geometry 虚拟几何体分页流送 + Surface Cache GI 实时全局光照**（对标虚幻引擎 Nanite / Lumen，见 **[docs/world-rendering.md](docs/world-rendering.md)**）以及**完整 DOTS 数据导向技术栈（14 个公开包 + 零开销 `EcsLoopHooks` + 零分配 `delegate*` Job 调度器）**；同步新增 Profiler 2.0、Memory Profiler、多场景 `SceneManager`、Prefab Variants、无头 CLI 截图与 `localsql` / `savesystem` / `tile3d` / `xtween` / `gas` 等共 58 个公开包（见 **[docs/packages.md](docs/packages.md)**）。

## 🧭 路线图

| 领域 | 下一步 |
|---|---|
| **渲&nbsp;染** | Metal 播放器（macOS / iOS 真机矩阵）、动态分辨率与热适配、FSR 超分着色器、GLES3 移动端调优；AAA 级实时渲染见下表 |
| **平&nbsp;台** | 鸿蒙 Beta 验收、更多厂商快游戏（OPPO / vivo / 小米 / 华为 / 荣耀）真机验收、iOS 签名安装与真机生命周期矩阵（待 Mac 实机验证） |
| **玩&nbsp;法** | 已上线运行时 IK / 重定向、AvatarMask、行为树与可视化脚本（NodePlay 0.2.0）、GAS 0.3.0、GPU 实例化群体动画包 |
| **网&nbsp;络** | 公共 WebSocket / TCP / UDP 游戏网络 API 已上线；XEngine 版 ET 服务器框架见 **[ET-XEngine](https://github.com/FlameskyDexive/ET-XEngine)**；多人运行时（`NetworkManager` / `NetworkBehaviour`）—— 设计阶段 |
| **数&nbsp;据** | 编址内容加载（目录 / 地址解析）—— 设计阶段；分组收集、远程 CDN 下载、Excel 导表、本地化与 LocalSQL / SaveSystem 已上线 |
| **工&nbsp;具** | Profiler 2.0、Memory Profiler、Frame Debugger 与 Build Report 已上线；下一步：Project Auditor、Recorder、编辑器内版本控制 |
| **性&nbsp;能** | DOTS 14 个核心/示例包、零分配 Job 调度器与 `DOTS0001–0005` 分析器已上线；下一步：深度 NativeAOT / SIMD 调优 |

### 🔜 AAA 级实时渲染 —— 对标虚幻引擎 Nanite / Lumen

| | Virtual Geometry（对标 Nanite） | 实时全局光照（对标 Lumen） |
|---|---|---|
| **已有** | 层次化网格簇烘焙与属性感知简化、`XVBATCH1`/`XVBATCH2` 区域化批次、`Content/WorldPages` 分页流送、预通深度剔除、桌面/移动端/WebGPU `WorldBudget` 自适应预算、可选 ETC2 图集分页 | 视口无关追踪网格与 `GiMethod.SurfaceCache` 世界空间表面缓存 GI（含 Environment 面板控制与间接光调试视图）、硬件光追（DXR 1.1 / VK_KHR_ray_query / Metal 2.4+）与全后端计算 BVH 回退、WebGPU 3D 光照体 |
| **即&nbsp;将&nbsp;支&nbsp;持** | Metal 桌面端 GPU 驱动路径与真机回归矩阵 | 多 bounce 间接光持续调优 |
| **规&nbsp;划&nbsp;中** | 蒙皮网格虚拟化、Hi-Z 层次遮挡进一步加速 | 半透明受光与更多动态光照场景 |

明确不做：XR/AR/VR、云游戏服务、遗留废弃技术栈。

## 🌐 服务器框架生态

- **[FlameskyDexive/ET-XEngine](https://github.com/FlameskyDexive/ET-XEngine)** —— 基于 XEngine 与 `.NET 11` 的 **ET11 完整迁移版服务器/网络框架**，支持状态同步与帧同步，适合联网游戏与前后端一体开发。

## 🤝 参与贡献

欢迎贡献 —— 请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 与
[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)。改代码前，请先读 `skills/` 下对应领域的技能指南
（LINQ / 热路径 / 渲染 / 性能验证）。**没有 benchmark 证据与配套测试，不允许放宽分析器规则或扩大
允许清单。**

## 💖 赞助

由于引擎是个人业余为爱发电的产物，需要更多的高模 Tokens 来完善引擎；如有兴趣，可以赠送 Tokens 费，感谢慷慨相助。

| 支付宝 | 微信支付 |
|:-:|:-:|
| <img src="docs/readme/donate-alipay.jpg" width="250" alt="支付宝收款码" /> | <img src="docs/readme/donate-wechat.jpg" width="250" alt="微信支付收款码" /> |

## 🙏 致谢

- **[Prowl Game Engine](https://github.com/ProwlEngine/Prowl)**，作者 Michael Sakharov / Wulferis
  （MIT）—— XEngine 基于 Prowl 的核心架构与渲染管线演进而来。
- **[Anthology](https://github.com/ProwlEngine/Anthology)**，作者 Wulferis（MIT）—— Echo、Paper、
  Origami、Quill、Scribe、Clay、Vector、Photonic、Unwrapper、Rosetta、Slang 以源码形式内置
  `ThirdParty/`。
- **[Raylib](https://github.com/raysan5/raylib)** —— Prowl 早期的基础。
- 设计参考：XEngine 的 AssetBundle 系统与资源管理层参考了以下项目的**设计**（非源码或类型命名），
  并依据 MIT 协议独立重新实现：[YooAsset](https://github.com/tuyoogame/YooAsset)（Apache 2.0）。

主要依赖：Silk.NET、Vortice.Direct3D12、Vortice.Direct3D11、Jitter Physics 2、Box2D.NET、Magick.NET、Slang、
K4os.Compression.LZ4、DotRecast、spine-csharp。完整声明见
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

XEngine 继承其工作的 Prowl 贡献者：Michael (Wulferis) · Abdiel Lopez · Josh Davis · ReCore67 ·
Isaac Marovitz · Kuvrot · JaggerJo · Jihad Khawaja · Jasper Honkasalo · Kai Angulo · Bruno Massa ·
Mark Saba · Chandler Cox · EJTP · Paolo · Kouame Benoit Junior Augustin

## 📜 许可

XEngine 以 **MIT 协议**发布 —— 见 [LICENSE](LICENSE)。它衍生自 Prowl Game Engine（MIT），并内置其
Anthology 配套库与 Slang 编译器原生库（MIT）；上游声明完整保留于
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 💬 交流群

欢迎加入 XEngine QQ 交流群（群号：**`1106962336`**）：

<div align="center">
  <img src="docs/readme/qq-group.png" width="230" alt="XEngine QQ 交流群 1106962336" />
</div>

---

<div align="center"><sub>XEngine —— 为开发者，也为与开发者并肩工作的 Agent 而生。</sub></div>
