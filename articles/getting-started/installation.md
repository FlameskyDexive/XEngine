# 安装与环境要求

XEngine 编辑器与工具有三种获取方式：**XHub 安装管理器**（推荐）、**GitHub Releases 压缩包**、
**从源码构建**。

## 系统要求

- **操作系统**：Windows 10 及以上（x64）。玩家端可构建到 Windows、Android、HarmonyOS、iOS、
  Web（见[平台与发布](../platforms/windows.md)）。
- **GPU**：支持 Vulkan、Direct3D 12 或 OpenGL 4.1+ 的显卡；Web 目标使用 WebGPU/WebGL2。
- **源码构建**：[.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0)；
  IDE 可用 Visual Studio 2022 17.8+、VS Code 或 Rider。
- **NuGet 依赖**：全部来自 nuget.org；配套第三方库以源码形式内置在仓库 `ThirdParty/` 中。

## 方式一：XHub 安装管理器（推荐）

XHub 是独立的工程/版本管理桌面应用，可以浏览并安装各版本的编辑器（多版本共存）：

1. 下载并启动 XHub（随最新 Release 发布）。
2. 进入 **Installations** 页，选择一个版本安装；安装过程自动解包并注册编辑器实例。
3. [复制提示词，让 AI 创建并试玩第一个游戏](ai-first-game.md)，或在 **Templates** 页用 Standard 3D 模板自己创建项目。

详见[XHub 使用指南](xhub.md)。

## 方式二：GitHub Releases 压缩包

1. 打开公共仓库的 **Releases** 页，下载对应平台的 zip，例如
   `XEngine-<版本号>-win-x64.zip`。
2. 解压到任意目录，运行根目录的 `XEngine.Editor.exe`。
3. （可选）校验完整性：Release 附带 `xengine-release.json`，其中记录了每个平台 zip 的
   SHA-256；压缩包根部包含关键原生依赖（`slang-compiler.dll`、`dxcompiler.dll`、`dxil.dll`、
   `wgpu_native.dll`），缺失会导致着色器编译或图形后端无法初始化。

## 方式三：从源码构建

```bash
git clone https://github.com/FlameskyDexive/XEngine.git
cd XEngine
dotnet restore XEngine.sln
dotnet build XEngine.sln -c Debug
dotnet run --project XEngine.Editor                 # 或：--graphics=vulkan|d3d12|opengl
```

不带项目参数启动时，编辑器先打开**启动器窗口**，可以在里面创建或选择项目；用
`--project <项目路径>` 可以跳过启动器直接打开项目。

## 图形后端

编辑器与玩家共享同一套 RHI 抽象，支持 D3D12、Vulkan、OpenGL、Metal、WebGPU、WebGL2 六个
后端。Windows 桌面默认自动选择可用后端，也可用 `--graphics=<backend>` 显式指定；遇到渲染
异常时切换后端是常用的排查手段（见[构建与发布流程](../platforms/build-publish.md)）。
