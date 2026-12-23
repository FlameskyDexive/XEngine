# Lighting 光照窗口

Lighting 窗口集中管理场景的环境设置与光照烘焙。菜单入口：`Window/Rendering/Lighting`。
窗口左侧（窄窗口时是顶部下拉）有五个分类：**Skybox、Fog、Ambient、GI、Lightmapping**；
工具条右侧有针对光照设置的 Undo / Redo 按钮，所有改动即时生效并入场景 Undo 记录。

## Skybox

Mode 决定背景来源：

| Mode | 参数 |
|---|---|
| Solid Color | 单色 Color |
| Gradient | 顶部/底部颜色与过渡 Exponent（0.1–5） |
| Material | 自定义天空盒材质（AssetRef 槽位） |
| Procedural | 程序化天空；太阳方向自动取自场景中的 Directional Light |

## Fog

Mode 关闭时无雾；开启后按模式提供 Color，以及：

- **Linear**：Start Distance / End Distance；
- 指数类模式：Density（0–0.1）。

场景中也可通过 `GameObject/Effects/Fog/*` 菜单创建局部雾体（盒/球/锥等），
窗口这里控制的是场景级全局雾。

## Ambient（环境光）

- **Mode**：Uniform（单色）或 Trilight（天空色 + 地面色）；
- **Strength**（0–5）控制整体强度。

环境光与天空盒共同构成基于图像的环境光照输入，概念细节见
[光照与全局光照](../guide/lighting-gi.md)。

## GI（实时全局光照）

基于探测点（probe）体积的实时 GI，参数分三组：

- **基本**：Enable；Strength（0–4）、Radius（0.25–16）、Resolution（档位 0–2）、
  Probe Spacing（0.5–8）、Probes Per Frame（1–32，每帧更新的探测点数）。
- **去噪**：Temporal（时域开关及 Response 0–0.98）、Blur Radius（0–4）。
- **调试视图**：Off / Irradiance / Albedo / Validity / Probes，直接在视口可视化
  GI 中间结果。

## Lightmapping（光照烘焙）

烘焙参数分四组：

| 组 | 参数 |
|---|---|
| Resolution | Atlas Size（256–4096）、Texels / Unit（1–100）、Padding/Dilate（0–16 px） |
| Quality | Bounces（0–8）、Indirect 采样数（1–1024）、Probe 采样数（16–2048）、Backface Cull、Denoise + Denoise Radius（1–8） |
| Environment | Bake Sky / Ambient as GI —— 把天空与环境光一并烘入 |
| Advanced | Russian Roulette（0–1，路径终止加速）、Ignore Albedo（调试用） |

底部是**烘焙卡片**：显示当前参数摘要（如"4096px atlas · 2 bounces · 25 texels/unit"），
点击 **Generate Lighting** 开始烘焙——卡片切换为进度条与状态文字，可随时 **Cancel**；
已有烘焙数据时可 **Clear** 清除。同一时间只允许一个场景在烘焙。

烘焙产物与 Lightmap 的应用方式、以及探测点 GI 与烘焙 GI 的取舍，见
[光照与全局光照](../guide/lighting-gi.md)。

## 相关页面

- 光源组件（Directional/Point/Spot）参数：[光照与全局光照](../guide/lighting-gi.md)
- 场景里创建光源：[Hierarchy 层级窗口](hierarchy.md)
- 后处理与 Volume（Global Volume 的配置）：[后处理与 Volume](../guide/postprocessing.md)
