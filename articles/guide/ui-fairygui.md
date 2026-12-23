# FairyGUI

`com.xengine.fairygui` 是官方可选包，为引擎带来完整的 FairyGUI 运行时（`FairyGUI`
命名空间）：用 FairyGUI Editor 制作的界面工程（`.fui` / `*_fui.bytes` 二进制包 + 纹理
图集）可以直接载入并在引擎的 OpenGL、Vulkan、Direct3D 12 后端上原生运行。包随编辑器
分发，安装前在 Package Manager 里保持未挂载状态（见[包概览](../packages/index.md)）。

它硬依赖 [XGUI](ui-xgui.md)（`com.xengine.xgui`），安装时一并带入。

## 工程导入与加载

- 编辑器导入器（`FairyGuiPackageImporter`）把 `.fui` / `*_fui.bytes` 文件导入为界面包
  资产；`Window/FairyGUI/Packages` 窗口管理已载入的包。
- `UIPackage` 二进制加载器完整支持 v1/v2+ 格式，提供同步加载与基于
  [XTask](../scripting/xtask.md) 的异步加载两种方式。
- `GameObject/FairyGUI/` 菜单一键创建承载组件；编辑器内 MCP 工具
  （`runtime_fairygui_state` / `runtime_fairygui_tree` / `runtime_fairygui_set_controller`
  / `runtime_fairygui_play_transition`）支持在运行中的编辑器里检查显示树、切换控制器、
  播放过渡。

## 显示树与渲染

显示树为 `Stage` → `Container` → `DisplayObject`（`Image`、`Shape`、`MovieClip`、
`TextField`、`RichTextField`、`InputTextField`、`GoWrapper`）。渲染层：

- `NGraphics` 动态构建网格并经引擎网格流上传，支持 `FairyBatching` 合批、软/硬矩形裁剪、
  动态模板（Stencil）/颜色掩码与混合模式。
- `NTexture` 包装引擎 `Texture2D` / `RenderTexture` / `Sprite`，处理旋转图集 UV 与可选
  独立 alpha 纹理；材质管理器按帧池化关键字/混合/裁剪材质变体。
- 内置 `Image`、`Text`、`BMFont`、`BlurFilter` 着色器以 GLSL 与 Slang 双源注册进引擎
  内置资产。

## 文本、字体与输入

- 包自带动态字体图集：像素栅格对齐、大字号 SDF 覆盖、合成粗体/斜体、中文等 CJK 字符
  自动回退；同时支持 AngelCode 位图字体。
- HTML/UBB 富文本、`TypingEffect` 打字机效果与计时器都基于 XTask 驱动。
- `Stage` 统一处理输入、焦点、输入法（IME）与音频提示。

## UI 框架组件

运行时组件与原 API 对齐：`GRoot`、`GComponent`、`GObject`、`GButton`、`GList`、
`GTree`、`GComboBox`、`GSlider`、`GProgressBar`、`GScrollBar`、`Window`、`PopupMenu`、
`ScrollPane`，以及 `Controller`、`Relations`、`Gears`、`Transition` 关键帧时间线、
`GTween` 补间、`ColorFilter` / `BlurFilter` 滤镜和 `GLoader3D`。安装了 Spine 包时，
`GLoader3D` 可经 `FAIRYGUI_SPINE` 桥加载 Spine 骨骼动画（见[动画系统](animation.md)）。

## 承载方式

| 组件 | 用法 |
|---|---|
| `UIPanel` | 屏幕覆盖层（经 `FairyOverlayLayer`）、屏幕相机空间（经正交 `StageCamera`）或直接置于 3D 世界 |
| `UIPainter` | 离屏相机捕获为 RenderTexture，绑到 3D `MeshRenderer` 的材质上（如模型内嵌屏幕） |
| `UIContentScaler` | ScaleWithScreenSize / ConstantPixelSize / ConstantPhysicalSize 三种缩放 |

## 官方示例

Package Manager → **FairyGUI** → 内置示例页提供六个示例，覆盖完整的组件画廊（Basics）、
分页背包列表（Bag）、关键帧过渡时间线（Transition）、千项虚拟化列表与手势（ScrollPane）、
折叠树视图（TreeView），以及基于 XTask 异步驱动的全局/窗口级模态等待（ModalWaiting）。

## 选型建议

三套 UI 并不互斥：XGUI 适合直接在场景里拼 GameObject 界面；XUI 适合文本化、可离线校验、
由 agent 批量产出的界面工程（见[XUI](ui-xui.md)）；FairyGUI 包则服务于既有 FairyGUI
Editor 工作流的团队，复用其编辑器产物与组件语义。三者共享同一输入与渲染底座。
