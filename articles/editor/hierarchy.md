# Hierarchy 层级窗口

Hierarchy 显示当前场景的 [GameObject](xref:XEngine.Runtime.GameObject) 树：创建、组织、
重命名、删除对象都从这里开始。菜单入口：`Window/General/Hierarchy`。

## 布局

- **场景标题行**：列出场景名与展开/折叠箭头；在预制体编辑模式下会变成
  "返回 → 场景名 → 预制体名"的面包屑，并提供 Save and Exit 按钮。
- **工具条**：左侧的"+"按钮打开创建菜单，右侧是搜索框（放大镜图标可切换搜索模式，
  旁边还有跳转搜索窗口的入口）。
- **行内列**：每行除了名称，还有**可见性**（眼睛图标，只在场景里隐藏、不影响运行时
  enabled 状态）与**可拾取**（手掌图标，控制 Scene 视图点击选中）两列，可通过列头
  菜单按需显示/隐藏，并支持按名称 A→Z 排序。

## 创建对象

三种入口共享同一个创建菜单（与 **GameObject** 主菜单同源）：

- 工具条的"+"按钮；
- **右键空白处**直接弹出 Create 菜单；
- **右键已有对象 → Create**，新对象会挂在该对象下面。

内置条目包括：Empty Object；3D Object（Cube / Sphere / Cylinder / Plane / Text Mesh /
Terrain 等）；Light（Directional Light / Point Light / Spot Light / Reflection Probe）；
Effects（Fog 的 Global/Box/Sphere/Cylinder/Cone、Particle System）；Audio（Audio Source /
Audio Listener）；Volume；Camera；UI（Canvas、Text、Button、Slider 等，随 UI 包提供）。
功能包还会追加条目（如 AI 的 NavMesh Surface、地形、Spine 骨骼等）。

## 选择与快捷键

支持点选、Ctrl 多选、Shift 范围选与框选；双击对象会让 Scene 视图取景到它。

| 快捷键 | 动作 |
|---|---|
| Delete | 删除选中 |
| Ctrl+D | 复制（Duplicate） |
| Ctrl+C / Ctrl+X / Ctrl+V | 复制 / 剪切 / 粘贴 |
| Ctrl+Shift+V | 粘贴为子物体（Paste As Child） |
| Ctrl+A | 全选 |
| F2 | 重命名（右键菜单的 Rename 同效，多选时可批量改名） |
| Shift+Alt+A | 切换启用状态（Toggle Active State） |

右键菜单按此分组：Cut / Copy / Paste / Paste As Child、Duplicate、Rename、
Enable/Disable、Hide/Show in Scene、Picking 开关、Select Children、Delete。

## 对象右键菜单的实用条目

- **Isolate Selection / Exit Isolation Mode**：临时只显示某个子树，便于编辑深层结构。
- **Move to View / Move View To**：把对象移动到编辑器相机位置，或把相机移动到对象位置。
- **Properties**：打开 Properties 浮窗，专注编辑该对象（快捷键 Alt+P）。
- **Tag / Layer 子菜单**：批量修改所选对象的标签与层级。
- **预制体实例操作**（选中预制体实例时出现）：Select Prefab Asset（在 Project 中定位
  资产）、Apply Prefab Overrides、Revert to Prefab、Unpack Prefab（保留嵌套预制体）、
  Unpack Completely（递归解除）。

## 场景级操作

右键场景标题行：Save Scene / Save Scene As / New Scene、Select All、Hide All / Show All、
禁用/启用全部拾取、折叠/展开场景。

## 搜索

搜索框支持按名称过滤，放大镜菜单可切换搜索模式；搜索结果仅是过滤视图，不会改动
层级本身。配合 **Quick Search**（Ctrl+K）可以跨 Hierarchy / Assets / 菜单 / 设置全局查找。

## 相关页面

- 组件与属性的编辑在 [Inspector 检视窗口](inspector.md)
- 预制体的完整工作流：[预制体与序列化](../guide/prefab.md)
- 场景文件格式与多场景规则：[场景与 GameObject](../guide/scene-gameobject.md)
