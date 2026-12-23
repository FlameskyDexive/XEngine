# XEngine 文档中心

欢迎来到 XEngine 官方文档。XEngine 是一个开源（MIT 协议）的实时 2D/3D 游戏引擎 —— 运行时、编辑器
与工具链全部以现代 C# 编写，运行于 .NET 10。它采用组件化开发模型（GameObject + MonoBehaviour、
Hierarchy / Inspector / Project / Console 等编辑器窗口、预制体、`.meta` GUID 资产），并从内核层面把
AI Agent 作为一等公民：MCP 工具面内建于引擎，Agent 可以读取和编辑场景、资产、动画图与着色器，
运行工程并验证结果。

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
