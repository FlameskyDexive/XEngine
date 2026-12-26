# Android 平台

XEngine 玩家支持 Android（ARM64 为主，另含 x64 与 armeabi-v7a 目标）。构建主机目前
要求 Windows x64。其他平台：[Windows](windows.md) · [HarmonyOS](harmonyos.md) ·
[iOS](ios.md) · [Web 与小游戏](web.md)。

## 一键安装工具链

构建主机需要 .NET 11 SDK 和对应的 `android` 工作负载。升级后请重新执行
Resolve/Lock，生成适用于 `net11.0-android` 的工具链锁文件。

安装平台模块 `com.xengine.platform.android` 后，在 Build 窗口的平台卡片点击
**Download & Install Toolchain**（或命令行
`XEngine.Editor --install-platform-tools android --accept-sdk-licenses`），会自动
下载并安装全部组件到托管 SDK 根目录（`%LOCALAPPDATA%\XEngine\PlatformSDKs\android\`）：

| 组件 | 来源（官方渠道直连） |
|---|---|
| JDK 17（Temurin） | Adoptium 发行版 |
| cmdline-tools / platform-tools / build-tools / platforms;android-36 / NDK r28 | 通过 `sdkmanager` 从官方源获取 |
| bundletool | 官方发行版 |

Android SDK 许可必须**显式同意**（编辑器对话框勾选或命令行传
`--accept-sdk-licenses`），不会非交互默认接受。安装完成后解析出的 JDK/SDK/NDK/bundletool
路径写入编辑器设置（只填空槽，不覆盖用户已配置的值），然后照常执行工具链
Resolve/Lock 会话；解析器语义不变——模块只负责"获取"，不替换"校验"。

## 构建设置

Android 构建由 `.buildprofile`（Android 平台卡）携带，常用项：

- **ApplicationId / VersionCode**：包名与版本号。
- **MinSdkVersion / TargetSdkVersion**：默认 24 / 36。
- **OutputMode**：`ExportProject`（导出可再加工的工程）/ `Apk` / `Aab`（走 bundletool）。
- **Runtime Backend** 可选 CoreCLR 或 NativeAOT。选择 NativeAOT 后，在 **NativeAOT ABI**
  中指定 `arm64-v8a` 或 `x86_64`，每次构建一个架构。该选择保存在当前 `.buildprofile`
  中，切回 CoreCLR 时会恢复原来的 ABI 列表。已有的单架构配置可沿用支持的 ABI。
  热更新参见 [IL Interpreter](../scripting/ilinterpreter.md)。
- **纹理压缩与尺寸预算**：最大纹理尺寸、压缩质量，以及包体/托管/原生/资产/着色器
  分项体积预算（超预算构建报错）。
- **DeploymentDeviceSerial**：Build & Run 时指定的真机序列号。

使用 `ExportProject` 可以检查生成的 `xengine-android-project.json` 中的
`runtimeBackend`、`abi` 和 `runtimeIdentifier`。要验证原生库和安装包，还需选择
`Apk` 或 `Aab` 并完成打包。

## 图形后端

移动目标只支持 **Vulkan**（`Auto` 即 Vulkan）。着色器变体按 Vulkan 目标收集打包。

## 签名与部署

- 未配置正式签名时，构建会自动生成/复用调试 keystore 完成签名，开箱可装真机。
- **Build & Run** 通过锁定的 adb 完成安装与启动，可在编辑器内直连真机迭代。

## 运行时行为

- **权限**：运行时权限走统一 API——
  `PlatformServices.GetPermissionStatus` / `RequestPermissionAsync`
  （[API 参考 · XEngine.Runtime](xref:XEngine.Runtime)）。引擎把权限弹窗串行化排队，
  支持取消与状态回调；`ShouldShowPermissionRationale` /
  `TryOpenApplicationSettings` 处理拒绝后的引导。
- **资产路径**：`StreamingAssetsPath` 映射到 APK 内 `assets/` 的虚拟文件系统；
  `PersistentDataPath` 指向应用专属可写目录。
- **输入**：触摸输入经统一的输入系统接入，坐标系变换由平台层处理，游戏代码使用
  统一的输入 API（见 [输入](../guide/input.md)）。
- **屏幕方向**：`PlatformServices.TrySetScreenOrientation` 设置方向与自动旋转策略。

## 平台差异的正确写法

游戏脚本编译只带 `XENGINE` 与版本宏，**`#if XENGINE_ANDROID` 在游戏代码里是死代码**。
Android 专属逻辑用运行时检查：

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Android)
{
    // Android 专属逻辑（触屏 UI、权限申请等）
}
```

构建发布与各平台profile 的统一说明见
[构建与发布流程](build-publish.md)。
