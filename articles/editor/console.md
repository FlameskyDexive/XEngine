# Console 控制台

Console 汇聚引擎、编辑器与游戏代码的全部日志，是排查运行问题的第一站。菜单入口：
`Window/General/Console`。即使窗口未打开，状态栏的页脚也会滚动显示最新日志摘要。

## 工具条

| 控件 | 说明 |
|---|---|
| **Clear** | 清空当前日志 |
| **Collapse** | 折叠相同内容：相同日志合并为一条并显示重复次数（跨全列表聚合，不局限于相邻行） |
| **Error Pause** | 出现 Error 日志时自动暂停 Play 模式，便于定格现场 |
| **Filter** | 按关键字过滤日志列表 |
| 选项菜单（⋮） | 见下节 |

## 选项菜单

- **自动清空**：Clear on Play（默认开启）、Clear on Build、Clear on Recompile——
  分别在进入 Play、开始玩家构建、脚本重编译前清空旧日志（构建进行中的重编译除外，
  以保留构建诊断）。
- **Log Tests** 子菜单：一键输出 Log / LogWarning / LogError / LogSuccess 四种级别
  的示例日志，用于验证日志管线。
- **Display**：Show Time 显示时间戳；Log Entry 设置每条日志默认展开的行数
  （单行 / 多行）；Use Monospace font 切换等宽字体，对齐堆栈更易读。
- **Stack Trace**：None / Script Only / Full —— 控制日志附带的堆栈详细程度。

## 日志级别与详情

日志分 **Log / Warning / Error / Success** 四级，行首以颜色与图标区分；列表每行显示
消息摘要、级别图标与（折叠开启时的）重复次数。点击一条日志，下方**详情面板**显示
完整消息与堆栈：

- **Copy Details** 复制完整文本，便于贴到 issue；
- **Open Source File** 直接跳到堆栈对应源码位置；
- **Show in Explorer** 在文件管理器中定位源文件。

列表滚动行为对追日志友好：滚动位置保持稳定，只有已经在底部跟随新日志时才会
自动跟随新条目，不会在回看历史时被新日志拽走。

## 播放与构建联动

- 进入 Play 时按 Clear on Play 清空上一轮日志；
- 玩家构建开始前按 Clear on Build 清空，让构建诊断从干净状态开始；
- 脚本重编译前按 Clear on Recompile 清空（构建进行中的重编译不清，保留诊断）；
- **Error Pause** 检测到 Error 级日志时暂停播放——配合暂停后仍可查看
  场景对象状态与 Inspector 中的组件值。

## 与代码的对接

游戏代码通过 `Debug.Log` / `LogWarning` / `LogError` 输出日志
（API 见 [Debug](xref:XEngine.Runtime.Debug)），编辑器自身（导入器、构建管线、包解析等）
的输出也在同一窗口。播放模式开启时，游戏日志实时汇入；配合 **Error Pause**
可以立刻暂停并查看当时场景状态。

## 推荐工作流

1. Filter 输入关键字缩小范围，或打开 Collapse 先看重复度；
2. Stack Trace 选 Script Only，双击堆栈/右键 Open Source File 跳转代码；
3. 复现时序问题用 Clear on Play 保证每次运行日志干净；
4. 崩溃或逻辑异常时开启 Error Pause + Play，现场定格后再排查。

## 相关页面

- 运行时性能数据与逐帧分析：Window/Analysis/Profiler（见[编辑器总览](overview.md)）
- 日志 API 与调试实践：[场景与 GameObject](../guide/scene-gameobject.md)
- 无头运行的日志采集：[xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)
