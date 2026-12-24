# XGUI（内置 UI）

XGUI 是引擎第一方的保留模式（retained-mode）UI 包（`com.xengine.xgui`）：UI 以
GameObject + 组件的树结构存在，与场景、预制体、动画共用同一套对象模型。运行时类型位于
[API 参考 · XEngine.Runtime.UI](xref:XEngine.Runtime.UI)，宿主引擎侧保留
[RectTransform](xref:XEngine.Vector.RectTransform)、[GameCanvas](xref:XEngine.Runtime.GameCanvas)
与平台输入。

## 分层：宿主与包

引擎宿主负责 Canvas 容器、[CanvasRenderer](xref:XEngine.Runtime.UI.CanvasRenderer) 网格
提交与平台输入；包拥有 Graphic、布局、事件与控件。新代码使用包侧的 `Graphic`、`Image`、
`Text`、`Button` 等类型名；旧的 Runtime 兼容组件（如 `UIImage`、`TextComponent`）仍可
反序列化，由类型重定向桥接到包类型。

## Canvas 与缩放

- **Canvas**：覆盖（overlay）Canvas 按设计分辨率布局并随窗口缩放；相机空间与世界空间
  Canvas 用于 3D 场景中的 UI。90°/270° 屏幕旋转会交换宽高，使 Scale With Screen Size
  正确重排竖屏布局。
- **CanvasScaler**：三种缩放模式——Constant Pixel Size、Scale With Screen Size
  （按参考分辨率适配）、Constant Physical Size（按 `dpi / defaultSpriteDpi`）。
- **PixelPerfect**：`GameCanvas.PixelPerfect` 让覆盖 UI 的位置与顶点对齐到整数物理像素；
  世界空间 Canvas 忽略该开关。
- **安全区**：`GameObject/UI/Safe Area` 添加 `SafeAreaFitter`，把拉伸矩形内缩到窗口安全
  区，避开刘海、状态栏与手势条。

## Graphic 与文本

- `Image`：Simple / Sliced / Tiled / Filled 四种绘制模式，`SetNativeSize()` 把精灵像素
  尺寸写入 RectTransform（Inspector 上对应 **Set Native Size** 按钮）。
- `RawImage`：直接显示纹理，支持 UV 矩形与 `SetNativeSize()`。
- `Text`：基于引擎文本系统（Scribe）的富文本。开启 `RichTextEnabled` 后支持样式标签
  （`<b>`、`<i>`、`<u>`、`<color>`、`<size>`、`<font=mono>` 等）、链接（`<link=id>` 与
  `<a href>`）、高亮 `<mark>`、内联 `<sprite>`（由 `TextSpriteAsset` 提供图集），以及
  `<shake>`、`<wave>`、`<rainbow>`、`<typewriter>` 等动效标签。
- **超链接交互**：`FindIntersectingLink` / `HitLink` 按设计空间坐标查询链接，`OnLinkClicked`
  事件在点击链接字形时触发；可选粗体/斜体/等宽字体槽位，未设置时回退到主字体。
- `RaycastReceiver`：无可见网格但参与指针命中的透明 Graphic，用作点击热区。
- 裁剪：包拥有 `RectMask2D` 与 `Mask` 两种裁剪组件；`CanvasGroup` 控制整组透明度与交互。

## 布局

- 布局组：`HorizontalLayoutGroup`、`VerticalLayoutGroup`、`GridLayoutGroup`。
- 适配器：`ContentSizeFitter`（按内容尺寸）、`AspectRatioFitter`、`LayoutElement`。
- `LayoutRebuilder.MarkLayoutForRebuild` 标记延迟重建，`ForceRebuildLayoutImmediate`
  立即重建；文本会向布局系统上报期望宽高，fitter 据此按文本测量结果定尺寸。
- 溢出控制：文本支持换行、溢出、截断（`Truncate`）、省略号（`Ellipsis`）与 `BestFit`
  （在最小/最大字号间自适应缩小）。

## 交互控件

控件集包括 `Button`、`Toggle` / `ToggleGroup`、`Slider`、`Scrollbar`、`ScrollRect`（滚动
视图）、`InputField`、`Dropdown` 与 `EventTrigger`（指针/拖拽/滚轮/提交等事件转发）。

`InputField` 的内容类型（ContentType）既过滤提交文本，也选择移动端弹出的软键盘类型
（含密码/PIN 安全输入）；Android 与 HarmonyOS 播放器会把该选择映射到系统输入法并在焦点
切换时重启软键盘。`Dropdown` 依赖包模板里的禁用行模板与独立覆盖层根节点，请从
`GameObject/UI/Dropdown` 创建。

## 控件模板

编辑器在 `GameObject/UI/` 菜单下提供整套控件模板：Button、Canvas、Dropdown、
EventSystem、Image、InputField、Mask、Panel、RawImage、RaycastReceiver、RectMask2D、
SafeArea、ScrollView、Scrollbar、Slider、Text、Toggle、ToggleGroup。包自带默认精灵与默认
字体，GUID 跨重装保持稳定。

## 批量与诊断

相邻的同材质、同纹理、同裁剪状态的 Graphic 在提交时合并为持久网格页：单个叶子颜色变化
只重写那一页，不触发整树重建；静态帧跳过网格上传。`Window/Analysis/XGUI Diagnostics`
窗口只读展示覆盖/世界节点数、UI 批次、绘制调用、网格上传数与裁剪链计数，用于排查 UI
开销。

## 从旧场景迁移

- `Tools/XGUI/Scan Legacy UI`：只读扫描场景中已挂载的 UI 组件、可升级的兼容组件与缺失
  的序列化类型。
- `Tools/XGUI/Upgrade Legacy UI in Scene`：一步 Undo 内把可安全映射的组件（Image、Text、
  Button、Slider、Scrollbar、ScrollRect、InputField、RectMask、布局组）升级为包组件，
  保留序列化字段与组件间引用。
- `Dropdown` 刻意列为手动迁移：请在升级后按上文模板重建。
- 脚本/包热重载会清空静态注册表；`CanvasHotReload.Rebind` 会把仍然存活的 Canvas、
  EventSystem 与 Graphic 重新接入，无需等待 OnEnable。

## 与其他 UI 层的关系

需要文本化、可离线校验的界面工程流程时，在 XGUI 之上使用 [XUI（XML UI 层）](ui-xui.md)；
要载入 FairyGUI Editor 制作的界面工程，使用 [FairyGUI](ui-fairygui.md) 包——两者都以
XGUI 为渲染与交互底座。
