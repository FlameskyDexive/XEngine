# 动画系统

XEngine 的动画运行时位于 `XEngine.Animation` 命名空间（完整类型清单见
[API 参考 · XEngine.Animation](/api/XEngine.Animation.html)），覆盖蒙皮骨骼动画、Animator
状态机、人形重定向，以及精灵骨骼变形（`Animation2D`）。

## Animation Clip 与曲线

动画片段（`.anim` 资产）承载曲线：位移/旋转/缩放曲线（欧拉或四元数）、浮点与颜色曲线、
事件标记。片段在 Inspector 里可以直接检查与编辑关键帧（见编辑器手册"Inspector"一章）。

## Animator 状态机

`Animator` 组件驱动状态机（`.controller` 资产）：

- **状态与过渡**：带条件的转换（float/int/bool/trigger 参数）、退出时间、混合偏移。
- **层与 Avatar Mask**：分层覆盖（如上半身独立动画）。
- **混合树**：一维 / 二维（Freeform、Direct）混合，按参数平滑过渡动作。

编辑状态机使用 **Animator 窗口**（见编辑器手册"Animator 窗口"一章）。

## 重定向（Retarget）与 Avatar Mask

人形动画通过 Avatar 与肌肉空间定义实现跨骨架重定向：同一套动画片段可以套用到不同骨架的
人形角色上。Avatar Mask 控制每层动画影响的人形部位。

## 2D 骨骼动画

精灵骨骼变形由 `Animation2D`（Bone2D / SpriteSkin）提供：给精灵绑骨骼、蒙皮顶点，再用普通
动画片段驱动骨骼。Spine 骨骼动画由独立包（`com.xengine.spine` / `com.xengine.spine38`）提供。

## 程序化播放

需要在运行时动态编排动画（片段级混合、时序驱动）时，使用 `XEngine.Playables` 的可编程播放图
——这也是 Timeline 的底层（见"Timeline 时间线"一章）。
