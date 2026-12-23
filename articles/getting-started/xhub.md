# XHub 使用指南

XHub 是 XEngine 的独立工程/版本管理桌面应用：发现并安装编辑器版本、从模板创建项目、
管理平台构建工具链，以及启动编辑器。

## 主界面

左侧主导航为 **Projects / Installations / Templates**，底部为 **Downloads / Settings**。

## Installations：编辑器版本管理

- **发现**：读取公共仓库的 GitHub Releases 列表与发布清单。
- **下载**：选择版本下载（进度见 Downloads 页）。
- **安装**：解包注册为一个编辑器实例（`InstallationRecord`），多版本共存互不干扰。
- **启动**：从安装列表直接启动编辑器并打开项目；启动过程通过生命周期事件上报状态。

## Templates：从模板创建项目

Templates 页目前提供 *Standard 3D* 模板：生成 Standard Render Pipeline 默认配置
（管线/渲染器/Volume）与示例场景。创建动作复用编辑器的工程创建流程，产物与
[第一个游戏](first-game.md)中描述的工程结构一致。

## Projects：工程管理

Projects 页列出已创建/打开过的工程，可一键启动对应安装版本的编辑器。

## Modules：平台构建工具链

每个已安装的编辑器实例可以按需安装**平台构建工具链**模块：

- **Android**：JDK / SDK / NDK（含许可确认与 sdkmanager 自动化）；
- **HarmonyOS**：ohos-sdk（含 clang 交叉编译工具链与 hdc 部署工具）；
- **iOS**：定位本机 Xcode 并做构建预检（无需下载）。

详见[Android 平台](../platforms/android.md)、[HarmonyOS 平台](../platforms/harmonyos.md)、
[iOS 平台](../platforms/ios.md)。

## Downloads / Settings

Downloads 页展示进行中的下载任务；Settings 页管理 XHub 自身偏好（安装根目录、网络等）。
