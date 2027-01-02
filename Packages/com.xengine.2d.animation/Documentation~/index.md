# 2D Animation

在 Package Manager 安装 **2D Animation**（`com.xengine.2d.animation`），或安装 **2D Feature**。序列帧由 `Animator2D` 直接播放已有 `AnimationClip` 的根精灵轨道。角色和装饰物都可以用。只做动画时无需安装寻路包。

## 从组件直接预览

1. 选中对象，添加 **2D → Animator 2D**。引擎会补上 SpriteRenderer。
2. 将已有的 `.anim` 或带多个 Tag 的 Aseprite 源文件拖进组件的预览框。也可以在 Clips 列表指定片段。
3. 从下拉列表选择动作，点 **播放**。检查器和场景会同时预览。不需要进入 Play 模式。用 **暂停**、左右箭头和帧滑条检查具体姿势。**停止** 会让场景恢复原图。预览不触发游戏事件。
4. 点 **设为默认** 才会更改起始动作和场景里的初始精灵。开启 Play Automatically 后，游戏启动时播放默认动作。Speed Scale 为 1 时按原速播放。点 **编辑序列帧** 可进入完整时间轴。

`Animator2D` 采样根对象的精灵轨道、子级 `Bone2D` 的局部变换和片段事件。没有精灵帧的骨骼片段也可播放。上面的播放条只预览帧；要看完整变形或录制骨骼，点 **编辑骨骼** 打开 Animation 窗口。通用属性、状态机和多层混合仍使用通用 Animator。

## 用一张图片制作骨骼动画

1. 导入图片，在 `SpriteRenderer` 上指定 Sprite，选择 **Simple**。如果场景没有灯，请使用不受光的精灵材质。
2. 同对象添加 **2D → Sprite Skin**。点 **Generate Grid** 生成规则网格，或用 **Copy Sprite Mesh** 复用导入轮廓。普通四边形只有四个顶点，需要弯曲的部位建议用网格。重新生成会重置权重。
3. 点 **Edit Bones & Weights**，在 Scene 拖出第一根骨头。新骨骼默认挂在所选骨骼下，靠近骨尖开始会吸附。按住 Shift 创建另一条根链。骨骼沿局部 +X 指向骨尖。
4. 摆好初始姿态，点 **Bind & Auto Weight**。它会记录当前姿态并重新计算每个顶点最多四根骨骼的影响。**Restore Bind Pose** 只还原骨骼变换，不重刷权重。
5. 用下拉框选骨骼，点 **Switch to Paint Weights**。蓝色表示低权重，红色表示高权重。调整屏幕笔刷半径与目标权重，拖动覆盖顶点，Shift 擦除当前影响，Esc 取消一笔。剩余影响按比例归一化；只有一根骨骼时权重始终为 1。
6. 点 **Finish Editing**。在角色上添加 Animator2D，点 **编辑骨骼**，在 Animation 窗口新建或选择 `.anim`。录制子骨骼的局部位移、旋转和缩放，预览后保存。将片段加入 Clips，并按需设为默认。

轨道名是相对角色的路径，例如 `Head/Middle/Fin`。空路径不会改写角色根节点运动。运行中替换骨骼、修改路径或原地编辑片段列表后调用 `Rebind()`。纯骨骼片段 `FrameCount` 为 0，用 `Position` 和 `SeekSeconds(0.4f)` 定位。混合轨道在两帧精灵之间也会连续更新姿态。

### 运行时换装和 IK

- 在 **Assets → Create → 2D → Sprite Library** 创建 `.asset`，填写 Entries 的 Category、Label 和 Sprite。给同一个精灵添加 `SpriteResolver`，指定 Library。修改 `Label` 将在 LateUpdate 更新，也可立即调用 `Resolve()`。找不到标签时返回 false，保留原图。直接改 Entries 后调用 `Refresh()`。选择与原图对齐的素材；换装复用绑定网格，不自动匹配不同的肢体轮廓。精灵帧轨道也会写入 Sprite，若要长期保留换装，建议使用纯骨骼片段或独立部件。
- 添加 **2D → Bone IK 2D**。按根到末端填写 Chain，指定 Target。TwoBone 需要两根直接相连的骨骼，Reverse 切换弯曲方向；长链可选 CCD 或 FABRIK。使用 XY 平面、非零缩放且首尾相连的链。求解在动画更新后进行；脚本也可调用 `Solve(worldXY)`。
- [Ribbon Fish 示例](../Samples~/Starter/README.md) 无需外部贴图或 Spine。

## 从图片到可播放的角色

1. 打开 **Window → 2D → Sprite Animation**。拖入多个 Sprite，也可以在 Project 中多选后点 **添加所选**。第一段默认叫 `Idle`。
2. 拖入普通 PNG 时，填列数和行数，预览切片，在 Sprite Editor 检查后点 **Apply**。有现成切片时可以直接单击或框选，按从上到下、从左到右的顺序添加。按住 Shift 会把精灵插到当前帧之前。
3. 在时间轴拖动帧排序，点击帧修改毫秒数。FPS 会等比例缩放全段时长，保留长短帧的比例。可开启洋葱皮、循环预览、复制帧、倒序或往返。往返会追加反向的中间帧，避免在两端停顿。窗口保留最近 64 步编辑供撤销、重做。
4. 新建或复制片段，命名为 `Run`、`Jump` 和 `Fall` 等。选择场景中的角色，点击 **保存并绑定**。再次编辑时选中该角色，点 **读取角色**。

在图集上滚轮缩放，按空格拖动平移，Fit 恢复全图。时间轴按住 Shift 单击另一帧可连续选取一段，也可按住 Shift 用上帧和下帧扩展选区。修改毫秒数、复制、删除和拖动会作用于整组选帧，可一次撤销。

## 保存和修改

- 缩短片段会截断事件或其他轨道时，窗口显示原时长、新时长与受影响数量。选择保留原时长会延长末帧，并同步预览。取消后可继续修改草稿。直接调用 `SetFrames` 也会保护片段尾部。

- 拖入已有的动画片段或 Aseprite 文档，可以一起编辑多个动作。窗口读取根对象上 SpriteRenderer 的 Sprite 轨道。修改其他轨道或添加回调时，点 **事件…** 保存并打开 Animation 窗口。
- **保存片段** 更新可写的 `.anim`。导入子资源会另存为可编辑副本。用 **另存为** 可保留已有文件。移除列表项不会删除磁盘文件。
- **保存全部** 保存所有非空草稿，未修改的导入片段继续引用源文件。
- **保存并绑定** 会补齐或复用 SpriteRenderer 和 Animator2D。重新绑定时保留仍可用的默认动作。首次绑定优先选择 `Idle`、`Idle_Down`，否则使用列表第一项。片段名称不区分大小写，应保持唯一。
- 绑定会停用同一对象已有的 Animator 和 SpriteFlipbook，保留原有资源和引用，避免争用同一张精灵。场景撤销可恢复原设置，已保存的文件仍会保留。旧版 AnimatorDriver2D 的场景类型会重定向到 Animator2D。仍挂有旧 Animator 的角色请执行一次 **读取角色 → 保存并绑定**，或重新拖入原始文件绑定。脚本中请把 AnimatorDriver2D、AnimatorDriver2DMode 分别改为 Animator2D、Animator2DMode。

## 让动画跟随移动

让角色的 `CharacterController2D` 或 `NavMeshAgent2D` 正常移动。如果显示组件在子对象上，将 `Animator2D.MotionSource` 指向移动的父对象。寻路停止后可以直接手动移动。控制器的 `RealVelocity` 记录最后一次提交的结果，`HasMoveThisStep` 表示当前物理步是否提交了移动。没有新物理步的渲染帧沿用上次采样，多次移动时保留最后的非零方向。原地顶墙或寻路受阻时没有实际位移，角色会停下，保留之前的朝向。

| Mode | 适用情况 | 可用状态名 |
| --- | --- | --- |
| Auto | 寻路代理或俯视角色用四向，其余按平台角色处理 | 同下 |
| Platformer | 横版角色，按水平速度和落地状态切换 | Idle、Run 或 Walk、Jump、Fall |
| TopDown4 | 四方向 | Idle_Down、Run_Up、Walk_Left、Run_Right 等 |
| TopDown8 | 加上斜向 | 再加 UpRight、UpLeft、DownLeft、DownRight 后缀 |

同方向优先使用 Run，缺少时用 Walk。只有一套朝右素材时可以直接用 Idle 和 Run，开启 FlipX 自动镜像。MoveThreshold 控制停步阈值。ReferenceSpeed 大于零时，跑步和走路速度会跟随实际速度缩放。默认保持原播放速度。

## 从脚本控制

把名为 Attack 的片段加入动画列表，关闭该片段的循环。播放一次后，开启 Follow Motion 的角色会恢复移动动画。名称不存在或片段还没加载时，Play 返回 false。关闭 Follow Motion 可自行切换所有动作。

```csharp
var player = GetComponent<Animator2D>();
player.Play("Attack");
player.Pause();
player.Frame = 2;  // 第三帧
player.Play();     // 从当前位置继续
player.Stop();     // 停在第一帧
```

可读取 `Velocity`、`Speed`、`Direction`、`IsGrounded`、`IsMoving`、`IsOnWall` 和 `IsBlocked`。修改 Clips 数组中的元素或重命名片段后调用 `Rebind()` 刷新名称与方向。只有一段动画时，将它放入 Clips 即可。

批量播放和联动的测量范围、复现方式见源码包中的 `Tests~/README.md`。
