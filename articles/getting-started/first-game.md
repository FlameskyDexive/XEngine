# 第一个游戏

想让 AI 操作编辑器？[复制提示词，让 AI 从创建工程做到试玩验收](ai-first-game.md)。

从零创建一个项目，放一个会自转的立方体，运行并构建。全流程约十分钟。

## 1. 创建新项目

- **XHub**：Templates 页选择 *Standard 3D* 模板 → 填项目名与路径 → 创建。
- **编辑器启动器**：直接运行 `XEngine.Editor.exe`（不带参数），在启动器里 New Project。

模板会生成 Standard Render Pipeline 的默认管线/渲染器/Volume 配置，以及一个包含主相机、
方向光和全局 Volume 的示例场景。

## 2. 认识编辑器布局

默认布局包含这些窗口（每个窗口的完整说明见[编辑器手册](../editor/overview.md)）：

| 窗口 | 用途 |
|---|---|
| **Scene** | 3D 场景的编辑视图：导航、选择、变换 |
| **Game** | 相机画面的预览（玩家看到的画面）与渲染统计 |
| **Hierarchy** | 当前场景的对象树 |
| **Inspector** | 选中对象的组件与属性编辑 |
| **Project** | 工程资产浏览（Assets、Packages） |
| **Console** | 日志与报错 |

## 3. 添加一个立方体

在 **Hierarchy** 或 **Scene** 中右键（或使用 **GameObject** 菜单），选择 3D 原语
（Cube/Sphere/Capsule 等）创建对象。用视图中的移动/旋转/缩放工具（快捷键与主流组件式引擎
一致）把立方体摆到相机视野里。

## 4. 写一个自转脚本

**Project** 窗口右键 → Create → C# Script，命名为 `Spinner`，双击用 IDE 打开并写入：

```csharp
using XEngine.Runtime;
using XEngine.Vector;

public class Spinner : MonoBehaviour
{
    public float DegreesPerSecond = 90f;

    public override void Update()
    {
        Transform.Rotate(new Float3(0f, DegreesPerSecond * Time.DeltaTime, 0f));
    }
}
```

保存后回到编辑器（脚本会自动编译并热重载），把这个脚本组件拖到立方体上。选中立方体可以在
**Inspector** 里看到 `DegreesPerSecond` 字段并实时调整。

## 5. 运行

点击 **Game** 视图的播放按钮进入 Play 模式——立方体开始自转。再次点击退出 Play；
Play 模式下的场景改动不会写回磁盘。

## 6. 构建

用 `xengine-cli` 做无头构建与运行（见[xengine-cli 与 MCP](cli-and-mcp.md)）：

```bash
xengine-cli build --project <项目路径>
xengine-cli run-headless --project <项目路径>
```

各平台（Android / HarmonyOS / iOS / Web）的构建与发布细节见
[构建与发布流程](../platforms/build-publish.md)。
