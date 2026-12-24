# 2D 套件

XEngine 的 2D 能力分两层：**运行时核心**（Sprite、Renderer、像素完美相机、2D 物理、
骨骼变形）内置在引擎 Runtime 中，始终可用；**工作流包**（动画、瓦片、形状、导入器、
像素完美工具）以 `com.xengine.2d.*` 系列包提供，可按需安装。官方元包
`com.xengine.feature.2d` 一次装齐全部可选子包（见[包概览](../packages/index.md)）。

## 运行时核心

- [SpriteRenderer](xref:XEngine.Runtime.SpriteRenderer)：在 XY 平面上绘制
  [Sprite](xref:XEngine.Runtime.Resources.Sprite)。绘制模式 Simple / Sliced / Tiled
  （`DrawMode` + `Size` 定义绘制矩形），支持 `FlipX` / `FlipY`、排序层（`SortingLayer` /
  `SortingOrder`）、与 [SpriteMask](xref:XEngine.Runtime.SpriteMask) 的遮罩交互，以及
  材质属性块（`MaterialPropertyBlock`）级别的逐实例覆盖。
- [SpriteAtlas](xref:XEngine.Runtime.Resources.SpriteAtlas)：图集打包与按图集渲染，
  减少绘制调用。
- [PixelPerfectCamera](xref:XEngine.Runtime.PixelPerfectCamera)：像素完美相机的运行时
  核心（裁剪、缩放对齐）。
- [Physics2D](xref:XEngine.Runtime.Physics2D)：内置 2D 物理世界，见
  [物理系统](physics.md)。
- `Animation2D` 系列（`SpriteSkin` / `Bone2D` / `SpriteLibrary` / `SpriteResolver` /
  翻书动画）：精灵骨骼变形与换装，由动画状态机与片段直接驱动，见
  [动画系统](animation.md)。

以下各节按包组织；每个包都可以独立安装升级，也可经 `com.xengine.feature.2d` 一并安装。

## 2D Sprite 与 2D Common（内置）

`com.xengine.2d.sprite` 与 `com.xengine.2d.common` 随编辑器自动挂载：前者提供精灵图集
工作流、SpriteRenderer 绘制模式、保留模式批处理与排序组（Sorting Group）；后者是共享
的 2D 类型、排序与工具库，被 Sprite、Tilemap 与 Pixel Perfect 依赖。运行时核心仍在
引擎 Runtime，这两个包叠加的是工作流层。

## 2D Animation（可选）

`com.xengine.2d.animation` 提供骨骼变形工作流的完整编辑支持：`SpriteSkin` 蒙皮、
`Bone2D` 骨骼层级、`SpriteLibrary` 换装类别、IK（反向动力学）解算，以及可在时间线里
引用精灵对象的 Sprite 对象引用轨道。装包后给精灵绑定骨骼、刷权重，再用普通动画片段
驱动骨骼即可。

## 2D Tilemap 与 Tilemap Addons（可选）

`com.xengine.2d.tilemap`：`Grid` 网格、`Tilemap` 瓦片层、`TilemapRenderer` 渲染器、
调色板（palette）绘制工具，以及稀疏分块（sparse chunk）渲染——大地图只为有瓦片的区域
生成渲染数据。配套的 `com.xengine.2d.tilemap.extras` 提供进阶瓦片与笔刷：`RuleTile`
（邻接规则自动选图）、`AnimatedTile`（多帧动画瓦片）、`WeightedRandomTile`（加权随机
变体）、`GameObjectTile`（放置预设体）和额外笔刷。

## 2D Shape Sprite（可选）

`com.xengine.2d.spriteshape` 用样条曲线生成 2D 形状：

- `SpriteShapeController` 持有开放或闭合的 `SpriteShapePoint` 样条；
- `SpriteShapeProfile` 把切线角度区间映射到填充/边缘/角点精灵 id；
- `Bake()` 对闭合样条做三角剖分填充（按内容哈希缓存），并按 profile 生成 CPU 边缘条带
  与可选角点；开放样条跳过填充、仅烘焙边缘；
- `BakeCollider()` 把样条复制到同 GameObject 的 `PolygonCollider2D` 上，地形、藤蔓、
  边界墙一气呵成（与[物理系统](physics.md)联动）。

## 2D Pixel Perfect（可选）

`com.xengine.2d.pixel-perfect` 围绕运行时的 `PixelPerfectCamera` 提供像素完美工作流：
按整数倍缩放的相机裁剪、窗口不满整数倍时的拉伸填充、精灵网格对齐（grid snapping），
以及放大预览。`Screen` 的 `scale-mode="pixel"`（见[XUI](ui-xui.md)）与
`GameCanvas.PixelPerfect`（见[XGUI](ui-xgui.md)）在 UI 侧使用同一套整数像素约束，
像素美术从相机到 UI 全链路保持锐利。

## Aseprite Importer（可选）

`com.xengine.2d.aseprite` 导入 Aseprite 文件：读取图层、cel、标签（tag）、切片
（slice）、瓦片集与瓦片图。引擎导入器输出打包后的 `Texture2D` 与每帧一个 `Sprite`
（跳过空帧），标签可直接对接动画片段——像素动画工作流从 Aseprite 到引擎零手工搬运。

## PSD Importer（可选）

`com.xengine.2d.psdimporter` 导入 Photoshop 文档（`.psd` / `.psb`）：

- **主资产**是展平的合成图像（`Texture2D`），与设计软件里看到的一致；
- **子资产**是每个像素图层一个 `Sprite`，打包进单张图集，按"组路径/图层名"命名
  （如 `header/title`），不同组里的同名图层不会冲突；
- 隐藏图层同样导入并保留可见性标记，由消费方决定它的语义。

解析器移植自 MIT 许可的开源 PSD 解析插件（纯 C#、无原生代码），并链接进离线 Host
工具——不启动编辑器也能解析 PSD 的图层树与像素。已知边界：文本图层按像素导入
（不解析文字引擎数据）；不做角色骨骼自动装配；保留混合模式信息但不做跨图层合成
（合成图直接取文件内的展平结果）。

与 UI 打通的捷径：`xengine-cli xui-from-psd` 按图层命名约定把分层设计稿直接转成
[`.xui` 界面](ui-xui.md)——`btn_*` 组生成按钮、`txt_*` 生成文本、`input_*` 生成输入框、
`img_*` 与未前缀像素层生成图片、未前缀组生成容器。

## 2D Tooling（可选）

`com.xengine.2d.tooling` 汇总共享的 2D 编辑器窗口、Inspector 与调色板工具；装齐 2D
子包后，它的窗口是把上述各包编辑体验粘合起来的入口。

## 安装建议

新建 2D 或混合项目时直接安装 `com.xengine.feature.2d`；只需要个别能力（如只导入
Aseprite）时按包独立安装。内置的 2D Sprite / Common 始终在场，任何包的安装都不会替换
运行时核心。
