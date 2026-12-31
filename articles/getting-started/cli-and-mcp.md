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
| `XEngine.Editor --headless --serve --project ./MoonDemo` | 通过标准输入输出连接无窗口编辑器，直接编辑工程中的场景和 Prefab |

旧版 `XEngine.Editor --serve` 继续支持 stdio。旧代理占用工程时，请先保存并正常退出，再运行 `xengine open`。不要删除工程锁。

## 无头编辑器

先关闭占用同一工程的编辑器。将 MCP 客户端的命令设为编辑器可执行文件的路径，参数依次为
`--headless`、`--serve`、`--project` 和工程目录或 `.xengine` 文件的绝对路径。
编辑器会独占工程，编译脚本、导入资源并恢复上次的场景。没有可恢复的场景时会创建默认场景。
省略 `--serve` 可以单次验证启动，程序将输出一行 JSON 后退出。

1. 调用 `runtime_state` 检查 `isHeadless`。用 `runtime_scene_file` 的 `open` 或 `new` 选择场景。
2. 用 `runtime_object_create` 创建对象，`runtime_component_add` 和 `runtime_component_set` 编辑组件。用 `runtime_undo` 撤销场景操作。
3. 用 `runtime_prefab_file` 的 `create` 将 `target` 对象保存为新的 `path`，如 `Prefabs/Lamp.prefab`。原对象会变成实例，需另存场景。编辑已有 Prefab 时先保存场景，再依次使用 `open`、编辑工具、`save` 和 `close`。
4. 用 `runtime_scene_file` 的 `save_as` 或 `save` 保存场景。关闭标准输入会退出并释放工程锁，**未保存的修改会丢失**。

无头编辑器空闲时休眠，日志写入标准错误和工程的 `Logs/Editor.log`。外部资源变化后调用 `runtime_refresh`，脚本更改需重启会话。
此模式不启动窗口、图形设备或音频。Play 模式、截图和面板工具需要图形编辑器。要运行已构建的游戏逻辑，可使用 `xengine run-headless`。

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
