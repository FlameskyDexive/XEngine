# 常见问题

## 如何选择或切换图形后端？

编辑器与玩家共享同一套 RHI 抽象，支持 D3D12、Vulkan、OpenGL、Metal、WebGPU、WebGL2 六个
后端（平台可用性见[平台与发布](platforms/windows.md)）。Windows 桌面默认自动选择可用
后端；启动时加 `--graphics=vulkan|d3d12|opengl` 可显式指定。遇到渲染异常时，先切换后端
是常用的排查手段。详见[安装与环境要求](getting-started/installation.md#图形后端)。

## 为什么用 OpenGL 启动无头编辑器会返回 `invalid_arguments`？

XEngine 的 OpenGL 后端需要窗口，无法用于无头截图。在工程目录执行 `xengine open --headless`，再执行 `xengine screenshot`。Windows 默认用 Vulkan，也可以指定 `--graphics d3d11` 或 `--graphics d3d12`。其他平台和切换命令见[无头截图](getting-started/cli-and-mcp.md#无头截图)。

## 打开某个 `.asset` 报 "Invalid value found while reading" 怎么办？

先看路径：`Assets/` 下的源资产是 Echo **文本**格式，可直接读取；而 `Library/cache/` 下的
导入缓存虽然也叫 `.asset`，却是 Echo **二进制**格式，不能当文本读改。这个报错几乎总是
读到了后者——改用 `Assets/` 下的源文件路径即可。删除整个 `Library/` 是安全的，编辑器会
重新导入。详见[项目结构](getting-started/project-structure.md#library二进制导入缓存)。

## 为什么直接移动/重命名资产会断引用？

跨资产引用（材质引用贴图、场景引用预制体）通过 `.meta` 里的 **GUID** 而不是路径，直接改
文件名会让引用找不到目标。移动或重命名请使用编辑器内置操作或
`xengine-cli asset-move`——它们会同步重定向引用；`.meta` 文件与源资产一起提交。详见
[项目结构](getting-started/project-structure.md#meta-与-guid)与
[Project 窗口](editor/project-browser.md)。

## Play 模式下做的改动去哪了？

进入 Play 模式只是试运行：运行期间对场景的改动**不会写回磁盘**，退出播放即消失。要在
编辑状态下保留改动，先退出 Play 再操作。详见[第一个游戏](getting-started/first-game.md#5-运行)。

## 脚本热重载的边界是什么？

保存脚本后编辑器自动编译并热重载，Inspector 上已序列化的字段值随之保留，无需重启编辑器
即可继续迭代。热重载并非无限制——涉及程序集结构的大改动、原生插件更换等场景仍可能需要
重新打开场景或重启编辑器；行为细节与限制见
[C# 脚本与热重载](scripting/csharp.md)。

## 为什么游戏脚本里不能用平台编译宏？

游戏程序集对所有目标平台**统一编译**，按平台裁剪代码的编译宏在游戏脚本里不可用。需要
区分运行平台时，请在运行时检查当前平台/运行环境再分支；构建期差异交给各平台的构建配置
处理（见[构建与发布流程](platforms/build-publish.md)）。

## 如何校验下载的构建产物？

Release 附带 `xengine-release.json`，其中记录了每个平台 zip 的 SHA-256，下载后可比对校验。
解压后的压缩包根部应包含关键原生依赖：`slang-compiler.dll`、`dxcompiler.dll`、
`dxil.dll`、`wgpu_native.dll`——缺失会导致着色器编译或图形后端无法初始化。详见
[安装与环境要求](getting-started/installation.md#方式二github-releases-压缩包)。
