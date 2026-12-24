# Web 与小游戏平台

XEngine 玩家可构建到**浏览器（WebAssembly）**以及**微信小游戏**、**抖音小游戏**
两种小游戏容器。三者共用一条 Web 管线（.NET 11 + browser-wasm），由构建 profile 的
子目标区分。其他平台：[Windows](windows.md) · [Android](android.md) ·
[HarmonyOS](harmonyos.md) · [iOS](ios.md)。

## 工具链

Web 目标需要 .NET 11 SDK 的 **wasm-tools** 工作负载：

```bash
dotnet workload install wasm-tools
```

Build & Run 到小游戏容器还需要对应开发者工具的命令行：

| 目标 | 要求 | 定位方式 |
|---|---|---|
| 微信小游戏 | 微信开发者工具 | 默认安装路径，或 `WECHAT_DEVTOOLS_CLI` 环境变量 |
| 抖音小游戏 | 抖音开发者工具 | `DOUYIN_DEVTOOLS_CLI` 环境变量或 `PATH` |

用 `XEngine.Editor --verify-web-toolchain` 做工具链体检（工作负载、两个 CLI 的
定位与版本）。

## 构建设置

Web 构建由 `.buildprofile`（Web 平台卡）携带，常用项：

- **SubTarget**：`Browser` / `WeChat` / `Douyin`。
- **GraphicsMode**：`WebGpuWithWebGL2Fallback`（默认，运行时探测）或 `WebGL2Only`。
- **ApplicationId**：小游戏的应用 id（`WeChatAppId` / `DouyinAppId`，构建 Browser
  目标时不需要）。
- **CanvasSelector**：页面画布选择器（默认 `#canvas`）。
- **DeviceOrientation**：横竖屏（小游戏容器）。
- **UseBrotliWasmOnly**：Brotli 压缩的 wasm 交付。
- **CdnBaseUrl**：资产 CDN 前缀，用于把内容托管到静态 CDN。
- **MaxTextureSize / 纹理变体格式**：Web/小游戏目标的纹理降级。
- **ExportProject 模式**：只导出可再定位的玩家工程，跳过 publish（便于自管
  CI/CD 或接入自己的页面）。

## 图形后端

- **WebGPU**（浏览器内建实现）优先，探测失败回退 **WebGL 2.0 / OpenGL ES 3.0**。
- **抖音小游戏强制 WebGL2**（构建同时禁用 WASM SIMD 以保证容器兼容）；微信在
  WebGPU 预览可用时走 WebGPU，否则回退 WebGL2。
- 桌面上的 `--graphics=webgl2` 可用同一后端做开发期对照。

## 构建产物与适配

Browser 目标经 `dotnet publish -p:IsBrowserTarget=true` 产出标准 `wwwroot`
（含 `_framework`），可直接静态托管。微信/抖音目标在 publish 产物之上生成对应
小游戏的工程与适配层：适配器使用宿主提供的 WebAssembly 实例化接口
（`WXWebAssembly` / `TTWebAssembly`）加载 wasm，并在 WebGL2 画布上呈现。

## 小游戏平台 API

小游戏容器能力经统一入口 `MiniGamePlatform` 暴露（`XEngine.Runtime.Platforms.Browser`
命名空间）：容器类型（`PlatformKind`）、安全区、内存告警事件（`OnMemoryWarning`）、
短/长振动、屏幕常亮、更新检查与资产缓存清理。浏览器目标与两个小游戏容器实现同一
接口，游戏代码无需分叉。

## 体积与加载

Web/小游戏目标按移动预算约束资产：最大纹理尺寸与纹理变体格式在导入期降级，
wasm 以 Brotli 交付，内容可全量托管 CDN。建议把动态加载的资产纳入
AssetBundle 收集配置（见 [AssetBundle 与打包收集](../guide/assetbundles.md)），
并从 CDN 前缀下发。

## 平台差异的正确写法

游戏脚本编译只带 `XENGINE` 与版本宏，**`#if XENGINE_WEB` 在游戏代码里是死代码**。
Web/小游戏专属逻辑用运行时检查：

```csharp
if (Application.RuntimePlatform == ApplicationRuntimePlatform.Browser)
{
    // Web / 小游戏专属逻辑
}
```

小游戏容器细分类型用 `MiniGamePlatform.PlatformKind` 判断（Browser / WeChat / Douyin）。
构建发布统一说明见 [构建与发布流程](build-publish.md)。
