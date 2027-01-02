# 2D Combat

在 Package Manager 安装 **2D Combat** 或 **2D Feature**。依赖包括 2D Animation、Gameplay Ability System（GAS）、Input System 和 Camera Rig。战斗逻辑使用 XY 平面，角色朝局部 +X，旋转绕 Z 轴。命中查询不依赖相机。

## 运行 Blade and Spark

导入 **Blade and Spark** 示例。新建空场景，给相机挂上 `BladeAndSpark2D`。在 Standard 渲染管线引用的 Renderer 资源上把 **Kind** 设为 **Renderer2D**，进入 Play。切换 **Top Down** 后重新进入 Play。

| 操作 | 横版 | 俯视 |
| --- | --- | --- |
| A、D | 左右移动 | 左右移动 |
| W、S | — | 前后移动 |
| J | 按节奏连按，依次挥砍、反手、终结 | 同左 |
| K | 短距离无敌冲刺，可在取消窗口打断动作 | 同左 |
| L | 发射投射物 | 发射投射物 |
| 空格 | 跳跃 | 连锁闪电 |

场景由脚本生成。受击靶的颜色和大小表现反馈，命中次数可读 `Score`。角色和靶子都使用引擎的 CharacterController2D。示例中没有预设角色数值表或音频资源。

## 组装自己的角色

1. 角色根节点挂 **Hit Group**，配置队伍。相同的非零队伍互相免疫，0 表示中立。给承伤的 Collider2D 所在节点添加 **Hurtbox**。多个部位共享父节点的 Hit Group，独立挂点可以直接指定 Group。
2. 攻击方添加 **Combatant**、**Animator 2D**、**Action Clock** 和 **Hitbox**。用同一个 Clock 驱动 Hit Group、动画、刀光和随动作暂停的发射器。将自动要求的 Ability System Component 的 **Update Mode** 设成 **FixedUpdate**。使用 GAS 效果或投射物时，受击角色也要有 Ability System Component。
3. 将武器的 **Hilt** 和 **Tip** 指向手腕和剑尖。**Blade** 连续扫过相邻有效帧的整段武器。设置 **Teleport Distance** 可阻止瞬移造成跨场命中。静态范围可用 Circle、Box、Capsule、Polygon（3 至 8 个凸轮廓点）、Sector（开角不超过 180°）。半径使用世界单位，轮廓和尺寸使用局部单位。
4. 为 Combatant 指定 Weapon、Animator 和可选的 Arm、Slash、Burst。为 Hitbox 指定层、标签、最大目标数和可选的 Gameplay Effect。受击反馈在 Hit Group 上配置，可绑定独立的 Flash Light、Flash Sprite、世界空间 Sparks、Audio Source 及 Camera Rig Impulse Source。相机需有相应监听器。
5. 打开 **Window → GAS → Timeline Ability Editor**，在 Timeline Ability 上用 **+ClipTask** 添加持续任务轨道，添加并选中片段，点击 **Replace task with 2D attack**。这会替换原任务，可撤销。用 **-1** 和 **+1** 移动播放头，**Start** 取当前帧，**End** 包含当前帧并将结束值记为下一帧。配置动画片段和窗口，向角色授予技能后调用 `asc.Abilities.TryTriggerInput(0)`。示例的 `Grant` 方法展示了代码配置。
6. 在 Play 中选择角色、受击部位或武器，打开 **Window → 2D → Combat Monitor** 查看动作帧、输入缓存、顿帧时间、硬直、判定次数和最近命中。场景 Gizmos 标出判定范围与接触法线。出现缓冲区已满提示时，缩小层掩码或拆分范围。

## 时间与命中规则

窗口按片段局部帧计数，从 0 开始，包含起点、排除终点。每个角色同时控制一段武器动作。60 FPS 的 30 帧攻击可设置如下。

| 字段 | 示例 | 行为 |
| --- | --- | --- |
| Start / End | 6 / 16 | 前六帧准备，第 6 至 15 帧能命中 |
| Repeat / Burst | 0 / 6 | 每个角色只中一次，开窗时发射六个粒子。Repeat 大于零时每隔指定帧数重开窗口 |
| ComboStart / ComboEnd | 16 / 28 | 在窗口内接收 ComboInput，转到已经授予的 NextCombo。提前输入使用 GAS 的 InputBufferSeconds |
| CancelStart / CancelEnd | 14 / 30 | 角色控制器可用 CanCancel 判断能否闪避 |
| InvincibleStart / InvincibleEnd | 0 / 9 | 前九帧免疫，取消和结束时自动解除 |

无敌和友军不消耗命中机会。格挡和招架保留接触反馈并跳过伤害效果，招架结束当前近战。普通命中可以施加击退、硬直和短暂无敌。**Super Armor** 跳过硬直和动作中断。**Stun Duration** 大于零时会取消受击者的活动技能。动态刚体使用冲量，角色控制器使用衰减位移。顿帧只暂停双方的 GAS 及绑定的表现时钟，不暂停物理世界。闪白使用非缩放时间。

也可直接在逻辑帧依次调用 `Open()`、`Sample(frame)`、`Close()`，订阅攻击方的 `Contact` 或受击方的 `Hit`。同一笔伤害应只结算一次。默认单次重叠查询容纳 128 个碰撞体，包含重复部位。结果达到容量时 `Saturated` 为真。

## 复用玩家和 AI 的操作

在角色根节点添加 **Combat Motor**，将 **Pivot** 指向武器和朝向标记的父节点，保持刚体独立。普通移动使用 `Move(direction, jump, drop)`，方向会保持，跳跃和下穿只消费一次。横版重力由 Motor 计算，俯视模式使用两个轴。使用 `Aim(direction)` 转向，`LockTarget` 优先。使用 `Press(inputId)` 发送带瞄准信息的可缓存输入，或 `Cast(name)` 从 AI 请求一个已授予的技能。闪避用 `Dodge()`，防御用 `Guard(Guard2D.Block)`，松开时传 `Guard2D.Open`。

玩家可添加 **Player Commands** 并指定 PlayerInput。动作表使用二维向量 Move、Aim（Float2，标量绑定会被忽略） 和按钮 Jump、Dodge、Attack、Skill、Block、Parry。渲染帧采集边沿，固定帧提交。AI 直接使用同一个 Motor，见 [2D Encounters](../../com.xengine.2d.encounters/Documentation~/index.md)。同一角色只选择一个指令来源。导航接管期间 Motor 不再调用第二次位移。

### 连招费用

后续技能的 **Instant Task Track** 上应有 `CommitCostAndCooldownTask`。配置释放帧后，前摇被打断就不会提前扣费。**Combo Policy** 用于 AttackWindow2D 指定的 NextCombo。

| 策略 | 费用 | 冷却 |
| --- | --- | --- |
| Independent（默认） | 检查并支付 | 检查并施加 |
| InheritCost | 沿用上一段 | 检查并施加 |
| ShareCooldown | 检查并支付 | 沿用上一段 |
| InheritBoth | 沿用上一段 | 沿用上一段 |
| Forced | 强制激活，仍执行提交任务 | 仍执行提交任务 |

前四种策略保留 GAS 的标签、目标和技能互斥要求。Forced 只适合需要跳过激活条件的脚本动作。暂停时钟会冻结窗口。重复脉冲保留前一帧武器位置，防止高速反向挥砍漏检。

### 创作和排查

- 创建 **2D → Hit Feedback** 资产，可设置色调、闪白、顿帧、击退倍率、粒子数、相机冲量和音效开关。武器覆盖普通受击配置，格挡和招架可各自绑定专用反馈。实例引用保留在 Hit Group。
- 在 GAS Timeline 选中攻击片段后，红、蓝、绿、金分别显示攻击、无敌、连招和取消窗口。非运行状态下选择含 Combatant 的角色，点击 **Preview selected actor**。预览只采样骨骼和范围，随后恢复姿态。缺少骨骼或绑定时检查提示。
- Scene 中拖动 Hitbox 控制柄可改半径或长度，Box 可改宽高。指定 Tip 的 Blade 和 Capsule 由挂点决定长度。Polygon 的 3–8 个凸轮廓点在 Inspector 修改。
- 密集战斗在开战前调用 `hitbox.Reserve(512)`。默认候选容量 128，可扩至 8192。优先隔离目标层，避免友军、墙体和多部位耗尽候选区。

## 投射物

沿用 `GasProjectileRunner` 和 `GasProjectileDef`。设置 `UseXY = true`、`Continuous2D = true` 和 `CatchCircle2D` 可启用高速扫圆。配置伤害起止秒数，激活时间外的路径不会命中。连续模式在一次飞行中对每个目标只结算一次，`MaxTargets` 限制单次查询的有效结果。非穿透弹开启 `DestroyOnImpact`。投射物按照碰撞层和 GAS 组件查找目标，独立于近战 Hurtbox。建议给可命中的碰撞体单设层。

`Walls2D` 用于实体墙，单步最多反射一次，下一步续行。追踪使用 Homing，`GravityY` 控制重力，`ReturnAfter` 控制返航。格挡与招架仍会收到 `OnTarget2D`，伤害效果会跳过。示例的 `OnBolt` 将投射物接触转交给 Hit Group 播放共用反馈。未启用 UseXY 的原有定义继续使用 XZ 运动。

连续模式中，`OnTarget2D` 和 `OnImpact` 读取接触位置、`ImpactNormal` 和来向。回调内可取消或派生新弹。实例归还池后会被复用，需要留存时复制数据。默认保留 128 个实例，峰值较高时可用 `new GasProjectileRunner(512)` 调整保留量。另用 `runner.Reserve(256)` 调整查询容量，统计 `SaturatedSteps`。实例池与查询缓冲区独立。每个 runner 只由一处调用 Tick，项目已有 GAS 世界更新时避免重复推进。
