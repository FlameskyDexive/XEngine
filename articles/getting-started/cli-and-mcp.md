# xengine-cli 与 MCP

`xengine-cli` 是引擎自带的 AI 工具层：同一个二进制既提供**一次性命令**，也以
**MCP over stdio** 方式向 AI agent 暴露整套类型化工具面。人可以直接敲命令，agent 可以通过
MCP 调用同样的能力。

## 两种连接模式

| 模式 | 启动方式 | 适用场景 |
|---|---|---|
| **离线 Host** | `xengine-cli serve` | 无需引擎运行：直接读写 `.scene`/`.meta`/日志/代码文件 |
| **编辑器内服务** | `XEngine.Editor --serve` | 驱动**运行中**的编辑器：运行时状态、日志、Play 模式、实时场景 |

两种模式暴露的工具面不同：离线 Host 擅长资产与场景的结构化编辑；`--serve` 额外开放
`runtime_state` / `runtime_logs` / `runtime_playmode` / `runtime_live_scene` 等运行时工具。

## 版本（edition）

同一个二进制服务两类受众，按工程布局自动判定，也可 `--edition` 显式指定：

- **user（游戏工程版）**：注册游戏开发工具（场景、资产、构建、包管理等）。
- **engine-dev（引擎开发版）**：在引擎仓库内额外注册 `code_symbols`、`run_tests` 等引擎源码
  工具。

用 `xengine_capabilities` 查询当前连接的完整工具清单（分组、风险级别、dryRun 支持）。

## 游戏开发常用命令

```bash
xengine-cli doctor                  # 环境自检
xengine-cli game-init --create-project --editor <XEngine.Editor.exe>   # 创建项目
xengine-cli scene-list --project <p>            # 场景与层级
xengine-cli scene-object-create --project <p> … # 创建/修改对象
xengine-cli asset-search --project <p> …        # 资产检索
xengine-cli build --project <p>                 # 无头构建
xengine-cli run-headless --project <p>          # 运行构建产物
xengine-cli package-search / package-install    # 包管理
```

完整的命令面见引擎仓库 `cli/skills/README.md` 的工具总表。

## Agent 脚手架（harness）

创建游戏工程时会自动种入 agent 脚手架；已有工程可用
`xengine-cli harness-install / harness-status / harness-upgrade` 管理：

- `.mcp.json` —— 离线 Host（及可选的实时 `xengine-live` 服务）的 MCP 接线；
- `AGENTS.md` —— 工程级 agent 指南（Echo 资产格式、操作日志、AssetBundle 收集规则等）；
- `.xengine/harness/skills/` —— 与工程匹配的创作技能文档；
- `.xengine/harness.json` —— 版本与来源记录。

## 工作原则

- **先读后写**：先用 inspect 类工具看清结构再修改。
- **dryRun 预演**：写操作支持 `dryRun`（配合 `--intent` 说明意图），确认 delta 再落盘。
- **过程留痕**：每次编辑都记入工程的操作日志（作者/意图/delta），可追溯、可回放。
