# Project 资产浏览窗口

Project 窗口浏览项目的全部资产：`Assets/` 目录与已安装包（Packages）的内容。菜单入口：
`Window/General/Project`。

## 目录与导航

- 左侧是一棵**文件夹树**（Assets 与 Packages 为根），含 **Favorites** 收藏区；
  右侧是当前文件夹的内容视图。
- 面包屑从 `Assets` 一路列到当前目录，可以直接点击跳转；
  工具条提供后退/前进导航。
- 双击资产用关联工具打开：脚本进 IDE，场景/预制体进编辑器，着色器图、特效图等
  进入各自的可视化窗口。

## 视图选项

右键或视图菜单（View Options）里可调：

- **One Column / Two Columns**：单列树形或"树+内容"两列布局；
- **List / Grid View**：列表或缩略图网格，缩略图尺寸可调；
- **Show Extensions**：显示文件扩展名；
- **Sort By**：按名称升/降序；
- **Filter**：按**导入错误 / 导入警告**过滤问题资产、显示隐藏文件、
  **Show Hidden Packages**、按类型分组（Group By Type）。

搜索框支持名称过滤，还可以**保存为 Saved Search**（保存在项目设置里，跨会话可用；
再次打开时如果内容过期会提示是否覆盖）。

## 创建资产

在文件夹或空白处右键 → **Create**（与 `Assets/Create` 主菜单同源）：Folder、Prefab、
C# Script、Assembly Definition、Shader、Shader Graph（Lit / Unlit）、Animation Clip、
Sprite Atlas、Standard Pipeline Asset (with Renderer) 等；功能包会追加自己的条目。
右键菜单里也有 **Import New Asset** 从系统文件对话框导入。

## 右键菜单速查

| 条目 | 说明 |
|---|---|
| Open / Show in Explorer | 打开资产 / 在系统文件管理器中定位 |
| Properties | 打开 Properties 浮窗查看资产 |
| Add to Favorites / Remove from Favorites | 收藏文件夹或搜索 |
| Create / Import New Asset | 新建 / 外部导入 |
| Rename / Delete | 重命名 / 删除（删除有确认对话框） |
| Copy Path / Copy Physical Path / Copy GUID | 复制资产相对路径 / 系统路径 / GUID |
| Reimport（Reimport All） | 重导入选中资产 / 全部资产 |
| Export Package | 把选中资产（含整个文件夹）打包为 `.xenginepackage` 包，可通过 Assets → Import Package 再导入 |

## 移动、重命名与 GUID

- **拖拽**移动文件与文件夹；把模型或预制体拖到 Scene 视口直接生成对象，
  拖到 Inspector 槽位完成引用赋值。
- 移动/重命名时引擎通过 `.meta` 里的 GUID 保持引用不断（场景、预制体、材质里的
  `AssetRef` 都按 GUID 解析），不会产生悬空引用。
- 例外：**脚本文件暂不支持在编辑器内重命名**——类名与文件名的约定会导致代码失效，
  请在 IDE 中连同类名一起改。

## 与包的关系

Packages 子树以只读方式展示已安装包的内容，可以在其中搜索、查看（修改包应走
Package Manager，见 [Package Manager 包管理器](package-manager.md)）。项目还能直接
导入外部引擎格式的资产（如 Unity `.prefab`/`.mat`/`.mesh` YAML），由 unityimporter
包负责嗅探转换——这是[导入兼容性](../guide/assets-importing.md)能力，与运行时无关。

## 相关页面

- .meta 与 GUID 规则：[项目结构](../getting-started/project-structure.md)
- 各类导入器与参数：[资产导入与 Importer](../guide/assets-importing.md)
- Inspector 中的资产面板：[Inspector 检视窗口](inspector.md)
