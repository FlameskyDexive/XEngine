# 示例与模板

XEngine 通过**项目模板**提供开箱即用的起点；示例内容则由各官方包自带的 `Samples~` 与公共
仓库主页的展示材料承载，主仓库本身不随附完整示例工程。

## Standard 3D 模板

新项目模板目前提供 *Standard 3D*：生成 Standard Render Pipeline 的默认配置——管线资产、
渲染器与 Volume 设置，以及一个可直接打开的示例场景，内含：

- **主相机**——标准透视相机，可直接预览画面；
- **方向光**——场景主光源；
- **全局 Volume**——挂接默认 `.volumeprofile` 的后处理入口。

模板产物与[第一个游戏](../getting-started/first-game.md)描述的工程结构一致：
`Assets/` 源资产、`ProjectSettings/`、`Packages/` 清单与可重建的 `Library/` 缓存。

## 从模板创建

三种途径，走的是同一条工程创建流程：

- **XHub**：Templates 页选择 *Standard 3D* → 填项目名与路径 → 创建（见
  [XHub 使用指南](../getting-started/xhub.md)）；
- **编辑器启动器**：直接运行 `XEngine.Editor.exe`（不带参数），在启动器窗口里
  New Project；
- **CLI**：`xengine-cli game-init --create-project --editor <XEngine.Editor.exe>`
  创建工程（见 [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)）。

## 包内示例

多数官方可选包自带 `Samples~` 示例目录，在 Package Manager 选中包后从其详情页的示例列表导入，
落到工程的 `Assets/` 对应目录下。例如：

| 包 | 样例 |
|---|---|
| Terrain | Starter Terrain（雕刻山丘 + 草 + 树 + 风区） |
| Effect Graph | Simple Loop / Simple Burst（GPU 粒子入门） |
| FairyGUI | Basics / Bag / Transition 等六个界面示例 |
| NodePlay | 行为树 / 状态机 / 对话树三张现成图 |
| XUI | Login Screen / Settings Flow / Pixel Button |
| Spine | 入门与进阶示例场景 |

包的完整清单见[包概览](../packages/index.md)。

## 示例画廊

公共仓库不随附大型示例工程；项目截图、特性演示与可用示例的链接见仓库 README：
<https://github.com/FlameskyDexive/XEngine#readme>。
