# Animator 窗口

Animator 窗口是动画状态机的可视化编辑器：用节点图画布编排
[AnimatorController](xref:XEngine.Animation.AnimatorController) 的状态、过渡与混合树，
图上选中的状态/过渡会在共享的 Inspector 中显示细节。菜单入口：
`Window/Animation/Animator`。

## 打开与关联

- 在 Project 窗口选中一个 `.controller` 资产（AnimatorController），窗口自动载入它；
- 窗口头部有 **Lock** 按钮：锁定后不再跟随选择变化（编辑别的资产时保持当前图），
  解锁恢复跟随；
- 画布中央默认放置 **Entry**、**Any State**、**Exit** 三个特殊节点；进入子状态机后
  还会出现 **(Up) 父状态机** 返回节点。图上选中的状态/过渡会在共享的 Inspector
  中显示编辑面板。

## 左侧栏：Layers 与 Parameters

侧栏在 **Layers** / **Parameters** 两个标签页间切换，宽度可拖拽调整（80–420px）。

**Layers**：

- 列出控制器的全部动画层，支持添加（+ 按钮）、重命名、拖拽排序；
- 每层可设置遮罩（Avatar Mask）与权重等属性；层设置面板内嵌在侧栏中。

**Parameters**：

- 参数是驱动状态机过渡与混合树的输入；
- 四种类型：**Float / Int / Bool / Trigger**；
- 参数列表支持添加、重命名与拖拽排序；过渡条件里引用这些参数。

## 画布操作

- **创建状态**：右键画布空白处 → Create State，可选 **Empty**（空状态）、
  **From Selected Clip**（用当前选中的动画剪辑创建）或 **From New Blend Tree**
  （直接建混合树状态）；
- **子状态机**：右键 → Create Sub-State Machine 创建；双击进入（Drill Into），
  面包屑与 (Up) 节点负责返回；也可把已有状态拖入子状态机；
- **连线**：节点右键 → Make Transition 后选择目标状态（或直接拖拽端口连线），
  默认过渡时长 0.25 秒、固定时长模式；节点右键还可 **Set as Default** 设默认状态、
  **Edit Blend Tree / Create new BlendTree in State** 编辑或新建混合树、
  Copy / Duplicate / Delete；
- **复制粘贴**：图选择集支持 Copy / Paste（剪贴板成组复制状态与连线）；
- **画布快捷键**（Graph Editor 分组）：Ctrl+S 保存、Delete 删除、Ctrl+C/V 复制粘贴、
  Ctrl+A 全选、F 取景选中节点、Space 回中、Ctrl+G 成组。

## 状态与过渡检查

图上选中后，Inspector 显示对应编辑面板：

- **状态**：Motion（运动剪辑，可从资产槽位指派）与出边过渡列表
  （每条显示目标状态，带 Solo / Mute 勾选）；
- **状态行为（State Behaviours）**：挂接在状态上的行为列表，带选择器；
- **过渡**：Duration（时长）、Offset、Exit Time（含 Has Exit Time 开关）、
  固定时长/比例时长（Has Fixed Duration）、打断源（Ordered Interruption）
  与按参数比较的条件列表；默认新建过渡为 0.25 秒固定时长；
- 检查面板可**固定**（pin），切选画布不丢失面板。

## 混合树（Blend Tree）

创建混合树状态后进入混合树编辑：1D/2D 混合的子动画按参数定位，画布下方提供
**参数预览**数值框——拖动参数值即可实时预览各子动画的权重与混合姿态。

## 运行时联动

Play 模式下，窗口会显示**活动状态**高亮：当前正在播放的状态、正在进行的过渡与
实际参数值实时可见，配合暂停（Ctrl+Shift+P）逐帧调试状态机逻辑。

## 相关页面

- 状态机运行时与代码驱动：[动画系统](../guide/animation.md)
- 剪辑制作在 Animation 窗口（`Window/Animation/Animation`）
- 时间线编排过场：[Timeline 窗口](timeline-window.md)
