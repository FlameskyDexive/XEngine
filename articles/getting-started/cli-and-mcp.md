# xengine 与 MCP

**无需手动输入命令。** [复制 AI 创作和测试提示词](ai-first-game.md)，让 AI 帮你打开工程、制作游戏并试玩。

用 `xengine` 创建、打开和操作工程。旧脚本可以继续调用 `xengine-cli`。编辑器和 CLI 都支持独立启动。

下文用 `xengine` 简写工具路径。完整编辑器的 `tools` 目录已包含这个程序。如果系统找不到命令，请用程序的完整路径替换 `xengine`，Windows 下文件名为 `xengine.exe`。macOS 的 `tools` 与 `XEngine.app` 在同一目录。

## 快速开始

```bash
xengine create MoonDemo --open
cd MoonDemo
xengine status
xengine scene-list
xengine command runtime_state
xengine play
xengine screenshot
xengine stop
xengine close
```

在已有工程根目录或子目录运行 `xengine open` 即可打开或复用编辑器。工程外可以用 `xengine open ./MoonDemo` 或 `xengine open ./MoonDemo/MoonDemo.xengine`。通用命令可用 `-p`、`--project` 或 `--project-path` 指定目标。省略路径时优先采用环境变量 `XENGINE_PROJECT_ROOT`，再向上查找最近的工程。

`xengine command` 列出可用工具，`xengine tool describe 名称` 查看参数，`xengine command 名称` 调用工具。查询编译和导入状态用 `xengine status`。有未保存修改时，关闭和重启会保留现场。

## MCP 连接

| 启动方式 | 行为 |
|---|---|
| `xengine serve --editor-mode auto` | 客户端连接时启动或复用编辑器 |
| `xengine serve --editor-mode attach` | 仅连接已有编辑器 |
| `xengine serve` | 离线文件工具 |
| `xengine serve --headless --project ./MoonDemo` | 通过标准输入输出连接无窗口编辑器，直接编辑工程中的场景和 Prefab |

旧版 `XEngine.Editor --serve` 继续支持 stdio。旧代理占用工程时，请先保存并正常退出，再运行 `xengine open`。不要删除工程锁。

## 无头编辑器

先保存并关闭占用同一工程的图形编辑器，然后从工程的上一级目录运行以下命令。新工程也可直接用 `xengine create MoonDemo --open --headless`。

```bash
xengine open ./MoonDemo --headless
cd MoonDemo
xengine status
xengine scene new
xengine object create Lamp
xengine component add Lamp DirectionalLight Intensity=2.5
xengine prefab create Lamp Prefabs/Lamp.prefab
xengine scene save-as Scenes/Lights.scene
xengine play
xengine screenshot
xengine stop
xengine close
```

`xengine status` 返回 `isHeadless: true` 表示已进入无头模式。首次打开会编译脚本、导入资源并恢复上次的场景。后续命令复用同一进程，编辑模式下空闲时进程休眠。用 `xengine close` 释放工程锁，未保存的修改会阻止关闭。

创建 Prefab 会把原对象变成实例，需要保存场景。要编辑已有 Prefab，先保存场景，执行 `xengine prefab open Prefabs/Lamp.prefab`，编辑后依次执行 `xengine prefab save`、`xengine prefab close` 和 `xengine scene save`。

外部资源变化后执行 `xengine editor refresh`。脚本更改后执行 `xengine restart`，重启会保留无头模式。此模式不创建窗口或音频设备。面板工具仍需图形编辑器。要运行已构建的游戏逻辑，可使用 `xengine run-headless`。

`xengine play` 运行当前场景，包含尚未保存的修改。进入 Play 前请先关闭 Prefab。`xengine stop` 会恢复运行前的场景和未保存状态，运行期间的改动不会写入场景文件。

在编辑或 Play 时执行 `xengine screenshot`，可截取显示器 1 的游戏相机画面。Play 时还会合成游戏 UI。命令返回 1920×1080 的 PNG 路径，文件保存在工程的 `.xengine/screenshots/`。首次截图时才创建图形设备，可能需要编译着色器。设备会复用到工程关闭，仅请求截图时渲染。

- Windows 默认使用 Vulkan。执行 `xengine open --headless --graphics d3d11` 选择 Direct3D 11，也可用 `--graphics d3d12` 选择 Direct3D 12。
- macOS 默认使用 Metal。执行 `xengine open --headless --graphics vulkan` 可通过 MoltenVK 使用 Vulkan。

切换已打开工程的后端前，请先保存改动，再运行 `xengine restart --headless --graphics vulkan` 等命令。直接执行 `xengine restart` 会保留所选后端。`xengine status` 的 `captureBackend` 显示当前选择，截图后用 `xengine command runtime_state` 的 `graphicsDevice` 核对实际设备。若指定的后端不可用，截图会报错。

## 版本（edition）

同一个二进制服务两类受众，按工程布局自动判定，也可 `--edition` 显式指定：

- **user（游戏工程版）**：注册游戏开发工具（场景、资产、构建、包管理等）。
- **engine-dev（引擎开发版）**：在引擎仓库内额外注册 `code_symbols`、`run_tests` 等引擎源码
  工具。

用 `xengine_capabilities` 查询当前连接的完整工具清单（分组、风险级别、dryRun 支持）。

## 游戏开发常用命令

```bash
xengine doctor
xengine command runtime_logs '{}'
xengine asset-search
xengine build --output ./Builds
xengine run-headless --player "$PLAYER"
```

完整的命令面见引擎仓库 `cli/skills/README.md` 的工具总表。

## Agent 脚手架（harness）

创建游戏工程时会自动种入 agent 脚手架；已有工程可用
`xengine harness upgrade --dry-run` 管理：

- `.mcp.json` —— 注册统一的 `xengine` 服务；
- `AGENTS.md` —— 工程级 agent 指南（Echo 资产格式、操作日志、AssetBundle 收集规则等）；
- `.xengine/harness/skills/` —— 与工程匹配的创作技能文档；
- `.xengine/harness.json` —— 版本与来源记录。

## 工作原则

- **先读后写**：先用 inspect 类工具看清结构再修改。
- **dryRun 预演**：写操作支持 `dryRun`（配合 `--intent` 说明意图），确认 delta 再落盘。
- **过程留痕**：每次编辑都记入工程的操作日志（作者/意图/delta），可追溯、可回放。
