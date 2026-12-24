# iOS 平台

XEngine 玩家支持 iOS（ios-arm64 真机目标与 iossimulator-arm64 模拟器目标）。iOS 的
签名、发布与真机安装**必须在 macOS + Xcode 上完成**；Windows 主机可以完成除最终
签名/发布之外的全部准备工作。其他平台：[Windows](windows.md) ·
[Android](android.md) · [HarmonyOS](harmonyos.md) · [Web 与小游戏](web.md)。

## 工具链：只定位，不下载

Xcode 受 Apple 许可约束、不可再分发，因此 iOS 平台模块（`com.xengine.platform.ios`）
是一个**定位器 + 预检模块**，不下载任何东西：

- 定位链：`xcode-select -p` → `DEVELOPER_DIR` 环境变量 → `PATH` 上的 `xcodebuild`，
  并用 `xcodebuild -version` 校验最低版本。
- 只有命令行工具、没有完整 Xcode 的主机被报告为"降级"，并给出安装指引。
- Windows 主机上，模块驱动**签名预检清单**：Xcode 定位状态、签名计划有效性
  （`.mobileprovision` 解析在 Windows 上即可完成）、体积预算——除最终签名发布外的
  一切都可提前准备。
- 命令行入口：`XEngine.Editor --install-platform-tools ios`（只运行定位器）。

## 构建设置

iOS 构建由 `.buildprofile`（iOS 平台卡）携带，常用项：

- **ApplicationId**：应用标识（bundle id）。
- **TeamId / SigningCertificate / ProvisioningProfilePath**：签名三元组；Debug 用
  自动签名 + Apple Development 证书，Release 必须显式指定 provisioning profile。
- **UseSimulator**：以 `iossimulator-arm64` 为目标构建模拟器版本（解释器启用，
  便于开发期兼容）。
- **DeploymentDeviceUdid**：Build & Run 的目标设备。
- **尺寸预算**：包体/托管/原生/资产/着色器分项预算，超限构建报错。

## 构建流程

- 玩家源码生成是跨平台的：得到可再定位的 `net10.0-ios` 工程
  （UIKit 视图控制器 + Metal 层宿主）。
- 真机构建走 AOT；模拟器构建启用解释器。
- 发布与安装发生在 macOS 上：`dotnet publish -r ios-arm64` → codesign →
  `xcrun devicectl` 安装到真机。Xcode 经 `DEVELOPER_DIR` / `xcode-select` 定位，
  最低版本 16.0。
- 非 Mac 主机上构建会生成源码并以明确错误告知缺失的 Mac 步骤（不会产出半成品
  可执行文件）。

## 图形后端

iOS 上 **Metal 是唯一后端**（`Auto` 即 Metal）。着色器变体按 Metal 目标收集打包。

## 存储路径

`Application.PersistentDataPath` 指向应用的 Documents 目录（随应用保留、可备份）；
随包只读资产与缓存走平台虚拟文件系统，游戏代码统一使用 `Application` 的路径 API。

## 平台差异的正确写法

游戏脚本编译只带 `XENGINE` 与版本宏，**`#if XENGINE_IOS` 在游戏代码里是死代码**。
iOS 专属逻辑用运行时检查：

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.iOS)
{
    // iOS 专属逻辑（刘海/灵动岛安全区、触感等）
}
```

安全区等移动端窗口信息在所有平台上都通过 `Window` 的同一组成员读取（桌面为空值），
不要用条件编译拆分代码。构建发布统一说明见
[构建与发布流程](build-publish.md)。
