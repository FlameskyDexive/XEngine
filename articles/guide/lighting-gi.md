# 光照与全局光照

XEngine 的光照系统覆盖实时光源与阴影、环境与雾、反射/光照探针，以及两条全局光照路线：
**烘焙**（光照贴图 + 探针 SH）与**实时**（Surface Cache GI）。场景环境（天空、环境光、雾）
在 [Scene](xref:XEngine.Runtime.Resources.Scene) 上统一配置；本文关注组件与工作流。

## 光源组件

三种实时光源都是 [Light](xref:XEngine.Runtime.Light) 的派生组件，挂在 GameObject 上：
`DirectionalLight`（方向光）、`PointLight`（点光源）、`SpotLight`（聚光灯）。

共用字段（`Light` 基类）：

- `Color` + `Intensity`；`Unit` 可切换光度单位（无单位 / 勒克斯，含参考距离）；
- `CastShadows` / `ShadowQuality`（硬/软）/ `ShadowStrength` / `ShadowBias` /
  `ShadowNormalBias`；
- `BakeMode`——**Realtime / Mixed / Baked**：Baked 光源完全退出实时集合，只进烘焙；
  Mixed 光源的间接贡献进烘焙，直射仍实时；
- `Cookie`——RGB 遮罩贴图：方向光做正交投影（`CookieSize`），点/聚光打进共享 cookie 图集；
  `CookieIntensity` 控制混合；
- `RenderingLayers`——8 个命名位，决定影响哪些渲染器（与相机剔除无关，见
  [Standard Render Pipeline](rendering-pipeline.md)）。

方向光另有级联设置：级联数（2/4）、`ShadowDistance`、均匀或自定义分割比例、级联间过渡
宽度与远端淡出。点/聚光各自有分辨率档位；聚光有内外锥角平滑衰减。

## 阴影

所有实时光影进一张**阴影图集**（管线资产 `ShadowAtlasSize`），静态/动态投射物分层管理，
软阴影用 PCF 核（Low 4 / Medium 8 / High 16 taps）。方向光阴影按级联采样，超出
`ShadowDistance` 时平滑淡出，或在 ShadowMask 模式下交叉淡入烘焙阴影。可选的"屏幕空间阴影"
渲染器特性从深度图提取方向光接触阴影（见 [Standard Render Pipeline](rendering-pipeline.md)）。

## 环境与雾

场景级设置（编辑器的 Environment 面板，序列化在 `.scene` 里）：

- **天空盒**：程序化 / 纯色 / 渐变 / 自定义材质；相机的 `ClearFlags` 可选沿用场景天空盒；
- **环境光**：均匀单色或半球（天/地双色）；强度与颜色参与所有 Lit 着色器的 GI 项；
- **雾**：线性 / 指数（平方）距离雾；**高度雾**支持两层密度叠加、高度衰减、起始/截止距离、
  方向光透射染色；场景可再放 `FogVolume` 组件做局部体积雾（最多 16 个参与混合）。

## 探针与反射

- **ReflectionProbe**：烘焙（Baked）或实时（Realtime）两种模式；轴对齐盒状影响区，
  `BlendDistance` 控制边缘过渡，`BoxProjection` 支持盒投影矫正，`Importance` 决定混合权重；
- **LightProbeGroup**：摆放烘焙光照探针；烘焙时探针 SH 做四面体剖分，运行时对动态物体按
  四面体插值采样（`LightProbeVolume` / 自适应探针体积）。

## 烘焙：光照贴图与 ShadowMask

编辑器 Lighting 窗口（见 [Lighting 窗口](../editor/lighting-window.md)）驱动 CPU 光子烘焙器：

- 收集场景中勾选 lightmap-static 的渲染器与光源，按网格的 UV2（无则回退 UV0）展开图集；
- 可调：图集尺寸（默认 1024）、每单位纹素、迭代次数、弹射次数、样本数、俄罗斯轮盘、
  探针样本、边缘膨胀、几何引导的 a-trous 去噪、是否把天空/环境色作为射线末端辐射；
- 产物写入 `<场景名>_lightmaps/` 文件夹：**光照贴图图集页**（RGBM 编码 PNG 或线性 EXR）、
  可选的方向光照贴图（主间接方向 + 方向性）、可选的 **ShadowMask** 页（R 通道 = 主方向光
  遮挡，GBA = 附加混合光源）与探针 SH 数据，全部登记进场景的 `BakedLighting`。

混合光照模式决定烘焙与实时的合成方式：**BakedIndirect**（只烘间接，阴影全实时）、
**Shadowmask**（静态阴影烘焙进 mask 与实时阴影相乘）、**DistanceShadowmask**（实时阴影在
`ShadowDistance` 内、烘焙阴影在外，平滑交叉）、**Subtractive**（直射全烘，实时阴影把光照
贴图压向减色阴影色调）。

## 实时 GI：Surface Cache

完全动态、免烘焙的全局光照（`GiMethod.SurfaceCache`），同一套代码路径跑满六个后端：

1. **表面辐射缓存**：不透明表面的出射辐射以屏幕空间颜色 + 深度/法线（统一预处理）为源；
2. **SSGI gather**：逐像素余弦分布的屏幕空间射线（蓝噪声抖动 + Halton 时域抖动）做深度
   行进，时域累积到相机历史，再边缘感知双边模糊合成；
3. **辐照度探针体积**：跟随相机的贴片化探针网格（八面体编码的辐照度 tile + 深度矩可见性），
   每帧轮转刷新一部分 tile，EMA 混合——补足屏幕空间射线拿不到的离屏与背后内容；
4. **着色器重建**：Lit 着色器在 GI 项采样探针体积（三线性 + 偏置/可见性），叠加 SSGI
   细节；静态烘焙物保持光照贴图路径，动态物保持探针 SH 路径，互不干扰。

配置三处：

- **场景**（`Gi` 参数）：开关、方法（ScreenSpace / SurfaceCache）、追踪模式（Auto/Software/
  Hardware）、质量档位（Low/Medium/High/Ultra/Custom）、强度、缓存尺寸/容量/每帧更新、
  多次弹射；
- **QualitySettings**：质量档位统一换算缓存与预算；
- **GiVolumeComponent**（挂 [Volume](postprocessing.md)）：逐项覆写场景参数，随相机位置
  混合——近处用高配置、远景自动降级。

WebGL2/OpenGL 这类无计算着色器的后端全程走片段路径；半浮点渲染目标不可用时 SSGI 自动
降级到 8 位目标（探针刷新跳过），其余部分照常工作。

## 工作流建议

- 小场景或美术定稿后：直接烘焙（BakedIndirect/Shadowmask）+ 探针，运行时成本最低；
- 大世界、日夜循环、频繁改动：开 Surface Cache 实时 GI，静态物可不烘；
- 两者可共存：静态走贴图、动态走实时，切档与 Volume 覆写做性能伸缩。

反射与 GI 之外的画面控制（Bloom、色调映射等）见
[后处理与 Volume](postprocessing.md)；材质端如何接收 GI 见
[着色器与材质](shader-material.md)。
