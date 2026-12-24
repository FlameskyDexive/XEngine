# Standard Render Pipeline

XEngine 的内置管线是 **Standard Render Pipeline（SRP）**：同一套 C# 管线代码跑在六个 RHI
后端上（D3D12 / Vulkan / OpenGL / Metal / WebGPU / WebGL2），提供 Forward、Deferred、
Forward+、Deferred+ 四条渲染路径与可选的 2D 渲染器。工程通过两个 Echo 文本资产配置管线：

- **管线资产**（`.pipeline`，`StandardRenderPipelineAsset`）——全局默认：HDR、渲染缩放、
  阴影图集、抗锯齿、放大滤镜；新工程的
  `Assets/Settings/Pipeline/New Standard Render Pipeline Asset.pipeline`；
- **渲染器资产**（`.renderer`，`StandardRenderData`）——渲染路径与渲染器特性，由管线资产的
  `Renderer` 字段按 GUID 引用。

在 [Project Settings](../editor/preferences-and-settings.md) 的 Graphics 设置里把管线资产
指给工程；每档质量还可以各自覆写一份管线资产（见下文"质量档位"）。

## 管线资产（.pipeline）

| 字段 | 说明 |
|---|---|
| `Hdr` | 高动态范围渲染（配合后处理的色调映射） |
| `RenderScale` | 内部渲染分辨率比例（0.1–2） |
| `ShadowAtlasSize` | 阴影图集边长（512–8192，2 的幂） |
| `ShadowDistance` / `MaxShadowCascades` / `ShadowsEnabled` | 方向光阴影范围与级联 |
| `SoftShadowQuality` | 软阴影采样档位（Low 4 / Medium 8 / High 16 taps） |
| `Antialiasing` | None / **MSAA** / **TAA**（相机自身的 FXAA/SMAA 优先于管线默认） |
| `MsaaSamples` | MSAA 采样数（2/4/8，按设备能力截断） |
| `UpscalingFilter` | Auto / Linear / Point / **FSR** / **STP**；TAA 或 STP 时复用时域历史上采样 |
| `AllowPostProcessAlphaOutput` | HDR 时保持目标 alpha 穿过后处理 |
| `Renderer` | 指向 `.renderer` 的 GUID |

## 渲染器资产（.renderer）

| 字段 | 说明 |
|---|---|
| `RenderingPath` | **Forward**（默认）/ **Deferred**（GBuffer + 延迟光照）/ **ForwardPlus** / **DeferredPlus**——两条 Plus 路径走 LightBVH 聚簇光照 |
| `Kind` | **Standard 3D**（默认）或 **Renderer2D**——2D 渲染器用 Light2D 给精灵打光，不用 3D 阴影图集 |
| `LodCrossFade` | LOD 切换过渡：无 / 抖动 / 模板 |
| `DepthPriming` | 预留字段 |
| `RendererFeatures` | 可序列化的渲染器特性列表 |

透明物体始终走 Forward；Overlay 相机在 Deferred 路径下跳过。Forward 基础流程为 7 个内置
阶段（从管线准备到最终输出）；Deferred 追加 GBuffer 与延迟光照两个阶段。LightBVH 聚簇
光照在所有 3D 路径上都参与附加光源求值。

## 渲染器特性（Renderer Features）

引擎内置的屏幕空间特性按需注册到渲染器（代码调用
`StandardRenderPipeline.Default.AddRendererFeature(...)`，测试与编辑器走同一入口）：

- **GTAO**——地平线方向环境光遮蔽（不透明后）；
- **屏幕空间反射（SSR）**；
- **屏幕空间 GI（SSGI）**——实时 GI 的屏幕空间 gather（见[光照与全局光照](lighting-gi.md)）；
- **屏幕空间贴花**——配合场景中的 `DecalProjector` 组件；
- **屏幕空间阴影**——方向光接触阴影。

启用任一特性会自动拉起所需的位置/深度/法线预处理；同一类型的相机 `ImageEffect` 与特性
只会生效其一，不会叠加两次。

## 质量档位

`QualitySettings` 有 **Preview** 与 **Full** 两档：编辑器视图默认 Preview（阴影图集上限
2048、重后处理跳过），玩家构建与 Play 模式用 Full。每档还可以各自绑定一份管线资产覆写
（Quality 设置里的 per-tier pipeline），运行时切档立即重新解析生效管线。档位同时控制
LOD bias、抗锯齿默认值与色彩空间。

## 相机与渲染路径交互

[Camera](xref:XEngine.Runtime.Camera) 组件驱动每帧渲染：

- `ClearFlags`（天空盒/纯色/仅深度/不清除）与 `ClearColor`；
- `CullingMask` 按层剔除；`RenderingLayers` 在光源/渲染器/贴花侧再做一层光照过滤；
- **相机栈**：Base 相机挂 `CameraStack`，Overlay 相机（`RenderType` = Overlay）按顺序合成
  到 Base 的颜色里，最后一个相机负责输出 blit；
- `Viewrect` 归一化视口支持分屏；`Depth` 控制多个 Base 相机的先后；
- `Target` 可渲染到 RenderTexture；`HDR`、`RenderScale` 逐相机覆写；
- `Effects` 列表挂相机级 `ImageEffect`（Bloom、DoF、TAA……，见
  [后处理与 Volume](postprocessing.md)）。

脚本侧通过 `OnRenderCollect(camera, renderables, lights)` 参与每帧的渲染物与光源收集。

## 虚拟几何体

高模场景可改用虚拟几何体渲染：`VirtualGeometryRenderer` 组件代替 `MeshRenderer`，以
**簇（cluster）**为单位做屏幕空间误差驱动的选择与剔除：

- `PixelError`——允许的屏幕空间误差（像素），阴影通道按 `ShadowPixelErrorScale` 放宽；
- `UseGpuCulling`——支持计算着色器的后端（Vulkan/D3D12/Metal）走 GPU 剔除，其余走 CPU；
- 网格按簇构建多级细节，常驻 GPU 顶点缓冲有字节预算，空闲簇按帧淘汰。

统计（可见簇数/三角形数）暴露在组件上便于调参。

## 调试与统计

Game 视图内置渲染统计（帧时间、绘制调用、`RenderStats.Last.MsaaSamples` 等实际生效值）；
运行时渲染调试器与帧调试器可逐阶段/逐绘制检查（编辑器手册与
[cli 技能](../getting-started/cli-and-mcp.md)另有专述）。

## 相关页面

- 光照、阴影与全局光照：[光照与全局光照](lighting-gi.md)
- 着色器、Shader Graph 与材质：[着色器与材质](shader-material.md)
- 后处理与 Volume：[后处理与 Volume](postprocessing.md)
