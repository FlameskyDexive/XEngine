# 编辑器总览

XEngine 编辑器（`XEngine.Editor`）是一个纯 C#/.NET 11 桌面应用：自绘 UI、可停靠的多窗口
（Dock）布局，与玩家端共享同一套运行时与六后端 RHI。本手册逐页介绍每个窗口；本页给出
整体结构与通用概念。

## 启动与启动器

不带项目参数运行 `XEngine.Editor.exe` 时，编辑器先打开**启动器窗口**：左侧是最近项目
列表（带收藏星标与搜索框），右侧是 New Project 表单，底部有一条轮播的技巧提示条。
选择或创建项目后进入主编辑器。命令行加 `--project <项目路径>` 可跳过启动器直接打开
项目；`File → Open Project` 随时可以返回启动器。

常用启动参数（完整清单见[安装与环境要求](../getting-started/installation.md)）：

| 参数 | 作用 |
|---|---|
| `--project <路径>` | 直接打开指定项目，跳过启动器 |
| `--play-on-load` | 项目就绪后自动进入 Play 模式 |
| `--restore-scene <路径>` | 打开项目时加载指定场景而非上次场景 |
| `--buildmode <路径>` / `--output <路径>` / `--platform <平台>` | 无界面构建 |
| `--refresh-assets` | 无界面刷新资产后退出（需配合 `--project`） |
| `--serve` | 在运行中的编辑器里开放 AI 工具通道（MCP），详见 [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md) |
| `--graphics=<后端>` | 指定图形后端（d3d12 / vulkan / opengl 等） |

## 默认布局与工作区

用 Standard 3D 模板新建项目后，模板会生成 Standard Render Pipeline 的管线/渲染器/Volume
配置，以及一个包含 **Main Camera**（相机 + 音频监听器）、**Directional Light**（方向光）与
**Global Volume**（全局 Volume）的示例场景。默认布局把常用窗口摆成经典多区工作台：
Scene、Game、Hierarchy、Inspector、Project、Console。

所有窗口都是可停靠面板：拖拽标签页可以重组布局、拖出成为浮动窗口，布局随项目保存
（`Edit → Save Layout` 手动保存）。同一窗口可以开多个实例，例如
`Window/General/New Game View` 会再开一个 Game 视图。

## 主菜单栏

| 菜单 | 内容 |
|---|---|
| **File** | New Scene（Ctrl+N）、Open Scene（Ctrl+O）、Save Scene（Ctrl+S）、Save Scene As（Ctrl+Shift+S）、Open Project、Build Project（Ctrl+Shift+B）、Exit |
| **Edit** | Undo/Redo（Ctrl+Z / Ctrl+Y）、剪贴板（Ctrl+X/C/V）、Duplicate（Ctrl+D）、Select All（Ctrl+A）、Play/Pause/Step（Ctrl+P / Ctrl+Shift+P / Ctrl+Alt+P）、Quick Search（Ctrl+K）、Project Settings、Save Layout、Preferences |
| **Assets** | Refresh、Create、Import Package、Reimport All 等 |
| **GameObject** | 创建各类对象（Empty Object、3D Object、Light、Effects、Audio、Camera、Volume、UI 等），与 Hierarchy 右键菜单同源 |
| **Component** | 按目录组织的组件目录，选中对象后从这里添加组件（与 Inspector 的 Add Component 同源） |
| **Tools** | 内置与功能包提供的工具入口 |
| **Window** | 全部窗口入口（见下表） |
| **Help** | 帮助与关于信息 |

## Window 菜单与窗口清单

| 子菜单 | 窗口 |
|---|---|
| **General** | Scene、Game、New Game View、Hierarchy、Inspector、Properties、Project、Console、Preferences、Project Settings |
| **Animation** | Animator、Animation、Timeline、GPU Animation Baker（后两者由动画相关包提供） |
| **Analysis** | Profiler、Rendering Debugger、Frame Debugger |
| **Effects** | Effect Graph |
| **Rendering** | Lighting、Shader Graph |
| **Package Management** | Package Manager |
| **Search** | Quick Search（也可按 Ctrl+K） |

## 快捷键体系

快捷键集中在**可重绑定**的快捷键管理器里：`Edit → Preferences → Shortcuts` 中可以查看
全部条目、修改绑定、检测冲突、一键恢复默认；覆盖值保存在编辑器设置文件中，跨会话生效。
默认值摘录：

| 快捷键 | 动作 |
|---|---|
| Ctrl+S / Ctrl+Shift+S | 保存场景 / 另存场景 |
| Ctrl+N / Ctrl+O | 新建 / 打开场景 |
| Ctrl+Z / Ctrl+Y | 撤销 / 重做 |
| Ctrl+P / Ctrl+Shift+P / Ctrl+Alt+P | 进入退出 Play / 暂停 / 单步一帧 |
| Ctrl+K | Quick Search 全局搜索 |
| W / E / R / T | 移动 / 旋转 / 缩放 / 万能（Universal）变换工具 |
| F / Shift+F | 聚焦选中对象 / 持续跟随 |
| Ctrl+D、Delete、F2 | 复制、删除、重命名 |
| Alt+P | 打开 Properties 窗口 |

Scene、Hierarchy、Project 各窗口还有自己的分组快捷键（如 Hierarchy 的 Ctrl+Shift+V
粘贴为子物体），完整列表见对应页面与 Preferences → Shortcuts。

## 资产与序列化

`Assets/` 下的源资产（场景、预制体、材质、网格、shadergraph、vfx 等）以人类可读的
Echo 文本存储，可直接 diff、也可被外部工具生成；导入结果缓存在 `Library/` 的二进制缓存
中，不要手工编辑该目录。项目结构与 .meta/GUID 详见
[项目结构](../getting-started/project-structure.md)。

## 各窗口分页导航

- [Scene 视图](scene-view.md) —— 3D 场景编辑：导航、选择、变换工具、Gizmo
- [Game 视图](game-view.md) —— 玩家画面预览、分辨率与设备模拟、Stats
- [Hierarchy 层级窗口](hierarchy.md) —— 场景对象树、创建与组织
- [Inspector 检视窗口](inspector.md) —— 组件与资产属性编辑
- [Project 资产浏览窗口](project-browser.md) —— Assets/Packages 资产管理
- [Console 控制台](console.md) —— 日志、过滤与堆栈
- [Preferences 与 Project Settings](preferences-and-settings.md) —— 编辑器偏好与项目配置
- [Lighting 光照窗口](lighting-window.md) —— 天空盒、雾、环境光、GI 与烘焙
- [Package Manager 包管理器](package-manager.md) —— 包浏览、安装与更新
- [Animator 窗口](animator-window.md) —— 动画状态机编辑
- [Timeline 窗口](timeline-window.md) —— 过场与编排时间线
- [Shader Graph 窗口](shader-graph-window.md) —— 可视化着色器编辑
- [Effect Graph 窗口](effect-graph-window.md) —— 可视化粒子特效图
