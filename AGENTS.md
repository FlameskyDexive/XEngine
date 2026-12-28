# AGENTS.md — XEngine 引擎仓库

给在本仓库里改代码的 AI Agent 和贡献者看。
游戏工程里的 `AGENTS.md` 是另一份，由 `Tools/XEngine.Ai.Harness/Templates/AGENTS.md.tmpl` 生成，不要把本文件的规则写进去。

## 平台分工：只改自己平台的代码

**先确认这次任务是哪个平台，再动手。** 任务没有写明平台时，按你能实际运行验证的平台算；
在 Windows 上开发，就是 Windows 桌面。

一个平台的任务，只能改下表里它自己那一行的代码。别的平台你编译不到、也跑不了，
“顺手改一下”很容易把那边弄坏：例如在 Windows 上做 exe 时改了 Metal 代码，问题要到 Mac 上才会暴露。

| 任务平台 | 可以改的图形后端 `XEngine.Runtime/Graphics/Backends/` | 可以改的平台代码 | 不能碰 |
|---|---|---|---|
| Windows 桌面（exe） | `Vulkan`、`D3D12`、`D3D11`、`OpenGL` | `Projects/Build/Desktop*`、`Libraries/win-*` | `Metal`、`WebGPU`、`WebGL2`、`Platforms/*` |
| Linux 桌面 | `Vulkan`、`OpenGL` | `Projects/Build/Desktop*`、`Libraries/linux-*` | `Metal`、`D3D12`、`D3D11`、`WebGPU`、`WebGL2`、`Platforms/*` |
| macOS 桌面 | `Metal`、`Vulkan`（经 MoltenVK） | `Platforms/macOS`、`Projects/Build/MacMetal*`、`Projects/Build/MetalShader*`、`Projects/Build/Desktop*`、`Libraries/osx-*` | `D3D12`、`D3D11`、`WebGPU`、`WebGL2`、其他 `Platforms/*` |
| iOS | `Metal` | `Platforms/iOS`、`Projects/Build/iOS`、`Projects/Build/Ios*`、`Projects/Build/MetalShader*`、`com.xengine.platform.ios`、`Tools/IOS`、`Libraries/ios*` | `Vulkan`、`D3D12`、`D3D11`、`OpenGL`、`WebGPU`、`WebGL2`、其他 `Platforms/*` |
| Android | `Vulkan` | `Platforms/Android`、`Projects/Build/Android*`、`com.xengine.platform.android`、`Tools/Android`、`Libraries/android-*` | `Metal`、`D3D12`、`D3D11`、`OpenGL`、`WebGPU`、`WebGL2`、其他 `Platforms/*` |
| HarmonyOS | `Vulkan` | `Platforms/HarmonyOS`、`Projects/Build/HarmonyOS*`、`com.xengine.platform.harmonyos`、`Tools/OpenHarmony`、`Libraries/openharmony-*` | `Metal`、`D3D12`、`D3D11`、`OpenGL`、`WebGPU`、`WebGL2`、其他 `Platforms/*` |
| Web、小游戏（微信、抖音等） | `WebGL2`、`WebGPU`、`OpenGL`（见下） | `Platforms/Browser`、`Projects/Build/Web*`、`com.xengine.platform.web`、`AssetStreaming/MiniGame*` | `Vulkan`、`D3D12`、`D3D11`、`Metal`、其他 `Platforms/*` |

表里的 `Platforms/` 指 `XEngine.Runtime/Platforms/`，`Projects/Build/` 指 `XEngine.Editor/Projects/Build/`，
`com.xengine.platform.*` 在 `Packages/` 下。`*` 同时包含同名前缀的文件和文件夹。

### 一份代码几个平台共用的后端

- **`Vulkan`**：Windows、Linux、macOS、Android、HarmonyOS 都在用。
- **`OpenGL`**：Web 和小游戏也编译其中大部分文件，`WebGL2` 建立在它上面。

改这两个后端时，只为某个平台做的处理必须加平台判断，其他平台的行为保持不变，
并在 PR 里写明哪些平台测过、哪些没测。

### 公共代码

渲染管线、RHI 接口（`Graphics/RHI`）、资源、组件、编辑器界面属于公共代码，任何平台的任务都可以改，但是：

- 不写只对一个平台成立的假设。平台差异放进对应的 `Backends/` 或 `Platforms/`，
  或者通过 `GraphicsDeviceCapabilities`、`IPlatformServices` 这样的公共接口去问。
- 文件里已有的 `#if XENGINE_*`、`OperatingSystem.Is*()` 分支，只改自己平台的那一支。
- 改了 `IGraphicsDevice` 等公共接口，所有后端都要跟着能编译。别的后端只做让它通过编译的最小改动，
  不改行为，并在 PR 里请对应平台的人验证。

### 发现别的平台有问题

不要顺手修。在 PR 描述或 issue 里写清楚文件、现象和你的判断，交给能在那个平台上运行的人。
任务本身就要求跨平台修改时，按平台拆成多个提交，没有实机验证的平台要写明“未验证”。

### 提交前检查

```bash
git diff --name-only upstream/main...HEAD
```

逐个对照上面的表。列表里出现“不能碰”的路径，就撤回那部分改动，或者拆成单独的 PR。

## 其他必须遵守的规则

- 分支、提交信息、PR 写法和性能红线见 [CONTRIBUTING.md](CONTRIBUTING.md)。
- 改渲染或 RHI 前读 [skills/rendering-gpu-performance](skills/rendering-gpu-performance/SKILL.md)，
  改每帧执行的代码前读 [skills/hot-path-performance](skills/hot-path-performance/SKILL.md)。
- `ThirdParty/` 是内置源码，改它等于改引擎，需要在 PR 里说明理由。
- 提交前 `dotnet build XEngine.sln` 必须零错误。
