# 用 xengine 创建工程和连接编辑器

在仓库根目录用 .NET 11 构建。安装版可直接用随附的 tools/xengine。运行时无需 XHub、Node 或 Python。

### 安装版免源码配置 PATH（推荐）

仅安装了编辑器（无引擎源码）的开发者可通过以下任一方式将 `xengine` / `xengine-cli` 注册到用户 `PATH`（Windows 写入 `%LOCALAPPDATA%\XEngine\bin`，macOS/Linux 写入 `~/.local/bin`，多版本切换只需更新 `cli-target.json`）：

- 编辑器顶部菜单：`AI/MCP -> Install CLI to PATH`
- XHub 安装列表：点击对应引擎版本的 `Install CLI`
- 终端命令：`<install>/tools/xengine cli install`（检查状态用 `xengine cli status`，卸载用 `xengine cli uninstall`）

### 按需启用游戏开发工作流包（Workflow Packs）

```sh
xengine harness pack list
xengine harness pack enable unity-migration
xengine workflow-list
xengine harness pack disable unity-migration
```

```sh
dotnet build Tools/XEngine.Ai.Host
dotnet build XEngine.Editor
export PATH="$PWD/Tools/XEngine.Ai.Host/bin/Debug/net11.0:$PATH"
xengine --help
```

## 在终端中使用

在工程根目录或任意子目录执行即可。没有显式路径时，CLI 先读取 `XENGINE_PROJECT_ROOT`，未设置则从当前目录向上寻找最近的工程。不会从其他目录挑选正在运行的编辑器。旧命令 `xengine-cli` 和 `--project`、`-p` 继续可用，也支持 `--project-path`。

```sh
xengine open
xengine status
xengine scene-list
xengine command
xengine command runtime_state
xengine play
xengine command runtime_stats
xengine screenshot
xengine logs
xengine stop
xengine close
```

### 无头编辑

在工程目录运行以下命令。首次打开会编译脚本并导入资源，不创建窗口、图形设备或音频设备。

```sh
xengine open --headless
xengine status
xengine scene new
xengine object create Lamp
xengine component add Lamp DirectionalLight Intensity=2.5
xengine prefab create Lamp Prefabs/Lamp.prefab
xengine scene save-as Scenes/Lights.scene
xengine prefab open Prefabs/Lamp.prefab
xengine object create Bulb --parent Lamp
xengine prefab save
xengine prefab close
xengine scene save
xengine play
xengine screenshot
xengine stop
xengine close
```

`xengine status` 中的 `isHeadless` 应为 `true`。同一工程后续命令会连接已有进程。
脚本修改后用 `xengine restart` 重启，仍保持无头模式。退出终端后进程仍驻留，用 `xengine close` 关闭。未保存的修改会阻止关闭。
如需切换到图形编辑器，先保存并关闭，再执行 `xengine open`。面板截图仍需图形编辑器。
新工程可用 `xengine create MoonDemo --open --headless`。MCP 客户端可用 `xengine serve --headless`。

`xengine play` 运行当前场景，包含尚未保存的修改。进入 Play 前请先关闭 Prefab。`xengine stop` 会恢复运行前的场景和未保存状态，运行期间的改动不会写入场景文件。

#### 无头截图

**OpenGL 不支持无头截图。** XEngine 的 OpenGL 后端需要窗口，因此 `xengine open --headless --graphics opengl` 会在启动前返回 `invalid_arguments`。启动新会话时，省略 `--graphics` 或指定 `--graphics auto` 即可使用平台默认后端。

| 平台 | 默认截图后端 | 其他可选后端 |
|---|---|---|
| Windows | Vulkan（`vulkan`） | Direct3D 11（`d3d11`）、Direct3D 12（`d3d12`） |
| macOS | Metal（`metal`） | 通过 MoltenVK 使用 Vulkan（`vulkan`） |
| Linux | Vulkan（`vulkan`） | 无 |

在 Windows 上，可以从工程目录用 Direct3D 11 打开工程并截图。

```sh
xengine open --headless --graphics d3d11
xengine screenshot
```

工程已打开时，先保存改动，再用 `xengine restart --headless --graphics vulkan` 切换到 Vulkan。直接执行 `xengine restart` 会保留当前无头会话的后端。

`xengine screenshot` 和 MCP 工具 `runtime_screenshot` 在编辑和 Play 模式下都能截图，Play 模式下还会合成游戏 UI。两者都返回 1920×1080 的 PNG 路径，文件保存在工程的 `.xengine/screenshots/`。如果提示 `No active camera for Display 1`，请启用一台输出到显示器 1 且未设置目标纹理的相机。

首次截图时才会创建图形设备，可能需要编译着色器。编辑器会复用该设备直到工程关闭，仅在请求截图时渲染。用 `xengine status` 查看所选的 `captureBackend`，截图后用 `xengine command runtime_state` 核对实际的 `graphicsDevice`。若所选后端不可用，截图会报错，不会自动切换后端。

### 指定工程和编辑器

从工程外可以直接传目录或工程文件。macOS 图形模式默认使用 Metal。使用非标准安装位置时传 `--engine-root DIR` 或 `--editor EXE`。

```sh
P="$PWD/MoonDemo"
xengine create "$P" --dry-run
xengine create "$P" --idempotency-key moon-create-1 --intent "创建空白测试工程"
xengine info "$P"
xengine projects list "$PWD"
xengine open "$P" --wait ready --timeout 120
xengine open "$P/MoonDemo.xengine" --focus
cd "$P"
xengine attach
xengine wait --state ready
xengine tool describe runtime_state
printf '{}' | xengine command runtime_state --args-file -
xengine close --if-dirty fail
```

- 首次创建也可加 `--open --graphics metal --wait ready`。结果分为 creation 和 open。打开超时后保留工程，执行返回的 nextStep 或用同一 key 和原参数重试。可调整超时秒数。标准创建不会调用游戏流水线。
- `--wait started` 等到 IPC 握手完成。ready 还会检查初始场景、导入和编译状态以及主线程响应。首次编译可能需要更长时间。用 `xengine status` 查看 lastError 和 logPath。编译失败时修复脚本并保存，再执行 xengine wait。
- `xengine restart --graphics metal` 显式切换后端。关闭和重启默认拒绝未保存修改。`--if-dirty save` 只在编辑器确认场景保存成功后退出。预制体编辑和精灵的待保存修改须先在编辑器中处理。
- 如果已有编辑器占用工程且没有 IPC，可从顶部 AI/MCP 菜单为本次会话启用监听，或先保存并正常退出，再用 xengine open 打开。不要删除 Temp/EditorProject.lock。Temp/EditorInstance.json 只用于本机发现，无需提交。失联后收到 OUTCOME_UNKNOWN 时先查编辑器现场、Logs/EditorTools.ndjson 和写入日志，再决定是否重试。
- 新命令在 stdout 输出单个 JSON。退出码 0 表示成功，1 表示失败，130 表示取消。旧命令保留原有结果格式，请同时检查 succeeded 和各项验收结果。

## MCP 和迁移

```sh
xengine harness upgrade --dry-run
xengine harness upgrade
xengine doctor
xengine health
xengine capabilities
xengine serve --project "$P" --editor-mode auto --graphics metal
```

最后一条命令使用 stdio，由 MCP 客户端启动。仅在信任工程代码时启用。auto 在客户端初始化后尝试打开一次，attach 只连接已有实例，off 只提供离线工具。省略模式时沿用 off。客户端退出保留窗口，主动关闭编辑器后需要显式 project_open 或新 auto 会话。客户端可订阅 notifications/tools/list_changed，也可使用常驻的 editor_status、editor_wait、project_open、project_close、tool_list 和 tool_call。实时工具取自正在运行的编辑器，缺少可选包时检查 capabilities 的 registered 和 callable。IPC 默认禁用 runtime_eval，需显式启动编辑器并传入 --ipc --allow-eval 才会开放。

迁移前退出旧代理持有的编辑器并停用旧启动项，保留原有脚本。预览会列出受管理的命令及参数，旧版默认双服务会合并到 xengine。遇到自定义启动命令会报告冲突，需手动合并。实际替换 .mcp.json 时会保留带时间戳的备份，路径见 result.warnings。回退时先退出新会话和窗口，将该备份复制回 .mcp.json。如果升级前没有 .xengine/ipc.enabled，可将它移至工程外以关闭手动打开时的监听，再恢复旧启动项。移动工程后可再次预览并修复路径。

引擎不创建或更新 Codex 配置、用户级配置和信任记录。.mcp.json 面向支持该格式的客户端。桌面端是否加载服务须在该客户端中核对，doctor 只能确认本地配置和 IPC。

## 验证

回到 XEngine 仓库根目录执行以下自动回归。测试需要 Node 20+ 和可用的桌面会话。它创建独立临时目录，结束时打印 evidence.json 的路径，保留项目、日志和截图。去掉 --reload 可跳过脚本编译测试。

```sh
node Tools/XEngine.Ai.Host/tools/editor_smoke.mjs "$(command -v xengine)" --reload
```

以下是独立的桌面游戏流水线测试。仅在一次性工程执行，game-init 和 game-assemble 会写入玩法及验收数据。将 PLAYER 指向桌面构建输出中的实际可执行文件。

```sh
P="$PWD/Probe"
xengine create "$P"
xengine game-init --project "$P" --brief "Automated test of desktop build" --dimension 2d --name TestProbe
xengine game-assemble --project "$P"
xengine build --project "$P" --output "$PWD/TestBuild" --platform desktop
xengine run-headless --project "$P" --player "$PLAYER" --max-frames 20
xengine game-verify --project "$P" --player "$PLAYER" --evidence .xengine/evidence/validation
xengine game-package --project "$P" --output "$PWD/Probe.zip" --evidence .xengine/evidence/validation
unzip -t Probe.zip
```

本机覆盖 macOS Apple Silicon 开发布局、Metal 窗口、两个独立 stdio 客户端、并发启动、热重载和编译失败恢复。未在 Windows、Linux、发行安装包或 ChatGPT 桌面客户端中完成验收。动态注册测试使用工程 Editor 脚本，未安装或卸载第三方包。
