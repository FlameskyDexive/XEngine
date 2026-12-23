# Effect Graph（VFX）窗口

Effect Graph 窗口用节点图构建 GPU 粒子特效：上下文（Context）→ 积木（Block）的
纵向编排，外加属性黑板与内嵌 GPU 预览。产物是 `.vfx` 资产，场景中通过
**Visual Effect** 组件（`Effects/Visual Effect`）播放，经典 Particle System 仍可用于
传统粒子。菜单入口：`Window/Effects/Effect Graph`（由 `com.xengine.vfx`
包提供）；Project 窗口**双击 `.vfx` 资产**直接打开；新建入口：
`Assets/Create → Effects/Effect Graph`。

## 窗口布局

- **左侧属性侧栏**（140–320 可拖拽）：图的公开属性黑板；
- **中央画布**：上下文节点与挂在下面的 Block 列表；
- **右侧内嵌预览条**（140–280 可拖拽）：GPU 实时预览，显示发射速率等摘要
  （如 `Rate 60`）；
- **顶部工具条**：Compile 按钮与编译错误显示。

编辑黑板上层叠加统一 Undo（快照式），改动可 Ctrl+Z 回退。

## 图结构：上下文与积木

特效按生命周期纵向编排为四类**上下文**，Block 自上而下挂在对应上下文内、按顺序执行：

| 上下文 | 职责 | 常用 Block |
|---|---|---|
| **Spawn** | 生成时机与数量 | Constant Spawn Rate、Spawn Over Distance、Burst、Periodic Burst |
| **Initialize** | 初始化粒子属性 | Set Velocity / Set Color / Set Size / Set Lifetime、Position Shape、Sequential、Inherit Velocity |
| **Update** | 每帧演化 | Gravity、Color Over Life、Size Over Life、Size Over Speed、Add/Multiply/Overwrite 系列（位置/颜色/大小/速度/寿命/年龄） |
| **Output** | 呈现方式 | Output Particle Quad（面片）、Mesh（网格）、Strip（条带）、Decal（贴花） |

Block 的执行顺序即列表顺序，同一上下文内可以叠加多个 Block 组合行为。

## 属性黑板

黑板属性在编译后成为组件上可调的参数。侧栏提供快捷按钮：

- **Add Float**、**Add Vector**、**Add Texture**；

完整类型支持：Float、Float2、Float3、Float4、Color、Texture、Mesh、Texture3D。
属性节点可以在 Block 参数中引用，实现"一个图、多套参数"的复用。

## 编译与预览

- **Compile** 把图编译为 GPU 粒子设置（`VfxGraphCompiler`），错误显示在窗口内；
- 内嵌预览用实际 GPU 管线渲染当前图，调参即时可见；
- 保存后的 `.vfx` 资产可在 Inspector 里替换材质、调整容量等运行配置。

## 典型工作流

1. 新建 Effect Graph，从模板上下文出发（Spawn → Initialize → Update → Output）；
2. Spawn 里用 Constant Spawn Rate 定基数，用 Burst 做爆点；
3. Initialize 里设初始颜色/尺寸/寿命，Position Shape 决定发射体积；
4. Update 里叠 Color/Size Over Life 做生命周期动画，Gravity 做物理趋势；
5. Output 选面片或条带输出，Compile 后看预览，黑板属性留给场景按需覆写。

## 相关页面

- 粒子系统与 Effect Graph 的运行时：[粒子与 VFX](../guide/vfx.md)
- 相关包（渲染与特效类）：[渲染与特效包](../packages/rendering-fx.md)
- 特效与时间线结合：[Timeline 窗口](timeline-window.md)
