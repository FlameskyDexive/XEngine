# Game 视图

Game 视图显示玩家实际看到的画面——由场景中的相机渲染的输出。菜单入口：
`Window/General/Game`；`Window/General/New Game View` 可以再开一个实例，
多个 Game 视图可以并排对比不同分辨率或不同 Display。

## Play 模式

- **Ctrl+P** 进入 / 退出 Play 模式（`Edit` 菜单中有同名条目）；Play 模式下的场景改动
  不会写回磁盘，退出后恢复编辑状态。
- **Ctrl+Shift+P** 暂停 / 继续，**Ctrl+Alt+P** 单步执行一帧。
- 工具条右侧的 **On Play** 菜单（Play Focused / Play Unfocused）决定进入 Play 时是否
  自动把焦点切到该 Game 视图；开启"Play Focused"时，其他编辑器快捷键在 Game 视图
  持有焦点期间会被抑制，避免与游戏内按键冲突。
- 当游戏把光标锁住时，按 **Esc** 释放。

## 工具条

| 控件 | 说明 |
|---|---|
| **View Mode** | 在 Game（原始画面）与 Simulator（设备模拟）之间切换 |
| **Display** | 选择渲染哪一个 Display 的相机（最多 8 个 Display，对应相机组件上的 Display 设置） |
| **Resolution / Aspect** | 新建或重置 Game 视图时默认使用 1920×1080（Full HD）。可切换到自由宽高比或其他分辨率，已有布局保留所选分辨率 |
| **Scale** | 缩放滑杆 + 数值读出（如 1.5x）：在"适配面板"基础上放大或缩小画面 |
| **Stats** | 打开渲染统计叠加层（见下节） |
| **Gizmos** | 在游戏画面上叠加绘制 Gizmo |
| 静音按钮 | 播放期间静音音频 |
| **Frame Debugger** | 快捷打开 Frame Debugger 分析当前画面（打开时显示状态文字） |

## Stats 统计面板

Stats 是右上角的**分组折叠面板**，数据来自最近一帧游戏渲染（暂停时保持最后一帧）：

- **Hardware**：预览分辨率、图形设备信息；
- **Scene**：可见对象收集/剔除/实际绘制数量、LOD 隐藏数等场景统计；
- **Draws**：Draw Call、实例化调用、Batch、三角形与顶点数、静态/动态合批分组数；
- **Memory**：网格顶点上传字节等内存指标；
- **XEngine**：引擎内部计数。

各分组默认展开状态可记忆；面板底部有 **Profiler** 按钮直达 Profiler 窗口
（`Window/Analysis/Profiler`）做逐帧 CPU 分析。

## 设备模拟器（Simulator）

View Mode 切到 **Simulator** 后，画面被装进一个设备外壳：

- 内置常见机型预设（如 iPhone 15 Pro、iPhone SE、Pixel 8、Galaxy S23、iPad Pro 11、
  iPad mini 等，标注了各自的分辨率）；
- **Rotate** 一键横竖屏旋转；
- **Safe Area** 叠加层显示刘海/圆角的安全区参考线。

## 编辑模式下的行为

- **Warn if No Cameras Rendering**：场景中没有可渲染相机时给出提示文字与警告。
- **Clear Every Frame in Edit Mode**：编辑模式下每帧清屏重绘，保证 Game 视图不残留
  上一帧画面；关闭后编辑态画面会被保留（配合外部工具截图时有用）。

## 画面捕获

在图形编辑器中，`xengine screenshot` 和 MCP 工具 `runtime_screenshot` 从 Game 视图取帧。Frame Debugger 也会借用该视图的渲染目标做逐事件回放预览。

在无头编辑器中，这两个命令按需渲染一帧，无需打开 Game 视图。OpenGL 需要窗口，无法用于[无头截图](../getting-started/cli-and-mcp.md#无头截图)。

## 相关页面

- 相机组件与多 Display：[场景与 GameObject](../guide/scene-gameobject.md)
- Stats 数值与渲染管线的对应关系（合批、剔除、LOD）：[Standard Render Pipeline](../guide/rendering-pipeline.md)
- 后处理在 Game 视图中的生效条件（相机上的 Render Post Processing 等）：
  [后处理与 Volume](../guide/postprocessing.md)
- 逐事件的 GPU 绘制分析用 Frame Debugger，逐帧 CPU 分析用 Profiler：
  见[编辑器总览](overview.md)的 Window/Analysis 分组
