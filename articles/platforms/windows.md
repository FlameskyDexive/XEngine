# Windows 平台

Windows 是 XEngine 的主力开发与发布平台：编辑器本身运行在 Windows 上，桌面玩家
（Windows/Linux/macOS 共用一条桌面管线）从这里构建。其他平台：
[Android](android.md) · [HarmonyOS](harmonyos.md) · [iOS](ios.md) ·
[Web 与小游戏](web.md)。

## 运行要求

- 仅在使用 CoreCLR 且未勾选「独立部署」时，玩家需要预装 .NET 11 运行时。
- 图形设备：支持 Direct3D 12 / Vulkan / OpenGL（桌面核心上下文）之一的 GPU。

## 图形后端

`GraphicsBackend.Auto` 在 Windows 上按 **Direct3D12 → Vulkan → OpenGL** 依次探测，
第一个成功初始化的后端生效；macOS 自动走 Metal，Linux 自动走 Vulkan。诊断时可以
显式覆盖：

```bash
MyGame.exe --graphics=d3d12    # 或 vulkan / opengl / webgpu / webgl2 / null
```

也支持环境变量 `XENGINE_GRAPHICS_BACKEND`。`WebGPU` 在桌面是开发与跨后端对比用途，
不会被 Auto 选中；`null` 是无图形设备的无头后端，用于专用服务器与自动化测试。

## 窗口与输入

桌面玩家由 `Window` facade 驱动：标题、尺寸、位置、VSync、焦点与 DPI 缩放等都是
跨平台成员。**注意：平台专有成员（如移动端的安全区、返回键事件）在桌面 facade 上
同样存在**，只是取值为空或事件不触发——不要用 `#if` 隔离它们，统一在运行时判断
（见下文"平台差异"）。

## 存储路径

| 路径 | 语义 |
|---|---|
| `Application.DataPath` | 玩家可执行文件所在目录（编辑器中为工程根） |
| `Application.StreamingAssetsPath` | 随包只读资产（桌面为 `<DataPath>/Content`） |
| `Application.PersistentDataPath` | 可写、随更新保留（Windows 为 `%LOCALAPPDATA%` 下按公司/产品名组织的目录） |
| `Application.TemporaryCachePath` | 系统可清理的临时目录 |

## 无头运行

加 `--headless`（或 Null 后端）可在无窗口/无 GPU 环境运行：玩法、物理与脚本照常
推进，只是不渲染。配合 `xengine-cli run-headless` 做自动化验证——见
[构建与发布流程](build-publish.md)。

## 构建与发布

在 Build 窗口选择桌面构建配置，将平台设为 Windows，再选择「运行时后端」。

| 运行时后端 | 发布方式 |
|---|---|
| CoreCLR (JIT) | 默认依赖已安装的 .NET。勾选「独立部署」可随包附带运行时，也可压缩为单文件。两种方式都使用 JIT。 |
| NativeAOT | 将代码提前编译为本机程序，自带所需运行时。Windows 构建机需安装 Visual Studio 的「使用 C++ 的桌面开发」工作负载。 |

桌面 NativeAOT 在[目标操作系统上构建](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/cross-compile)。构建日志会显示目标 RID 和发布方式，
输出目录的 `package-size-report.json` 也会记录 `runtimeBackend`。原生插件仍可包含 DLL。

再次构建到同一目录时，确认覆盖同名程序即可。切换后端时，编辑器会移除上次报告中
记录且内容未变的多余运行库。旧版报告缺少清单时会保留这些文件，建议首次切换时选空目录。
「为此配置指定输出目录」只设置当前配置的路径。也可以用 `xengine-cli build --platform desktop`
无头构建。完整流程见 [构建与发布流程](build-publish.md)。

## 平台差异的正确写法

游戏脚本编译只带 `XENGINE` 与版本宏，**`#if XENGINE_WINDOWS` 在游戏代码里是死代码**。
桌面专属逻辑请用运行时检查：

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Windows)
{
    // 桌面窗口专属逻辑
}
```

`ApplicationRuntimePlatform` 枚举覆盖 Windows / Linux / MacOS / Android / iOS /
HarmonyOS / Browser，检测的是**当前运行环境**，在任何构建里都成立。
