# 特性导览

XEngine 是纯 C# / .NET 11 的开源游戏引擎：组件式对象模型、文本优先的源资产、六后端渲染
与完整的编辑器工具链。本文是引擎模块能力的导览；项目概览与快速开始见仓库 README：
<https://github.com/FlameskyDexive/XEngine#readme>。所有能力均在仓库内实现，并由自动化
测试套件覆盖（6,000+ 个 xUnit 测试方法）。

## 核心运行时与编辑器

| 模块 | 提供的能力 |
|---|---|
| **对象模型** | GameObject + MonoBehaviour 组件、标签与层级、可在 Inspector 配置的持久化回调、完整的生命周期语义 |
| **场景与预制体** | 带雾效与环境光的场景系统；嵌套预制体支持 Apply / Revert / Break Instance 与覆盖跟踪 |
| **编辑器** | Scene 视图、Hierarchy、Inspector、Project 浏览器、Console、Game 视图、Profiler、包管理器、偏好设置、构建配置；可停靠面板与持久化布局、拖放、多选、搜索过滤、资产缩略图与 3D 预览、变换 Gizmo、完整撤销/重做、可重绑快捷键、编辑器主题、编辑器内试运行、脚本热重载 |
| **本地化** | 编辑器 UI 支持 12 种语言（EN、DE、ES、FR、IT、JA、KO、PL、PT、RU、TR、ZH） |
| **脚本** | .NET 11 / CoreCLR 上的 C#；`dotnet build` 编译 Game 与 Editor 程序集；程序集定义；托管与原生插件 |
| **XTask** | 零分配异步/协程库（见 [XTask 异步](scripting/xtask.md)） |
| **序列化** | Echo 文本序列化器 + Roslyn 源生成器——源资产人类可读、`git diff` 友好、可直接 AI 编辑 |
| **输入** | Input Action 系统：动作阶段、组合与处理器；键盘、鼠标与手柄（[输入系统](guide/input.md)） |
| **数学** | 64 位数学库——`Float4x4`、四元数、`Transform2D`、AABB、Bounds、视锥体、圆锥、Ray、Plane、Rect 等 |

## 玩法系统

| 模块 | 提供的能力 |
|---|---|
| **3D 物理** | 刚体，盒/球/胶囊/圆柱/圆锥/凸包/网格/地形碰撞体，带悬挂与抓地打滑的车轮碰撞体，球窝/铰链/固定/距离/棱柱/万向等关节与约束，角色控制器，触发器，射线检测与形状查询 |
| **2D 物理** | 每场景 `PhysicsWorld2D`（1 单位 = 1 米）、`Rigidbody2D`、盒/圆/胶囊/多边形/复合碰撞体、碰撞与触发事件、NonAlloc 射线与形状查询、调试绘制 |
| **动画** | 骨骼动画与混合变形；Animator 状态机（层级、AvatarMask、根运动、CrossFade、混合树）；人形骨骼映射与重定向；带曲线与事件的动画片段编辑器（[动画系统](guide/animation.md)） |
| **Playable 与 Timeline** | PlayableGraph 运行时与自定义 Playable；可视化 Timeline 编辑器——轨道、片段、混合、信号 |
| **导航** | NavMesh 烘焙、`NavMeshSurface` / `NavMeshAgent` / `NavMeshObstacle` / `NavMeshLink`、修饰符与体积、动态重建的 tile cache、群体模拟与寻路查询（可选包，见[导航系统](guide/navigation.md)） |
| **音频** | 带衰减与多普勒的空间 3D 音频；WAV / MP3 / OGG / FLAC；效果链（延迟、失真、双二阶滤波、混响、移相器）与自定义效果接口 |
| **UI** | 含 World Space 的 GameObject 驱动 UI：`RectTransform` 布局、按钮、滑动条、布局组、拖放事件；保留模式 XGUI 包（富文本、超链接、内联精灵、安全区、IME 输入、合批） |
| **2D** | 精灵、图集、排序组、九宫格、带调板与规则瓦片的 Tilemap、SpriteShape 样条、像素级相机、2D 骨骼动画、Spine 运行时、PSD 与 Aseprite 导入器（[2D 套件](guide/2d-suite.md)） |
| **地形** | 四叉树 LOD 高度图地形、Splatmap 绘制、GPU 实例化草、带 LOD 距离的树渲染、地形孔洞与专用雕刻编辑器 |
| **VFX** | 节点式 GPU 特效图（生成/初始化/更新/输出块、序列帧、网格输出、受光粒子、SDF 与平面碰撞、湍流、软粒子、子图），以及 GPU 实例化的经典 CPU 粒子系统（[粒子与 VFX](guide/vfx.md)） |

## 图形与渲染

**一套 RHI 抽象，六个图形后端**：Direct3D 12 · Vulkan · OpenGL · Metal · WebGPU · WebGL2。
Vulkan、D3D12 与 OpenGL 是当前完全验收的桌面路径；Metal、WebGPU 与 WebGL2 正在接入中。

- **独立渲染线程**与可扩展、可脚本化的渲染管线（[Standard Render Pipeline](guide/rendering-pipeline.md)）
- **通用渲染管线**——`PipelineAsset` / `ScriptableRenderer` / `RendererFeature` / Volume /
  RenderGraph / RTHandle / 相机堆叠（Forward+、STP、SSGI、APV、LOD 交叉淡出）
- **渲染路径**——Forward-Lit、Forward+、延迟 GBuffer、Renderer2D
- **RenderGraph**——瞬态资源与光栅/计算通道
- **实时 GI**——屏幕空间 GI 加 DDGI 动态辐照度探针体积，六个后端全部验收通过
- **Virtual Geometry**——GPU 驱动的细粒度剔除、簇选择与驻留管理
- **Shader Graph**——节点编辑器加 CLI `inspect` / `patch` / `compile`，输出 GLSL 与 Slang
- **自定义着色器语言**——`#include`、多 Pass、关键字与变体（[着色器与材质](guide/shader-material.md)）
- **光照**——HDR + PBR 金属度工作流；点光/聚光/平行光逐光源阴影、最多 4 级联、点光立方体
  阴影、动态阴影图集、光 Cookie、渲染层、反射探针、烘焙光探针、渐进式光照贴图烘焙
  （[光照与全局光照](guide/lighting-gi.md)）
- **后处理**——多种色调映射、Bloom、FXAA / SMAA / TAA、GTAO、屏幕空间反射、Bokeh 景深、
  体积雾、镜头光晕、屏幕空间阴影与贴花、噪点/暗角/色差；可选 Post Processing 包提供
  Layer / Volume / Profile 工作流
- **Volume 框架**——通过 `.volumeprofile` 资产做全局与局部混合
- **渲染器**——网格、蒙皮网格、线、精灵、GPU 实例化、视锥剔除、带模板的 LOD 交叉淡出
- **其他**——渲染纹理、Texture3D、grab pass（深度感知折射/热浪/磨砂玻璃）、透明、程序化/
  立方体/渐变天空盒、STP 时域超分、MSAA
- **调试**——Frame Debugger（事件树、RT 预览、完整状态检查）与 Rendering Debugger

## 内容管线

| 模块 | 提供的能力 |
|---|---|
| **资产数据库** | `.meta` 文件 GUID 引用、导入缓存与文件监视自动重导入、基于特性的自定义导入器、确定性 GUID 子资产、双向依赖跟踪、多线程加载 |
| **格式** | 模型 GLTF / GLB / OBJ / FBX；纹理 PNG / JPG / BMP / TGA / PSD / HDR / DDS / EXR；音频 WAV / MP3 / OGG / FLAC；2D 另有 Aseprite 与带骨骼的分层 PSD |
| **AssetBundles 与热更新** | Bundle 构建管线、Provider/Handle 引用计数、清单版本管理、虚拟文件系统与流式加载、LZ4 压缩、下载器与解密分层（[AssetBundle](guide/assetbundles.md)） |
| **构建系统** | 独立播放器导出、`.xenginepak` 打包资产、仅导出已用资产、按平台的构建配置与配置 UI（[构建与发布流程](platforms/build-publish.md)） |
| **过程感知** | 每次编辑将作者/意图/增量记入可查询的操作日志——对人类与 agent 同等开放 |

## 第一方包

核心 2D 与渲染原语内置于引擎；其余能力以 `com.xengine.*` 可选包经编辑器内包管理器或
`xengine-cli` 安装：

- **2D**——`feature.2d` 元包与 `2d.*` 子包（动画、瓦片地图、像素完美、PSD/Aseprite 导入器等）、Spine 系列运行时
- **渲染与特效**——Post Processing、Effect Graph（VFX）、RPG 粒子特效、GPU Animation、Bone Cloth
- **玩法与工具**——AI Navigation、Camera Rig、Input System、NodePlay、Timeline、Terrain、Voxel World、Geometry Builder、Unity 资产导入
- **UI**——XGUI、XUI、FairyGUI、Hudmesh、WebSurface
- **脚本与平台**——XTS TypeScript、IL Interpreter、Ads，以及 Android / HarmonyOS / iOS / Web 构建支持模块

完整清单与逐包说明见[包概览](packages/index.md)。

## AI 原生工具链（MCP）

XEngine 通过 **stdio 上的 MCP** 向 AI agent 与 CLI（`xengine-cli`）开放自身，两条通道：

- **离线 Host——120+ 工具**：无需编辑器运行即可操作磁盘上的工程——场景与预制体编辑、
  资产导入/检索/检查/补丁、Animator 状态机与混合树、NavMesh、Shader Graph、VFX Graph、
  Volume、材质、包管理、构建与无头运行等。
- **编辑器内运行时——20+ 工具**（`--serve`）：播放模式控制、实时场景修改、选择、菜单、
  截图、渲染统计、帧调试、动画与 VFX 预览。

安全护栏是协议的一部分：四级风险级别的能力目录、`dryRun` 预演、并发编辑哈希预检、幂等键，
以及为每次变更记录作者/意图/增量的过程日志。另有 40+ 份创作技能文档供 agent 按工作流
取用，及生成式资产网关——`gen_submit` 等工具对接多家生成服务（3D 模型、精灵、天空盒、
音频、图像），生成配方写入资产 `.meta`，任何资产都可复现地重新生成。详见
[xengine-cli 与 MCP](getting-started/cli-and-mcp.md)。

## 性能文化

性能决策一律来自**实测的帧时间、吞吐、内存分配与 GPU 开销**——而非直觉。仓库内建了
强制手段：

- **`XEngine.Analyzers`（PR0001–PR0007）**——针对每帧 CPU 热路径的 Roslyn 分析器：禁用
  LINQ、`[HotPath]` 检测、分配检测；放宽规则需要 benchmark 证据与配套测试。
- **性能契约测试**——可逐轮复现分配字节数的零分配探针与帧循环契约测试。
- **跨图形后端的字节级截图回归**——改变像素的渲染变更无法悄悄混入。

代表性测量：XTask 同步完成 0.93 ns / 0 B 分配；六条 Transform 路径 0 B 分配；编辑器空闲
占用单核 0.365%（空场景、Release、30 秒采样）。
