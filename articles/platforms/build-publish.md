# 构建与发布流程

XEngine 的构建以**构建 profile**（`.buildprofile` 资产）为单位：每条 profile 携带
目标平台、平台设置、Player 设置覆盖与资产导入降级。同一平台可以有任意多条
profile（例如"Windows 调试"与"Windows 商店"）。平台细节见
[Windows](windows.md) · [Android](android.md) · [HarmonyOS](harmonyos.md) ·
[iOS](ios.md) · [Web 与小游戏](web.md)。

## 编辑器内构建

**Build 窗口**（Build Settings 面板）按平台列出 profile 卡片：选择 profile →
**Build**（产出玩家）或 **Build & Run**（构建并部署到目标设备——adb / hdc /
devicectl 按平台自动选择）。窗口同时是各平台工具链的入口：一键安装平台工具链、
Xcode 体检、许可同意等。

在进度条旁点击 **取消构建** 可停止打包。面板显示 **正在取消构建** 时，编辑器会等待
当前步骤停止并清理临时文件。显示 **构建已取消** 后即可重新构建。桌面构建会保留
原有成品，**构建并运行** 也不会启动游戏。进入最终文件替换或启动阶段后，取消按钮会消失。

### 打包名称与场景列表

桌面和 Android 配置的 **打包名称** 默认使用项目名，清空可恢复默认值。
Android 选择 `Apk` 或 `Aab` 输出模式后可编辑。输入 `MyGame`，macOS 生成
`MyGame.app`，Windows 生成 `MyGame.exe`，Linux 生成 `MyGame`，Android 在
`artifacts` 目录生成 `MyGame.apk` 或 `MyGame.aab`。

桌面构建可直接使用非空输出目录。例如，已有 `Game.app` 时可以在同一目录生成
`GameTest.app`。目录中的其他文件会保留。默认的 `package-size-report.json` 已被占用时，
新包的体积报告会带上程序名。再次构建同名程序时，编辑器会先询问是否覆盖。
Windows 和 Linux 程序可能共用运行库或资源路径。新程序与已有文件冲突时，
构建日志会列出冲突路径，原文件会保留。

只需填写文件名。编辑器会去掉已填的 `.app`、`.exe`、`.apk` 或 `.aab` 后缀，
再按目标平台添加一次。名称中的版本号会保留，例如 `MyGame.v1.2.APK` 打包为
`MyGame.v1.2.apk`。项目名、产品名和 Android 应用 ID 保持不变。

在 **构建中的场景** 里，点 **选择场景** 可直接添加项目中的 `.scene` 文件，
也可以从项目面板拖入多个场景。点 **添加已打开** 可加入当前场景。拖动列表左侧的
把手可调整顺序，首个启用的场景是启动场景。

每份配置单独保存场景、顺序和启用状态。切换配置后，列表随之更新。新配置会复制
项目的共享列表，旧配置在首次编辑场景列表时复制。未选择配置时，编辑的是共享列表。

## 无头构建

```bash
xengine-cli build --project <工程根> \
  --editor <XEngine.Editor.exe 绝对路径> \
  --output <输出目录绝对路径> \
  [--build-profile "Android Store"] [--platform android]
```

选择构建内容的三种方式：

- `--build-profile` 接 profile **名称**、工程相对路径或资产 GUID。名称匹配大小写
  不敏感且必须无歧义；拼错时错误信息会列出实际存在的 profile。平台从 profile 推导，
  无需再传 `--platform`。
- `--platform`（`desktop` / `android` / `ios` / `harmonyos` /
  `web`·`browser`·`wechat`·`douyin`）不指定 profile、直接选管线。若工程当前激活的
  profile 指向其他平台，该次构建会丢弃它，避免设置串味。
- 两者都不传时构建工程**激活**的 profile。同时传入仅当二者一致时允许。

选择只在本次调用内生效：无头构建**不会改写**工程持久化的激活 profile，CI 上连
续构建多条 profile 不会污染工程状态。

## 无头运行与验收

```bash
xengine-cli run-headless --project <工程根> \
  --player <已构建的玩家.exe> [--scene <场景路径>] \
  [--max-frames 60] [--max-seconds 0] \
  [--fixed-delta 0.0166667] [--input-script <路径>] [--seed <n>] [--stop-on-error]
```

构建与运行都返回结构化结果（`succeeded` / `exitCode` / `durationMs` / `outputPath`
与末尾输出截断），便于 CI 断言。配合 `game-capture` 可产出确定性 PNG 帧证据
（可选 MP4 编码）。

## game 流水线（AI/自动化验收）

高层验收链：`game-init`（写入游戏简报清单，可 `--create-project` 一并建工程）→
`game-assemble`（生成占位资产、回放脚本与确定性场景脚手架）→ `game-inspect` /
`game-verify`（结构化验收报告：日志、操作日志与性能门禁）→ `game-package`
（打包简报与证据，`--output <zip>`）。

打包使用排序条目与稳定时间戳：同一工程状态重复打包得到相同 SHA-256，可直接比对
验证可复现性。

## 玩家程序集与宏定义

玩家构建生成的引擎侧工程会定义平台宏（如 `XENGINE_ANDROID`），**但这些宏只作用于
引擎自有代码**；游戏脚本程序集始终只带 `XENGINE` 与版本宏。游戏代码里的平台差异
必须用运行时检查（`Application.RuntimePlatform`，各平台页都有示例），程序集级平台
裁剪用 `.asmdef` 的 `IncludePlatforms` / `ExcludePlatforms`——见
[C# 脚本与热重载](../scripting/csharp.md)。

## 发布检查单

- 构建产物附带各平台的回执/清单文件（工具链版本、输入哈希等），纳入版本管理
  便于追溯。
- 可复现打包的 SHA-256 比对应作为发布门禁（重复 `game-package` 两次比对）。
- 真机验收建议固定 `--fixed-delta` 与 `--seed` 跑 `run-headless` + `game-capture`，
  使帧证据跨构建可比。
- 热更内容（[XTS](../scripting/xts.md) 的签名 JS / [IL Interpreter](../scripting/ilinterpreter.md)
  的解释模块）随玩家内容一起打包校验，构建期校验失败即中止。
