# XEngine 文档中心

欢迎来到 XEngine 官方文档。XEngine 是一个开源（MIT 协议）的实时 2D/3D 游戏引擎 —— 运行时、编辑器
与工具链全部以现代 C# 编写，运行于 .NET 11。它采用组件化开发模型（GameObject + MonoBehaviour、
Hierarchy / Inspector / Project / Console 等编辑器窗口、预制体、`.meta` GUID 资产），并从内核层面把
AI Agent 作为一等公民：MCP 工具面内建于引擎，Agent 可以读取和编辑场景、资产、动画图与着色器，
运行工程并验证结果。

## 用 AI 做第一个游戏，无需命令行

**[复制提示词，让 AI 启动编辑器、创作和测试 →](articles/getting-started/ai-first-game.md)**
在 AI 编程助手里打开空文件夹，就能从「收集三颗水晶」开始。已有工程也可以直接让 AI 加功能，或只试玩并提交截图和问题清单。

## 实机画面

编辑器与真实工程的第一手画面（更多截图见 GitHub 仓库 README 的画廊）：

<img src="docs/readme/editor-overview.gif" width="100%" alt="XEngine 编辑器概览" />

<p><sub>编辑器全景：Vulkan 后端下编辑一个 2D 动作示例工程（Spine 骨骼动画 + 虚拟手柄）。</sub></p>

<img src="docs/readme/sanguo-editor-scene.png" width="100%" alt="XEngine 编辑器中打开的大型 3D 关卡" />

<p><sub>编辑器中的完整 3D 关卡（Vulkan）：实时 GI、地形、植被与 LOD，Inspector 逐对象编辑。</sub></p>

<img src="docs/readme/render-alignment.png" width="100%" alt="地面材质渲染对齐前后的对比" />

<p><sub>渲染对齐审计：地面材质修复前后的对比（D3D12 Full 与 Scene 视图预览）——像素级审计让 Standard Render Pipeline 始终可信。</sub></p>

## 核心亮点

- **一套 RHI，六个图形后端** —— D3D12 · Vulkan · OpenGL · Metal · WebGPU · WebGL2 共享同一抽象层。
- **Standard Render Pipeline** —— Forward+、实时全局光照（DDGI / Surface Cache）、虚拟几何体、Shader Graph。
- **文本优先的资产** —— `.scene`、`.prefab`、`.shadergraph`、`.vfx`、`.timeline` 全部是可 diff 的文本，
  合并冲突可读，Agent 可精准打补丁。
- **零分配 XTask 异步** —— 由引擎帧循环驱动的 `async XTask`，替代 Task/Thread/迭代器协程。
- **AI 原生工具链** —— `xengine-cli` 离线工具面 + 编辑器内 `--serve` 运行时工具面，全程类型化、
  风险分级、可预演。
- **官方包生态** —— 2D 套件、Spine、Timeline、VFX、地形、导航、UI、热更新……

## 快速开始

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

从[安装与环境要求](articles/getting-started/installation.md)开始，跟着[第一个游戏](articles/getting-started/first-game.md)
教程创建你的第一个项目。

## 文档导航

:::row:::
:::column:::
**[入门指南](articles/getting-started/installation.md)**
<br/>安装引擎、创建项目、跑通构建与运行，了解项目结构。
:::column-end:::
:::column:::
**[编辑器手册](articles/editor/overview.md)**
<br/>逐窗口讲解编辑器的使用方式与工作流。
:::column-end:::
:::row-end:::
:::row:::
:::column:::
**[子系统指南](articles/guide/scene-gameobject.md)**
<br/>渲染、光照、动画、物理、UI、音频、VFX 等子系统的原理与用法。
:::column-end:::
:::column:::
**[脚本与编程](articles/scripting/csharp.md)**
<br/>C# 脚本、XTask 异步、TypeScript 脚本、热更新、行为图与时间线。
:::column-end:::
:::row-end:::
:::row:::
:::column:::
**[平台与发布](articles/platforms/build-publish.md)**
<br/>Windows / Android / HarmonyOS / iOS / Web 各平台的构建与发布。
:::column-end:::
:::row-end:::
