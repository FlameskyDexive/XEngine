# HarmonyOS（鸿蒙）平台

XEngine 玩家支持 HarmonyOS（openharmony-arm64 / openharmony-x64 目标），构建主机目前
要求 Windows x64。其他平台：[Windows](windows.md) · [Android](android.md) ·
[iOS](ios.md) · [Web 与小游戏](web.md)。

## 一键安装工具链

安装平台模块 `com.xengine.platform.harmonyos` 后，在 Build 窗口的平台卡片点击
**Download & Install Toolchain**（或
`XEngine.Editor --install-platform-tools harmonyos`），会从两个来源获取工具链并落到
托管 SDK 根目录（`%LOCALAPPDATA%\XEngine\PlatformSDKs\harmonyos\`）：

| 组件 | 来源 | 用途 |
|---|---|---|
| OpenHarmony SDK（ohos-sdk） | 华为云公开镜像（无需登录） | 原生工具链（clang/sysroot）+ `toolchains/hdc` |
| 引擎 OpenHarmony SDK Bundle | 官方 GitHub Releases（自建） | 本地 NuGet feed、Stage 模板、校验和 |

两者进入**既有**的导入/解析链（bundle 走与手动导入相同的验证流程；SDK 根按
官方目录布局校验）。若 Release 侧的 bundle 暂不可用，可用
`--harmonyos-bundle <本地 zip>` 把离线包直接导入。模块只负责获取，解析器语义不变。

## 构建设置

HarmonyOS 构建由 `.buildprofile`（HarmonyOS 平台卡）携带，常用项：

- **ApplicationId**：应用包名。
- **OutputMode**：`ExportProject`（导出 Stage 工程）/ `Hap` / `App`。
- **Target ABI** 选择 `arm64-v8a` 或 `x86_64`，每个配置保存一个目标架构。HarmonyOS 使用
  NativeAOT 生成 `libxengine_player.so`，构建日志会显示本次使用的 ABI 和运行时标识。
- **AbilityName**：入口 Ability（默认 `EntryAbility`）。
- **RunDeviceId**：Build & Run 的目标设备。
- **SigningReference**：签名引用（`None` 表示未配置）。

构建管线生成可再定位的 Stage 工程并调用 hvigor 完成打包；产物附带回执文件
（记录输入布局、工具链版本等），便于追溯一次构建的实际状态。

## 签名与部署

- 调试签名材料通过环境变量提供：`XENGINE_HARMONYOS_SIGNING_DIR`（签名材质目录，
  DevEco 生成的 keystore 与配套材质）、`XENGINE_HARMONYOS_SIGNING_STORE_PASSWORD`、
  `XENGINE_HARMONYOS_SIGNING_KEY_PASSWORD`。未配置签名材质时 hvigor 在签名步骤失败
  （即"未签名的构建到此为止"），导出工程模式不受影响。
- **Build & Run** 通过 `hdc` 安装、启动并可选截图验证。

## 图形后端

移动目标只支持 **Vulkan**；引擎内置设备基线裁剪，按真机的 Vulkan 能力对齐最低
规格。着色器变体按 Vulkan 目标收集打包。

## 存储与虚拟文件系统

玩家内的存储被规范为四个根：**Content**（随包只读资产）、**Persistent**、
**Cache**、**Temp**（后三者可写）。游戏代码统一使用 `Application` 的路径 API 访问，
不会接触宿主文件系统的原始路径。

## 脚本与热更

HarmonyOS 玩家同时支持 [XTS](../scripting/xts.md)（TypeScript on QuickJS）与
[IL Interpreter](../scripting/ilinterpreter.md)（C# 热更，需 NativeAOT 后端构建），
是热更新能力最完整的移动目标。

## 平台差异的正确写法

游戏脚本编译只带 `XENGINE` 与版本宏，**`#if XENGINE_HARMONYOS` 在游戏代码里是
死代码**。鸿蒙专属逻辑用运行时检查：

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.HarmonyOS)
{
    // HarmonyOS 专属逻辑
}
```

构建发布与各平台 profile 的统一说明见
[构建与发布流程](build-publish.md)。
