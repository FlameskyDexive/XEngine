# NodePlay 行为图

NodePlay 是官方可选包 `com.xengine.nodeplay`：一套可视化行为图——**反应式行为树**、
**层次状态机**与**多角色对话树**——共享同一个节点图核心（黑板、任务、子图嵌套、
运行时调试可视化）。图资产（`.nodeplay`）是 Echo 文本，可直接 diff 与文本编辑
（命名空间 `XEngine.NodePlay`，完整类型清单见
[包文档 · NodePlay](../packages/gameplay-tools.md)）。

## 安装与上手

1. Package Manager → NodePlay → Install（或在 `Packages/manifest.json` 加入
   `com.xengine.nodeplay`）。
2. **Assets → Create → NodePlay →** Behaviour Tree / State Machine / Dialogue Tree
   创建 `.nodeplay` 资产。
3. 双击资产打开图编辑器：工具栏 **+ Node**（分类/收藏/首选浏览器）、**Wizard**
   （脚手架新任务）、**Live** 开关（运行中 Runner 的节点状态四色回染）。
4. 给场景物体挂 `NPRunner`（行为树用 `NPBehaviourTreeOwner`），调用 `StartBehaviour()`
   启动图。

包内自带示例图（响应式追逐的行为树、门的状态机、多角色对话），可通过 Package Manager
的内置示例导入到工程 `Assets/` 下直接打开学习。

## 三种图

| 模块 | 资产/基类 | 亮点 |
|---|---|---|
| 行为树 | `NPBehaviourTreeAsset`（BT 节点族） | 动态反应式重扫、Parallel 策略、效用优先的 PrioritySelector、条件门/中断/守卫/过滤/迭代等装饰器、SubTree 嵌套 |
| 状态机 | `NPFSMAsset`（FSM 节点族） | 三种转移调用模式（含 Stacked 压栈恢复）、AnyState、OnEnter/Update/Exit 伪状态、并发子图、嵌套 FSM/BT/对话 |
| 对话树 | `NPDialogueAsset`（DT 节点族） | 请求事件解耦任意 UI（无 UI 时 AutoPump 自动推进）、黑板插值 `[var]`、SELF 演员、SubDialogue |

## 黑板与参数

- **三层作用域**：图局部 → GameObject Runner → 全局黑板；用 `Scope/var` 斜杠语法引用。
- **参数三态**：内联值、绑定黑板变量、动态自建（`NPParameter`）。
- **场景数据绑定**：`Type.Member` 形式把节点参数双向绑定到场景组件的字段/属性；
  内置类型转换表，可注册扩展。
- 变量重命名会**级联更新**全部参数绑定，重命名不会断线。

## 扩展任务

内置约 40 枚任务节点，覆盖 Transform / GameObject / Blackboard / Time / Math /
Debug / Flow 七类。自定义任务用 **Task Wizard** 一键脚手架到 `Assets/Scripts/NodePlay/`，
编译后即出现在节点浏览器；常用类型可在 Project Settings 的 NodePlay 页钉选置顶。

## 运行与调试

- `NPRunner` 驱动图的求值；开启编辑器 **Live** 后，运行中的节点状态以四种颜色
  回染到图上，无需打断即可看到执行路径。
- 图事件通过 `NPEvents` 与图内控制台（`NPGraphConsole`）输出，便于在 Play 模式
  排查任务失败与黑板取值。
- 图是纯文本：让 AI agent 用 `xengine-cli` 的 `nodeplay_graph_inspect / _patch /
  _compile` 离线检视与修改（带漂移守卫与操作日志，compile 为纯校验、不落盘），
  或在 `--serve` 实时模式下直接打开编辑器窗口——见
  [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)。

## 何时用行为图 vs C# 脚本

行为图适合"会频繁被策划调整"的决策与流程逻辑（AI、关卡事件、对话流程），C# 脚本
（见 [C# 脚本与热重载](csharp.md)）适合性能敏感与算法性逻辑。两者可以混用：节点任务
本质是普通 `MonoBehaviour` 工程代码，黑板可以绑定到任意场景组件。

## 依赖与平台

NodePlay 是纯运行时包，不依赖可选的原生库；支持桌面与移动玩家目标。图资产随
AssetBundle 打包规则正常收集（见 [AssetBundle 与打包收集](../guide/assetbundles.md)），
黑板绑定的场景组件按普通组件序列化。
