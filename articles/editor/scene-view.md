# Scene 视图

Scene 视图是 3D 场景的编辑工作台：在这里导航场景、选择对象、用变换工具摆放物体、
预览光照与 Gizmo。菜单入口：`Window/General/Scene`（快捷键分组 Scene）。

## 视图导航

| 操作 | 方式 |
|---|---|
| 环绕（orbit） | 按住 Alt + 鼠标左键拖动，绕当前枢轴点旋转 |
| 推拉（dolly） | Alt + 鼠标右键拖动缩放距离；滚轮随时前后推拉 |
| 平移（pan） | 按住鼠标中键拖动 |
| 飞行（fly） | 按住鼠标右键进入鼠标视角，WASD 移动，Shift 加速；飞行中滚轮调整飞行速度，E 或 Space 上升、Q 下降 |

聚焦与对齐：

- **F** 把相机取景到当前选中对象（空物体、相机、灯光同样有效）。
- **Shift+F** 开启"聚焦锁定"：只要保持选中，相机会持续跟随该对象；任何一次相机
  导航（环绕/飞行等）都会解除锁定。
- **Ctrl+Shift+F** 把选中对象对齐到当前视角（Align With View）。
- 视口右上角有一个**姿态立方体**（orientation cube）：点击它的面可以吸附到
  Right / Top / Front / Left / Bottom 等正交视角，中心恢复 Free 视角。
- 点击 **2D** 切换到正交、轴对齐的 2D 模式，与 3D 透视模式共享场景内容。

## 变换工具与 Gizmo

顶部叠加的工具条（Tool Settings）提供：

- **W / E / R / T** 分别切换移动（Translate）、旋转（Rotate）、缩放（Scale）与
  万能（Universal）工具；选中对象后视口内出现对应的变换 Gizmo。
- **Handle Pivot**：Center（围绕选区中心）或 Pivot（围绕活动物体的轴点）。
- **Handle Orientation**：Global（对齐世界轴）或 Local（对齐物体旋转）。
- 拖动 Gizmo 时按住 **Ctrl** 启用网格吸附；也可以在 Grid and Snap Settings 弹窗里
  打开常驻吸附（移动增量默认 0.25，旋转默认 15°，缩放默认 1）。
- **Gizmos** 下拉控制 Gizmo 可见性：选中轮廓、3D 图标与图标大小，以及按组件分类
  开关各组件绘制的 Gizmo；工具条上的 FX 菜单决定 Scene 视图是否套用图像后处理效果，
  Scene lighting / Audio 开关分别控制编辑视图的实时光照与未播放时的场景音频。

## 绘制模式（Draw Modes）

左上角的绘制模式菜单在以下模式间切换：

- **Shaded** —— 默认的着色视图；
- **Wireframe** / **Shaded Wireframe** —— 线框与着色+线框；
- **Unlit** —— 不含光照的纯色视图；
- **Debug** —— 一组调试绘制模式（点开右侧的调试按钮选择具体模式）。

## 网格与叠加层（Overlays）

Scene 视图的信息都以**叠加层**形式浮在视口上，可以拖动归组、通过工具条的 Overlays
菜单整体开关：

- **Grid**：场景网格，Grid Settings 弹窗可以调整网格尺寸（三轴可联动）、透明度、
  网格平面位置与旋转（Copy from Active Object 一键把网格对到所选物体上），
  也可恢复到世界原点。
- **相机预览**：以所标记 Main Camera（或场景中的第一个相机）的视角渲染的小窗，
  可缩放，可选择是否匹配 Game 视图宽高比。

## 选择与拾取

- 单击拾取对象；在同一位置**连续单击会轮换**穿过重叠的对象（点击循环）。
- 按住左键拖出**橡皮筋框选**可以一次选中多个对象；框选完成的那次点击不会再次触发拾取。
- 选中后可在 Inspector 编辑，或在 Hierarchy 中同步高亮（两处选择共享同一 Selection）。

## 拖放与场景内创建

- 从 Project 窗口把资产拖进 Scene 视口即可按资产类型生成对象（模型、预制体等）；
  拖到对象上还可以完成引用赋值等交互。
- 在 Scene 视图与 Hierarchy 共享选中状态；删除、复制等操作与 Hierarchy 的快捷键一致
  （Delete、Ctrl+D、Ctrl+C / Ctrl+V）。

## 相关页面

- 变换工具与对象创建的完整流程：[Hierarchy 层级窗口](hierarchy.md)
- Gizmo、调试绘制与渲染排查：`Window/Analysis/Rendering Debugger`（见
  [编辑器总览](overview.md)）
- 光照、天空盒等环境设置在 [Lighting 光照窗口](lighting-window.md)
