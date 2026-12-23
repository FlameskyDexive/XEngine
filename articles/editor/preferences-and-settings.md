# Preferences 与 Project Settings

两个设置窗口分工明确：**Preferences** 保存"这台机器上的编辑器"偏好（跨项目生效），
**Project Settings** 保存"这个项目"的配置（随项目走，并按需导出到构建）。
入口：`Window/General/Preferences` 与 `Window/General/Project Settings`
（Edit 菜单里也有同名条目）。

## Preferences

左侧分类导航 + 顶部搜索框（按设置名过滤，直接命中条目所在分类）：

| 分类 | 内容 |
|---|---|
| **General** | 主题、字体模式、界面语言、UI 缩放、默认项目路径、自动保存、获得焦点时重导入、按需渲染（on-demand rendering）、缩略图尺寸、Hierarchy 窗口行为与图标模式等 |
| **Colors** | 编辑器配色：调色板与语义色板（Semantic Tokens） |
| **External Tools** | External Script Editor（自动探测或指定 IDE 及其启动参数）、Graphics Backend（自动或指定后端） |
| **GI Cache** | 全局光照缓存的大小与清理 |
| **Diagnostics** | 编辑器诊断开关与增量 UI 缓存（Incremental UI Caching） |
| **Shortcuts** | 全部快捷键的查看、重绑定、冲突检测与 Reset All |

### 快捷键重绑定

Shortcuts 页按类别列出所有条目（Global / Scene / Hierarchy / Project / Graph Editor /
Game View 等）：点击绑定进入重绑定状态，设置主键与 Ctrl/Shift/Alt 修饰符；冲突时
会列出受影响的条目。覆盖值持久化在编辑器设置文件中，Reset All 恢复全部默认值。

### 维护

General 分类提供维护操作（清除各类编辑器缓存）；GI 缓存的大小上限与清空在
GI Cache 分类中。

## Project Settings

左侧按注册顺序列出全部设置页，顶部同样有搜索；修改即时生效并走统一 Undo。
带"导出到构建"标记的设置页会随玩家构建一起导出。

| 设置页 | 内容 |
|---|---|
| **General** | 项目名称、公司信息等基础设置 |
| **Editor** | 本项目在编辑器中的表现（配色等） |
| **Player** | 玩家窗口默认行为：默认屏幕朝向与四个方向的自动旋转、Keep Screen On、目标帧率（Target Frame Rate） |
| **Tags & Layers** | 标签（Tags）与层级（Layers）定义；Hierarchy 右键 Tag/Layer 子菜单会跳到这里 |
| **Packages** | 包清单相关的项目侧配置 |
| **Physics** | 物理（2D/3D）全局参数 |
| **Time** | Fixed Timestep（FixedUpdate 步长）、Max Fixed Iterations、默认 Time Scale |
| **Audio** | 音频输出与混音全局参数 |
| **Assets** | 资产管线全局行为 |
| **Quality** | 质量等级与各等级的管线/阴影/抗锯齿等配置 |
| **Graphics** | 渲染管线资产（Scriptable Render Pipeline 资产）指派等图形设置 |
| **Build** | 构建目标与输出配置 |
| **AssetBundles** | AssetBundle 收集器配置 |

功能包可以注册自己的设置页（会出现在同一列表中）。
Graphics 页的管线指派与 [Standard Render Pipeline](../guide/rendering-pipeline.md)
配套使用；Quality 与 Build 页分别衔接质量档位和构建流程
（见[构建与发布流程](../platforms/build-publish.md)）。

## 两者的持久化

- Preferences 存在**编辑器全局**设置文件中（用户目录），换项目不丢失；
- Project Settings 存在**项目内**（.xengine 工程与设置资产），随项目一起提交与分发。

## 相关页面

- Quality/图形配置背后的管线：[Standard Render Pipeline](../guide/rendering-pipeline.md)
- Tags/Layers 在物理与导航中的用法：[物理系统](../guide/physics.md)、[导航系统](../guide/navigation.md)
- 快捷键默认值总表：[编辑器总览](overview.md)
