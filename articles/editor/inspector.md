# Inspector 检视窗口

Inspector 编辑当前选中对象的组件属性或资产设置。菜单入口：
`Window/General/Inspector`；另有 **Properties** 窗口（`Window/General/Properties`，
快捷键 Alt+P）打开一个精简浮窗，专注编辑单个对象。

## 编辑 GameObject

选中 [GameObject](xref:XEngine.Runtime.GameObject) 后，Inspector 从上到下显示：

1. **对象头**：启用复选框、名称等基础信息；
2. **组件列表**：Transform 与各组件，每个组件有启用复选框与可折叠的面板；
3. **Add Component** 按钮：按目录浏览全部可添加组件（与 **Component** 主菜单同源）。

组件头部的右键菜单提供 Reset（恢复默认值）、Remove（移除组件）与调整组件顺序等操作。

组件属性的批量编辑规则与多对象选择一致：对同时选中的多个对象，公共字段一次修改
应用到全部目标；添加组件时同样会加到每个选中对象上。

常用交互：

- **拖拽赋值**：从 Project 窗口把资产拖到组件的资产槽位完成引用；把一个 GameObject
  拖到组件字段上时，引擎会自动寻找它身上类型匹配的组件填入。
- **点击资产槽**会在 Project 窗口中高亮（ping）该资产；**双击空槽位**打开资产选择器。
- 数值输入框支持**四则运算求值**：输入 `10+10`、`360/3`，支持 `+ - * / ^` 与括号，
  按回车生效。
- 属性改动走统一 Undo（Ctrl+Z / Ctrl+Y）。

## 多对象编辑

同时选中多个 GameObject 时，Inspector 显示公共组件的统一属性网格：公共字段批量修改，
取值不同的字段保持各自原值；面板头部显示当前选中的对象数量。

## Debug 模式

Inspector 支持 **Debug 模式**：不再使用各组件的自定义编辑器，而是显示原始字段网格
（包含私有字段；带 `[SerializeField]` 的私有字段可编辑，否则只读）。资产同样可以在
Debug 模式下查看原始数据。排查序列化问题、确认某个字段是否真的被保存时非常有用。

## Properties 窗口

`Window/General/Properties`（快捷键 Alt+P，Hierarchy 与 Project 的右键菜单里也有
Properties 条目）打开一个独立的检视宿主：内容是目标的完整属性面板，顶部工具条带
**锁定（Lock）开关**——锁定时钉住当前目标，解锁时跟随主窗口的选中变化；顶部还提供
可折叠的**预览区**（网格/材质/预制体资产显示预览画面）。适合与 Scene 视图并排、
边摆场景边调参数的工作流；没有目标时显示提示文字。

## 编辑资产

选中资产时 Inspector 切换为资产检视：

- **导入设置**（Import Settings）：按资产类型显示对应的导入参数面板，
  Save and Reimport 保存并重新导入，Reimport 用当前设置重导入；
- **资产信息**：相对路径、GUID、Importer 类型、主资源类型、最后修改时间；
  并列出**依赖**（Dependencies）与**被引用**（Used By）两个方向的关系列表——
  改动或删除资产前先看 Used By 是个好习惯；
- **子资产（Sub Asset）**：模型内嵌的网格/材质等以子条目显示，可查看只读属性，
  也可提取为独立资产；
- **网格预览**：网格资产带交互式预览，可在 Shaded / UV Checker / UV Layout /
  Vertex Color / Normals / Tangents / Blendshapes 等显示模式间切换，叠加线框；
  带动画的网格可播放预览并用时间轴拖动检查剪辑；
- **模型导入页**：模型资产的导入面板按 Model / Rig / Animation / Materials 分页，
  命令行捕获工具也按同样的分页定位（`--select-asset-tab`）。

## 相关页面

- 自定义组件的 Inspector 显示规则（属性序列化与自定义编辑器）：
  [场景与 GameObject](../guide/scene-gameobject.md)、[预制体与序列化](../guide/prefab.md)
- 导入设置细节：[资产导入与 Importer](../guide/assets-importing.md)
- 快速定位资产：[Project 资产浏览窗口](project-browser.md)
