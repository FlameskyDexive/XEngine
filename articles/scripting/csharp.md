# C# 脚本与热重载

XEngine 的玩法脚本就是标准 C#/.NET 11 代码：继承 `MonoBehaviour`，挂到 GameObject
上，由引擎帧循环驱动（完整类型清单见 [API 参考 · XEngine.Runtime](xref:XEngine.Runtime)）。
没有"编译按钮"——脚本保存后编辑器自动编译并热重载，改动立即生效。

## 创建与编译

- 脚本放在 `Assets/` 下（约定 `Assets/Scripts/`），每个脚本有一个 `.meta` 伴随文件记录 GUID。
- 在 **Project** 窗口右键 → Create → C# Script 创建；双击用任意 IDE 编辑（编辑器生成
  可直接打开的 `.csproj`）。
- 保存后流程全自动：资产监视器发现变更 → 请求重编译（约 1 秒防抖）→ 后台编译 →
  热重载。编译期间显示编译进度卡，并暂时阻止进入 Play 模式。
- Play 模式期间不触发编译；若编译结果恰好在 Play 中完成，重载会推迟到退出 Play 之后，
  避免把运行中的场景写回磁盘。

AI 与自动化可以用 `xengine-cli` 的 `script-create` / `script-apply-edits` /
`script-delete` 做幂等脚本编辑——见 [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)。

## 编译单元与宏定义

默认情况下所有散落脚本编进默认游戏程序集；需要隔离编译时用**程序集定义**（`.asmdef`）
资产拆分，常用字段：

| 字段 | 作用 |
|---|---|
| `Name` | 输出程序集名，也是其他程序集引用它的名字 |
| `References` | 依赖的其他程序集定义 |
| `IncludePlatforms` / `ExcludePlatforms` | 程序集参与哪些平台的编译（互斥） |
| `AllowUnsafeCode` | 是否允许 `unsafe` |
| `AutoReferenced` | 散落脚本是否自动引用本程序集（默认 true） |
| `DefineConstraints` | 只有全部宏有定义时才编译本程序集 |
| `IsInterpreted` | 标记为热更新解释程序集——见 [IL Interpreter](ilinterpreter.md) |

游戏脚本程序集的宏定义**只有两个**：`XENGINE` 与随引擎版本变化的版本宏（用于同一份
代码做多引擎版本兼容）。编译目标是 .NET 11、C# 15、nullable 默认开启。

> **不要在游戏代码里写平台宏。** `#if XENGINE_WINDOWS`、`#if XENGINE_ANDROID`、
> `#if XENGINE_HARMONYOS`、`#if XENGINE_IOS`、`#if XENGINE_WEB` 在游戏脚本里都是
> **死代码**——玩家构建的游戏程序集只定义 `XENGINE` 与版本宏，这些分支永远不会被编译
> 进玩家。平台差异请用**运行时检查**（`Application.RuntimePlatform` 等，见
> [平台概览](../platforms/build-publish.md)），平台裁剪的需求用 `.asmdef` 的
> `IncludePlatforms` / `ExcludePlatforms` 在程序集层表达。

项目在 `Directory.Build.props` 里声明的 NuGet 包会随脚本一起还原，并拷贝到脚本程序集
输出目录，脚本代码可以直接 `using` 对应命名空间。

## 热重载

编译成功后编辑器执行一次完整重载：

1. 自动保存当前场景与编辑器状态；
2. 卸载旧脚本程序集（可收集 `AssemblyLoadContext`，配 GC 确认释放）；
3. 在新上下文中加载新程序集（`.pdb` 一并加载，堆栈可解析到源码行）；
4. 恢复场景、层级与选择。

场景里对象的状态经序列化保存并在重载后恢复；**类型静态字段与全局事件订阅不跨重载
保留**——旧程序集被整体卸载，重载后需要重新建立这些状态。热重载失败时编辑器自动
重启兜底（场景已自动保存，不会丢失）。

两个常见限制：

- **调试器附加时跳过热重载**：CLR 无法在调试会话中卸载可收集程序集。不调试启动
  （IDE 中 Ctrl+F5）即可获得完整热重载；调试期间的编译改动会在下次启动编辑器时生效。
- Play 模式中不执行重载（见上文）。

## MonoBehaviour 生命周期

从挂载到销毁，回调按以下顺序触发（完整清单见 [API 参考](xref:XEngine.Runtime)）：

| 回调 | 时机 |
|---|---|
| `OnAddedToScene` | GameObject 加入场景（先于 OnEnable，每次加入只触发一次） |
| `OnEnable` / `OnDisable` | 组件或其层级变为有效/无效（要求场景处于活动状态） |
| `Start` | 第一次 Update 前调用一次 |
| `FixedUpdate` | 固定时间步（物理） |
| `Update` / `LateUpdate` | 每帧 / 所有 Update 之后 |
| `OnRenderCollect` | 每相机收集渲染数据（编辑与运行模式都调用） |
| `OnTriggerEnter/Stay/Exit`、`OnCollisionEnter/Stay/Exit` | 物理触发与碰撞 |
| `OnGui` | 运行时 UI 绘制 |
| `DrawGizmos` / `DrawGizmosSelected` | 视图 Gizmo 绘制 |
| `OnRemovedFromScene` | 移出场景（在 OnDisable 之后） |
| `OnDispose` | 组件销毁 |

要点：

- 组件的 `Enabled` 与父级层级共同决定有效状态（`EnabledInHierarchy`）；禁用即注销
  帧更新注册，重新启用自动恢复。
- 标注 `[ExecuteAlways]` 的组件在编辑模式也会执行玩法回调，适合驱动编辑期预览；
  其余组件只在 Play/玩家模式下执行。
- 生命周期回调内抛出的异常会被引擎捕获并记录到 Console（含类型与对象名），不会中断
  整个帧循环。
- `GetComponent` 全家族（`GetComponents` / `GetComponentInParent` /
  `GetComponentsInChildren` 等）直接镜像在 `MonoBehaviour` 上，也可经
  `GameObject` 属性访问。

## 与 XTask 协作

每帧回调适合短小、非阻塞的逻辑；等待、时序与跨帧流程请用引擎的零分配协程库
[XTask](xtask.md)（`async XTask`）。注意：**热路径回调（Update/FixedUpdate）内禁止
`await`**，脚本编译附带的脚本安全分析器会在 IDE 里直接提示这类问题。
