# IL Interpreter 热更新

IL Interpreter 是官方可选包 `com.xengine.ilinterpreter`：让 AOT 玩家在不经 CLR 加载
的前提下执行**热更新 C# 程序集**——把受支持的 ECMA-335 IL 当作纯数据解释执行。
它解决的是与 [XTS](xts.md) 不同的需求：热更代码仍然是 C#，复用现有的代码库与工具链。

包随编辑器分发但**默认不安装**：在 `Packages/manifest.json` 加入
`"com.xengine.ilinterpreter"` 或从 Package Manager 安装。支持 Windows 桌面玩家与
HarmonyOS（鸿蒙）玩家。

## 工作模型

- AOT 玩家镜像固定了 VM、引擎、宿主桥接与所需的泛型实例化；热更新 DLL **不经过
  CLR 加载**，避免对 AOT 镜像做任何替换。
- 程序集定义上的 **Interpreted Assembly (IL VM)** 开关把一个 `.asmdef` 标记为解释
  程序集：它编译到独立的模块目录、被排除在 CLR 加载与自动引用之外，也不进入玩家
  的托管程序集闭包。
- 依赖方向固定为 **解释程序集 → 解释程序集 / 宿主契约**。普通（AOT 宿主）程序集
  引用解释程序集会让编译计划直接失败——热更边界在编译期就能暴露，而不是运行期。

## 兼容性契约

解释器对 IL 形态有一份显式契约，不支持的构造在**模块校验或构建期**失败，报出定位
信息（模块哈希、方法 token、IL 偏移）——**绝不静默回退 CLR**。

| 形态 | 状态 |
|---|---|
| 数值运算、比较、转换；checked 溢出；除零 | 支持（差分测试覆盖） |
| 分支、`switch` 跳转表、递归 | 支持 |
| 静态字段、静态构造器、闭包泛型静态 | 支持 |
| 数组（SZ）、元素引用、边界检查 | 支持（含结构体数组） |
| 结构体复制语义、`ref`/`out`、按引用 `this` | 支持 |
| 接口、虚调用、`base` 调用、`is`/`as`、类型转换 | 支持 |
| 泛型（VM 端实例化、constrained 调用、泛型静态） | 支持（仅解释类型） |
| 委托、多播、闭包（display class）、事件 | 支持 |
| 异常 try/catch/finally、重抛、跨宿主/解释类型 | 支持 |
| 宿主注册任务类型之上的 `async` 方法 | 支持（封闭结果类型） |
| `Nullable<T>` 模式 | 部分（避免在热更风格中使用，等待重测） |
| `calli`、`localloc`、指针/`Span`/ref struct/SIMD | 拒绝 |
| 异常过滤器、`ldtoken`、`conv.ovf.*` 家族 | 拒绝 |
| 泛型虚方法、调用宿主泛型方法 | 拒绝（需要静态 AOT 实例化） |

## 宿主绑定

- 只有**显式注册**的宿主成员可被解释代码调用；其余一律失败——运行时报
  `missing host binding`，构建期扫描报告的 `requiredBindings` 列出全部缺失项。
- 绑定标识由签名哈希生成，跨构建稳定，不依赖运行期哈希。
- 字符串拼接、比较与基本 `ToString` 等基础语义经由显式绑定提供。

## 与 XTS 的取舍

| | IL Interpreter | XTS |
|---|---|---|
| 热更语言 | C# | TypeScript |
| 执行方式 | IL 解释执行（VM 内建） | QuickJS（原生库 + 版本化 ABI） |
| 边界 | 宿主绑定显式注册 | 宿主回调构建期注册 |
| 适合 | 复用 C# 代码库的逻辑热更 | 内容化运营更新、TS 团队 |

两者都以"构建期校验 + 显式边界"为设计原则：任何不受支持的形态在构建期报错，
不会在玩家设备上才暴露。

## 与构建流程的衔接

解释程序集由构建管线单独编译、校验并打包进玩家内容，配合
[构建与发布流程](../platforms/build-publish.md) 的 profile 机制一起使用。
HarmonyOS 玩家的发布细节见 [HarmonyOS 平台](../platforms/harmonyos.md)。
