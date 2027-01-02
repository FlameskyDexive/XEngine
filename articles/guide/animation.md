# 动画系统

XEngine 的动画运行时位于 `XEngine.Animation` 命名空间（完整类型清单见
[API 参考 · XEngine.Animation](xref:XEngine.Animation)），覆盖蒙皮骨骼动画、Animator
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

`Bone2D`、`SpriteSkin`、`BoneIK2D`、`SpriteLibrary` 和 `SpriteResolver` 是内置组件或资源。以下流程用可选的 `com.xengine.2d.animation` 播放 `.anim`，无需 Spine。

1. 给 `SpriteRenderer` 指定精灵，使用 **Simple** 模式，添加 **2D → Sprite Skin**。用 **Generate Grid** 细分，或用 **Copy Sprite Mesh** 复制导入网格。重新生成清空权重。
2. 点 **Edit Bones & Weights**，在 Scene 从骨根拖到骨尖。后续骨骼默认挂在当前骨骼下，Shift 拖动创建新根。用 **Bind & Auto Weight** 记录绑定姿态并自动分配影响，每顶点最多四根骨骼。
3. 点 **Switch to Paint Weights**，选择骨骼和笔刷半径，在蓝色（低）到红色（高）的权重图上涂抹。Shift 擦除，Esc 取消一笔。**Restore Bind Pose** 恢复骨骼局部姿态，不重置手工权重。
4. 结束编辑，在角色根对象添加 `Animator2D`，使用 **编辑骨骼** 进入 Animation 窗口。录制子骨骼的局部变换并保存。`Animator2D` 通过相对路径绑定 `Bone2D`，可同时播放根精灵帧和骨骼曲线。没有帧的片段使用 `SeekSeconds()` 定位。需要多层混合时使用通用 `Animator`，不要让两个播放器同时驱动同一骨架。
5. 给 `BoneIK2D` 指定从根到末端的链和目标对象，动画后可使用双骨、CCD 或 FABRIK 调整姿态。用 **Assets → Create → 2D → Sprite Library** 建立换装条目，在 `SpriteResolver` 上选择分类和标签；更换标签沿用同一网格与权重。

蒙皮使用 CPU 计算姿态和包围盒，独立网格在剔除后上传。普通四边形继续走原合批路径。内置蒙皮不用于 Sliced / Tiled。Spine 骨骼动画由独立包（`com.xengine.spine` / `com.xengine.spine38`）提供。

## 程序化播放

需要在运行时动态编排动画（片段级混合、时序驱动）时，使用 `XEngine.Playables` 的可编程播放图
——这也是 Timeline 的底层（见"Timeline 时间线"一章）。
