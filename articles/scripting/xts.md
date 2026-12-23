# XTS：TypeScript 脚本

XTS 是官方可选包 `com.xengine.xts`：用 TypeScript 编写玩法，由编辑器工具链完成类型
检查与打包，运行在 QuickJS 之上（命名空间 `XEngine.XTS`，完整类型清单见
[包文档 · XTS](../packages/scripting-platform.md)）。内容更新只下发**签名的 JavaScript 与
资产**——原生库与 AOT 玩家二进制永远不会被内容更新替换，热更新面与执行环境是
版本锁定的。

它适合：把玩法逻辑交给 TS 技术栈团队、以纯内容形式做运营期热更新、或在不重发玩家
包的前提下迭代活动逻辑。需要 C# 热更新的场景见 [IL Interpreter](ilinterpreter.md)。

## 安装

包随编辑器分发但**默认不安装**。在项目的 `Packages/manifest.json` 加入
`"com.xengine.xts": "0.1.3"`，或在 Package Manager 中安装；移除条目即卸载，不残留
QuickJS 代码、原生库或工具链。

## 核心概念

| 概念 | 说明 |
|---|---|
| **脚本环境**（`XtsRuntime`） | 一个隔离的 QuickJS 运行时，带独立的堆上限与执行期限；所有调用都发生在创建线程（引擎主线程） |
| **模块** | 按名称注册的 ES 模块，导入只在环境内解析；没有默认全局桥、没有 CLR 反射 |
| **宿主回调** | 构建期静态注册、可从 TS 调用的 C# 函数；缺失的绑定在**激活时**报错，没有反射兜底 |
| **原生清单** | `Native/native-manifest.json` 记录每平台的原生库、ABI、SHA256 与构建标识；玩家构建拒绝打包校验失败的平台 |

## 工作流

编辑器菜单 **Window → XTS**：创建 TypeScript 工程 → 生成宿主声明与绑定 →
`tsc --noEmit` 类型检查 + esbuild 打包（ES2020）→ 把 `XtsBehaviour` 组件挂到
GameObject 上驱动脚本。脚本以**编辑期编译产物**交付，运行时从不编译 TypeScript。

## 宿主边界

- 只有原始类型跨原生 ABI：`bool` / `int32` / `float64` / `bigint`（i64）/ `string` /
  `null` / `undefined`。
- 结构化值通过生成的胶水代码**按 JSON 值**复制传递，不会出现活的 CLR 引用。
- 交给宿主的脚本函数以**句柄**形式存在；宿主经句柄调用，释放后的句柄失效。
- 绑定是构建期静态声明：开放泛型、`ref`/`out`、指针类型在构建期就报诊断拒绝。

## 脚本面与资源限制

v1 的脚本是**单线程**域：禁用 `Atomics` / `SharedArrayBuffer`，没有 Node.js API
（`node:*` 导入使构建失败），没有运行时动态求值——内容以纯 JS 文本下发，QuickJS
字节码版本锁定、永不随内容更新。QuickJS 版本升级是一次刻意的包发布（重锁哈希），
不是内容更新。

| 限制 | 默认 | 超限行为 |
|---|---|---|
| JS 堆 | 每环境可配（`XtsRuntimeOptions.MemoryLimitBytes`） | 求值/泵返回 `Limit`；须重建环境恢复 |
| JS 栈 | QuickJS 默认 | 脚本内栈溢出异常 |
| 执行期限 | 每次求值/任务批次可配 | 中断执行，报"interrupted"，环境继续可用 |
| 每帧 Promise 任务数 | 64（`XtsFramePump.MaxJobsPerFrame`） | 余量留到后续帧 |

## 内存与生命周期

脚本对象在其环境存活期间被钉住。堆上限失败的安全恢复方式是**重建环境**（安全点），
而不是修补旧环境：重建时由脚本自身的 `exportState()` 导出状态、重建后 `importState`
恢复；恢复抛异常则中止重建、保留旧域。帧泵 `XtsFramePump` 每帧推进环境内的
Promise 与回调。

## 平台支持

XTS 玩家运行时支持 Windows x64 与 HarmonyOS（鸿蒙）ARM64——见
[Windows](../platforms/windows.md) 与 [HarmonyOS](../platforms/harmonyos.md)。
内容更新管线与构建发布的衔接见 [构建与发布流程](../platforms/build-publish.md)。
