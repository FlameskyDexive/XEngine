# 着色器与材质

XEngine 的着色器是 **双 DSL 文本资产**（`.shader`）：同一个文件里同时写 GLSL 与 Slang 两段
实现，引擎按后端取用——OpenGL/WebGL2 直接吃 GLSL 源，Vulkan/D3D12 等现代后端把 Slang 源
编译成字节码。材质（`.mat`）引用一个着色器并填一组属性值。两类资产都可以手工编辑，也有
Shader Graph 节点图（`.shadergraph`）可视化生成 `.shader`。

## .shader 结构

```text
Shader "My/HeroPbr"

Properties
{
    _MainTex   ("Albedo", Color) ...
    _Metallic  ("Metallic", Range(0,1)) = 0
}

Pass "Forward"
{
    Tags { "LightMode" = "Forward" }
    Blend Off
    ZWrite On

    GLSLPROGRAM
    Vertex  { ... }
    Fragment { ... #include "XEngineCG" ... }
    SLANGPROGRAM
    ...
}
```

要点：

- **Pass 与 LightMode 标签**决定该 Pass 被管线的哪个阶段拾取：`Forward`、`Prepass`（统一
  深度/法线预处理）、`GBuffer`、`GiAlbedo`（实时 GI 采集）、`ShadowCaster`、`Decal`、
  `Fullscreen` 等；多个 Pass 按声明顺序执行；
- **Properties** 块声明材质可调属性（颜色、浮点、范围、贴图、向量），引擎自动上传；
- `Blend` / `ZTest` / `ZWrite` / `Cull` 光栅状态按 Pass 配置；
- 共享函数库用 `#include` 引入：`XEngineCG`（核心工具）、`VertexAttributes`、
  `StandardSurface`、`StandardLighting`（Slang 侧）/ `Lighting`（GLSL 侧）、`ShaderLibrary/`
  下的光照 cookie、GI 探针、LightBVH 聚簇光照等；Lit 着色器最终走
  `CalculateForwardLighting` / `StandardCalculateLighting` 这类入口与管线对接。

内置着色器族覆盖常见需求：Standard PBR（含 Prepass/GBuffer/Shadow 全套 Pass）、Unlit、
粒子、线、精灵与 2D 光照（SpriteLit / Light2D / Shadow2D）、UI 系列、三种天空盒（程序化 /
渐变 / 立方体贴图）、折射、体积雾、网格与 Gizmo、后处理效果着色器（Bloom、TAA、GTAO、
UberPost 等）。播放器构建会按启用的渲染器特性做着色器变体裁剪。

## 材质（.mat）

`Material`（`XEngine.Runtime.Resources.Material`）= 着色器引用（GUID）+ 分类属性袋
（颜色/浮点/整数/向量/贴图）+ 启用的关键字列表：

- **表面类型**（`_Surface`）：Opaque / Transparent——透明面进 2500+ 渲染队列；
- **渲染队列**：`RenderQueue`，-1 表示交给着色器 Pass 决定（Geometry 2000、AlphaTest 2450、
  Transparent 3000、Overlay 4000）；
- **关键字**：`[Toggle(_KW)]` / `[KeywordEnum]` 声明的着色器变体开关，Inspector 里勾选，
  存进材质；
- **投影开关**：`_CastShadows` 属性可让材质不投影；
- 运行时批量调参用 `MaterialPropertyBlock`（不改资产、不打断合批）。

材质在 Inspector 里编辑（见 [Inspector](../editor/inspector.md)），离线工具链：

```bash
xengine-cli material-inspect --project <项目路径> --material Assets/Mat/Player.mat
xengine-cli material-patch --project <项目路径> --material Assets/Mat/Player.mat \
  --patches '[{"path":"_properties/_colors/_MainColor/R","value":"0.5"}]' \
  --expected-before-hash <hash> --idempotency-key <key> --intent "把主角调成红色"
```

补丁路径形如 `_properties/_floats/_EmissionIntensity`、`_properties/_textures/_MainTex/AssetID`
（贴图绑 GUID）；`--expected-before-hash` 提供漂移保护，改动写入操作日志。

## Shader Graph

[Shader Graph 窗口](../editor/shader-graph-window.md)以节点图创作着色器，资产为
`.shadergraph`（Echo 文本：属性表 + 节点表 + 边表）：

- **Master 节点**定目标：**Unlit**（输出 Albedo/Emission）、**Lit**（PBR：Albedo/Normal/
  Metallic/Smoothness/Emission，走管线光照与 GI）、**Decal**（贴花）、**Fullscreen**
  （全屏效果）；
- **属性**带显示名、类型、默认值与属性标注（`[HDR]`、`[Toggle(_FEATURE_ON)]`、
  `[KeywordEnum]`），连续同名分组会折叠成 Foldout；
- **节点库**覆盖数学、向量、纹理采样、UV、渐变、菲涅尔等常用运算，连线即数据流；
- **编译**产出 `.shader` 文本（`GLSLPROGRAM` 与 `SLANGPROGRAM` 双段俱全，Lit 目标自动接
  光照库；贴花/全屏目标输出对应 LightMode 标签的 Pass）。编译是派生步骤：改图后重新编译。

离线工具：`shadergraph-inspect` / `shadergraph-patch` / `shadergraph-compile`（可
`--out` 指定输出 `.shader` 路径）。

## 自定义着色器工作流

1. 手写 `.shader`（复制内置 `Unlit.shader` 改起）或拖一张 Shader Graph；
2. 需要 PBR/光照/GI 就把片元交给 `StandardLighting` 入口，不要自算聚簇光照；
3. 新建 `.mat` 挂上着色器，拖给 `MeshRenderer`；
4. 变体开关用关键字属性而非复制着色器；播放器构建的变体裁剪由渲染器特性开关自动驱动
   （全局开关见 `StandardRenderPipelineGlobalSettings` 资产）。

## 相关页面

- 光照与 GI 在着色器里的来源：[光照与全局光照](lighting-gi.md)
- 后处理全屏效果：[后处理与 Volume](postprocessing.md)
- 管线阶段与渲染路径：[Standard Render Pipeline](rendering-pipeline.md)
