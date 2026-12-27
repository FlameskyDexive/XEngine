# Package Manager 包管理器

Package Manager 浏览、安装与更新功能包（`com.xengine.*`）。菜单入口：
`Window/Package Management/Package Manager`；窗口头部有**刷新**按钮重建包目录。

## 布局

- **左侧栏**：Project / Sources 两个分区；底部标注包解析依据为
  `manifest.json + lock`。
- **中部列表**：包名、版本与状态徽标；上方有范围过滤标签、搜索框与按名称
  升/降序排序。
- **右侧详情**：Details / Versions / Dependencies / 内置示例 四个标签页。

## 过滤范围

| 过滤 | 含义 |
|---|---|
| All | 全部包 |
| In Project | 已在当前项目清单中的包 |
| Updates | 有可用更新的包 |
| 含示例 | 包内带 `Samples~` 目录 |
| Registry | 来自 npm registry 的包 |
| Built-in | 编辑器内置包 |
| Embedded | 本地嵌入的包 |
| Local | 本地路径引用（`file:`） |
| Git | Git 引用的包 |

列表中的包有明确的状态：**Available**（可安装）、**Installed**、
**Installed Transitively**（作为依赖带入）、**Built-in**、**Update Available**、
**Unsupported**。

## 详情页

- **Details**：包描述、已安装版本/最新版本、文档等链接，以及主操作按钮——
  Available 显示 **Install**；已安装且所选版本更新时显示 **Update**、否则 **Change**；
  可移除时显示 **Remove**。已安装的 Registry、Git 和内置包还可以选择 **Custom**。
- **Versions**：全部可用版本列表，当前安装版本标注 Installed；选择其他版本即切换
  安装目标。
- **Dependencies**：包的依赖关系。
- **内置示例**：包自带示例，每条带 **Import** 按钮导入到 `Assets/`。

## 自定义包

选中已安装的包，点击 **Custom**，即可把当前安装的版本放到项目的 `Packages/<包名>/`。
即使有更新可用或在 Versions 中选了别的版本，转换时也会保留当前版本和资源的 `.meta`。
目标目录已存在时会停止转换，编辑器安装目录和原 Git 仓库保持不变。

转换后可在 **Embedded** 中找到标为 **Custom** 的包。点击 **Show Files** 打开目录，直接修改文件。
包管理器会在 `Packages/manifest.json` 中写入 `embed:<包名>`。
自定义包不会出现在 **Updates** 中，也不能切换版本或通过 CLI 批量更新。
与团队共享时，请一起提交包目录、`Packages/manifest.json` 和 `Packages/packages-lock.json`。

点击 **Remove** 会弹出确认框。选择 **Cancel** 或按 Esc 可取消操作。
确认后，编辑器会移除项目中的包引用，并将整个包目录和本地修改移到 `Library/RemovedPackages/`。
点击成功通知可以打开备份目录。清理 `Library` 前请另存需要保留的文件。
如果移除的包由编辑器默认加载，项目会恢复使用内置版本。

## 版本解析规则

包安装写入项目的 `manifest.json`，解析结果记录在 lock 文件中。寻找一个包按以下
顺序：项目 `Packages/<name>/`（嵌入包）→ 编辑器内置包 → `Library/PackageCache`
（Git/registry 缓存）→ **npm registry**（`com.xengine.*` 官方包有隐式官方源，
也可在 manifest 里声明 scoped registry 或显式 `registry:` 前缀；离线 fallback 使用
本地包缓存）。若清单里钉住的版本高于内置版本，会按钉住版本走 registry 解析。

## 与 CLI 的配合

无界面场景（CI、批量装机）用 `xengine-cli` 的包命令完成同样的
搜索/安装/更新/降级（见[包管理命令](../getting-started/cli-and-mcp.md)）；
两者写同一份 manifest.json，编辑器的文件监视器会自动重新解析并挂载包。

## 相关页面

- 各官方包的功能速览：[包索引](../packages/index.md)
- 渲染/特效类包：[渲染与特效包](../packages/rendering-fx.md)
- 自定义包与 manifest 细节：[项目结构](../getting-started/project-structure.md)
