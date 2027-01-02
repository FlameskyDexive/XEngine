# 2D 套件

XEngine 的 2D 能力分两层：**运行时核心**（Sprite、Renderer、像素完美相机、2D 物理、
骨骼变形）内置在引擎 Runtime 中，始终可用；**工作流包**（动画、瓦片、形状、导入器、
像素完美工具）以 `com.xengine.2d.*` 系列包提供，可按需安装。官方元包
`com.xengine.feature.2d` 一次装齐全部可选子包（见[包概览](../packages/index.md)）。

## 运行完整示例

在 Package Manager 中安装或更新 **2D Feature**，选择 **Samples → Beacon Keep → Import**。
打开 `Assets/Samples/2D Feature/Beacon Keep/Scenes/BeaconKeepDemo.scene`，按 Play 自动演示。
同目录的 `BeaconKeep.scene` 和 `BeaconKeepTopDown.scene` 分别提供横版和俯视手动玩法。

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
- [Physics2D](xref:XEngine.Runtime.Physics2D)：内置 2D 物理世界，提供距离、弹簧、铰链、滑轨、固定和车轮关节，
  见[关节、锚点编辑与调试](physics.md#2d-物理关节)。
- `Animation2D` 系列（`SpriteSkin` / `Bone2D` / `SpriteLibrary` / `SpriteResolver` /
  翻书动画）：精灵骨骼变形与换装，由动画状态机与片段直接驱动，见
  [动画系统](animation.md)。

以下各节按包组织；每个包都可以独立安装升级，也可经 `com.xengine.feature.2d` 一并安装。

## 2D Sprite 与 2D Common（内置）

`com.xengine.2d.sprite` 与 `com.xengine.2d.common` 随编辑器自动挂载：前者提供精灵图集
工作流、SpriteRenderer 绘制模式、保留模式批处理与排序组（Sorting Group）；后者是共享
的 2D 类型、排序与工具库，被 Sprite 与 Pixel Perfect 依赖。运行时核心仍在
引擎 Runtime，这两个包叠加的是工作流层。

## 2D Animation（可选）

安装 `com.xengine.2d.animation`，打开 **Window → 2D → Sprite Animation**。
拖入 Sprite、图集或 Aseprite 文件，框选帧并调整时长。通过洋葱皮检查动作，点击 **保存并绑定**，
角色的 Animator2D 直接播放 AnimationClip。也可以把 `.anim` 或 Aseprite 文件拖入组件预览框。
选动作后可以直接播放、暂停、拖帧和设为默认，场景会同步预览。

单图角色可用 `SpriteSkin` 切网格、在 Scene 拖出骨链并刷权重。在 `Animator2D` 点 **编辑骨骼**，用 Animation 窗口预览和录制子骨骼轨道。支持纯骨骼片段以及与根精灵轨道一起播放，参见[绑骨、换装与 IK](animation.md#2d-骨骼动画)。

横版角色可把片段命名为 `Idle`、`Run`、`Jump` 和 `Fall`。俯视角色使用 `Idle_Down`、
`Run_Left` 等方向名。Animator2D 读取 CharacterController2D 或 NavMeshAgent2D 的实际速度，
支持四向、八向和缺失方向镜像。关闭 Follow Motion 后可用 `player.Play("Attack")` 手动播放。

## Grid、Tilemap 与 2D 寻路

`Grid` 内置于引擎。Package Manager 中可以单独安装以下功能，也可安装 **2D Feature**
（`com.xengine.feature.2d`）一次装好整套 2D 工具。

- **Tilemap**（`com.xengine.2d.tilemap`）提供图层、渲染、碰撞、Tile Palette 和 TileSet，
  支持规则地形、`RuleTile`、`AnimatedTile`、`WeightedRandomTile` 和 `GameObjectTile`。
- **2D Navigation**（`com.xengine.2d.navigation`）提供 A* 寻路和 `NavMeshAgent2D`。
  可使用独立的 `NavigationGrid2D`，也可直接将地面 Tilemap 拖进角色的 Grid 字段。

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

将 `.ase` 或 `.aseprite` 拖入 Assets。默认每个标签生成一个同名 Animation Clip，
无标签时生成一个全长片段。导入保留透明帧、逐帧时长、方向和重复次数。
安装 `com.xengine.2d.aseprite` 后可在 Inspector 切换是否生成动画片段。
保留源文件和标签名时，重新导入会更新其中引用的片段。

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

## 2D 光照与动态硬阴影

把当前 Standard 渲染管线引用的 Renderer 资源（新项目通常为 `Assets/Settings/Pipeline/New Standard Render Pipeline Asset_Renderer.renderer`）的
**Kind** 设为 **Renderer2D**。保持 Sprite Renderer 的材质为空以使用默认受光材质。先添加低强度 Global 灯，
再添加一个 Point 或 Spot 灯并启用 **Cast Shadows**。Global 不产生阴影；Sprite 灯使用 Cookie。
Spot 朝局部 +X，绕 Z 旋转改变方向；内外角为完整锥角（度），不是半角。选中灯后可在 Scene 中拖动半径和锥角手柄。

给遮挡物添加 **Shadow Caster 2D**：

- **Box**：随物体旋转和缩放的矩形，旧场景默认使用它。
- **Sprite**：跟随同物体当前精灵的 `PhysicsShape`、轴心、显示尺寸和翻转。导入时启用 Tight Mesh
  才有透明度轮廓；未提供轮廓时按精灵矩形处理，不逐帧读取纹理。
- **Collider**：使用同物体第一个 2D 碰撞体的局部轮廓和偏移，支持 Box、Polygon、Circle、Capsule，
  圆弧用线段近似。不支持开放 Edge 或组合碰撞体。
- **Polygon**：编辑局部顶点。附加路径按嵌套奇偶区分实心和孔洞；不要画自相交轮廓。
  点击 **Bake Editable Polygon** 将以上来源冻结为可独立修改的副本，不回写资源。
  拖动顶点调整，拖动边中点插点，Ctrl 点击删点；Esc 取消拖动。

**Self Shadows** 决定阴影从进入轮廓还是离开轮廓开始。关掉它可以让墙自身保持受光。
光源在封闭实心轮廓内时忽略该投影体。受光和遮挡按位分别匹配 **Rendering Layers** 与 **Shadow Layers**，
两者都独立于 Sorting Layer。需要不受手电照射的背景时，将背景只放到 Layer1，手电只影响 Default，
环境灯仍影响全部层。地图请在 Tile Palette 的 **遮挡** 页配置，再给相应图层启用 Tilemap Shadow Caster 2D。

在 **Window → Analysis → Rendering Debugger → Lighting → 2D Debug View** 选择 **First light group**
查看第一组受光纹理，或 **Last shadow mask** 查看最后一盏实际提交阴影的灯（白为未遮挡）。这不是全场景
阴影合并图。切回 None 或点击 Reset 恢复画面。Profiler 显示可见和剔除灯数、受光纹理数、阴影四边形及批数。

## 把骨骼、粒子与灯光接到同一把剑上

[挥砍示例和运行步骤](../../Packages/com.xengine.2d.sprite/Samples~/Starter/README.md) · [阶段验收与性能数据](../../docs/2d-stage11-review.zh-CN.md)

1. 给持剑角色添加 **Particle System**，将 **Emission Bone** 指向手腕的 Bone2D，**Bone Offset** 设为剑尖的局部坐标。选择 **World**，让火花发射后独立运动。用 **Rate Over Distance** 控制沿剑弧的密度。
2. 在 **Emission** 选择 **Circle**，勾选 **XY Plane**。给平台添加 BoxCollider2D，粒子 **Collision** 选 **World2D**。半径为零时用射线，正值按世界单位扫圆。运行时查看 **Casts** 和 **Hits**。
3. 在 **UV Animation** 选 **Sprites**，设置帧数，依次放入 Sprite。FPS 为零时按寿命播放。希望同页合批时，使用保留完整画布的图集帧。
4. 在手腕上添加 **Effect Ribbon 2D**，选择 **Slash**，将 **End Socket** 指向剑尖子物体并清零 **End Offset**。关闭 **Emitting** 后，已采样的刀光会逐渐消失。**Trail** 记录单点轨迹，**Path** 连接局部坐标点，**Lightning** 在两端之间生成闪电。
5. 在主纹理的 Sprite 导入设置里指定同尺寸的 Normal Map、Emission Map 和 Mask Map。法线与遮罩都用线性采样。Mask 的 RGBA 分别控制受光、自发光、法线强度和透明度。打包后可在图集预览切换主图和辅助页。选择 Renderer2D，并让角色使用默认 Sprite Lit，剑尖的 Point 灯会随骨骼移动。

已有 Aseprite 片段时，直接把包含根精灵轨道的 Animation Clip 交给 **UV Animation → Sprites**，保留原片段的不等帧时长。批量选中主图后用 **Find Missing Sprite Maps** 匹配同目录的辅助图并检查结果，再点击 Apply。**Window → 2D → Effects Preview** 可以在编辑模式中预览选中角色、挂点粒子和刀光。倒退时从第零帧重放，固定随机种子便于逐帧对照。

## 让剑刃命中并触发反馈

安装 **2D Combat** 或 **2D Feature**，从包管理器导入 **Blade and Spark**，在空场景把 `BladeAndSpark2D` 挂到使用 Renderer2D 的相机。J 连击、K 闪避、L 发射，空格在横版跳跃，在俯视模式施放连锁闪电。

- 给角色添加 Hit Group 和 Action Clock，给各个 Collider2D 添加 Hurtbox。给攻击方添加 Combatant、Animator 2D 与 Hitbox，连接手腕和剑尖。
- 在 **Window → GAS → Timeline Ability Editor** 添加 ClipTask 片段，选择 **Replace task with 2D attack**，设置动画、有效帧、连击、取消和无敌窗口。
- 打开 **Window → 2D → Combat Monitor** 观察角色状态、拒绝和命中数量。单个角色的多个受击部位在每次判定中共用一次命中机会。

[组件与投射物配置](../../Packages/com.xengine.2d.combat/Documentation~/index.md) · [第十二阶段验收](../../docs/2d-stage12-review.zh-CN.md)
