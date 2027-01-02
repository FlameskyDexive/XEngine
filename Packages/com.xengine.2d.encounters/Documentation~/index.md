# 2D Encounters

安装 **2D Encounters** 或 **2D Feature**，Package Manager 会带入 2D Combat、2D Navigation 和 NodePlay。战斗技能使用 [GAS 与 2D Combat](../../com.xengine.2d.combat/Documentation~/index.md)，地面寻路沿用 [Navigation Grid 2D 和 Tilemap](../../com.xengine.2d.navigation/Documentation~/index.md)。

## 运行 Twin Arenas

在 2D Encounters 导入 **Twin Arenas**。新建空场景，在相机上添加 `TwinArenas2D`，把 Standard 渲染管线引用的 Renderer 的 Kind 设为 **Renderer2D**。进入 Play 可玩横版桥面。勾选 **Top Down** 后重新进入 Play 可玩俯视庭院。勾选 **Auto Play** 可观察完整战斗。

A/D 移动，俯视时 W/S 控制纵向，横版空格跳跃。J 近战，L 远程，K 闪避，左 Shift 格挡，R 重新开始。青色角色是玩家，头顶线段显示生命，黄色线条提示敌人即将攻击。第一波包含近战和射手，第二波 Boss 半血后交替使用三向投射物和普通攻击。背景变绿表示通关，变红表示失败。

## 用已有角色搭建关卡

1. 玩家与敌人使用相同的角色结构。根节点挂 **Hit Group**、**Combat Life**、**Combatant**、**Combat Motor** 和 **Character Controller 2D**。给碰撞体添加 **Hurtbox** 并指定 Group。在 Ability System Component 上选择 **FixedUpdate**。给敌我设置不同的非零 Team。
2. **Health** 为空时创建 `Encounter.HP`。配置 **Maximum** 并将 GAS 伤害效果指向这个属性。已有项目可改用自己的 AttributeRef，需在角色启用时注册属性集。死亡在固定帧的战斗结算后处理。使用全局 GAS 的弹道会自动取消，自建 runner 应像示例一样订阅 `Died`。复活默认清除角色效果，需保留长效 Buff 时关闭 **Clear Effects On Revive**。
3. 只给敌人加 **Combat Brain**。设置 **Skill** 为已授予的 GAS 技能名，如 Strike。可用 **Warning** 指向独立的预警子物体，**Windup** 填写与技能起手匹配的秒数，实际伤害和释放帧由 Timeline 决定。**Recovery** 自出手时开始，动作未结束时不会再次出手。启用 **Manual** 后由工具调用 `Step(dt)`，引擎仍推进角色、物理和技能。
4. 配置 **Perception** 的 Sight、View Angle、Hearing 和 Memory。**Actors** 只包含角色层，**Occluders** 只包含实体遮挡层，默认不探测墙。朝向默认为局部 +X，横版需要从背后发现玩家时可设 360°。调用 `arena.Noise(playerGroup, 1)` 广播脚步，或用 `senses.Hear(source, position, intensity)` 只通知一个听者。听到声音后先调查，能看见且符合施放条件才会出手。
5. 在独立节点添加 **Encounter**，指定 **Player**、**Gates** 和 **Waves**。每一波 Spawns 中填预放在场景里的敌人 **Actor**、可选出生点 **Point** 和相对上一项的延迟 **Delay**。同波不可重复同一对象，跨波可复用。未指定 Point 的角色回到初始位置。关卡负责开关敌人，敌人不能是关卡节点或玩家的父对象。闸门不能包含关卡节点、玩家或敌人。若状态为 Invalid，在 Encounter Monitor 中检查报错，修正后点击 Restart。
6. **Trigger Radius** 大于零时，玩家进入圆形区域开战。设为零自动开战，或主动调用 `Begin()`。**Max Alive** 限制同时存活数，**Attack Slots** 限制对同一目标同时出手的敌人数，零表示不限制。闸门战斗中启用，结算后关闭。订阅 `Changed` 响应 Waiting、Fighting、Won、Lost、Invalid，调用 `Restart()` 恢复玩家位置、生命和波次。运行中不要改写正在执行的 Waves。

## 敌人如何移动和战斗

| 配置 | 行为 |
| --- | --- |
| Melee | 巡逻、调查、接近后攻击。多人俯视追击时按波次序号分配环绕位置 |
| Defender | 在攻击恢复期举盾 |
| Archer | 射击后优先拉开到 Minimum Range 和 Range 之间 |
| Charger | 预警结束后向出手方向突进，撞墙取消技能 |
| Mage | 在普通技能和 Special 之间轮换，可为 Special 设置独立射程 |
| Boss | 到达 Phase Threshold 后触发一次 Enraged，优先使用 Special 并缩短后续恢复期 |
| Graph | 保留感知、冷却和动作控制，决策交给 NodePlay |

俯视角色可添加 **NavMesh Agent 2D** 并指定 Grid，配置避让、寻路间隔和速度。无网格时直接调用 Motor。横版角色使用 **Platformer** 模式，在 **Links** 配置 From、To 形成有方向的跳跃连接。Drop 需要单向平台。连接应满足跳跃高度和水平速度，复杂地形需要设计者安排连接。**Patrol Points** 支持循环路线，超过 **Leash** 会丢弃仇恨并返回出生点。

## NodePlay

在角色上绑定 NodePlay 的行为树或状态机，选择 **Graph**。在任务选择器 **2D/Combat** 下配置任务。

- 在选择器的第一条序列中加入 FindTarget2D、CanSeeTarget2D、CanUseAbility2D、FaceTarget2D、UseAbility2D、WaitForActionEnd2D。两项技能任务可使用相同的黑板字符串参数 Skill，默认 Strike。
- 第二条分支使用 MoveToTarget2D 或 KeepDistance2D，最后以 Patrol2D 作为失去目标时的分支。格挡 Block2D 会保持到任务中断。还可使用 Dodge2D 和 ReturnHome2D。
- 动作任务中断后会释放本任务的移动或格挡指令。已提交的攻击由 GAS 自身负责结束。避免多个图同时向同一角色发出互斥指令。

## 调试与性能

打开 **Window → 2D → Encounter Monitor**，选择关卡或敌人，查看目标、视线、仇恨、记忆、选招结果、阶段、存活数、攻击许可、扫描、射线与寻路次数。Play 时可重开关卡，Manual 角色可单步决策。Scene 中选择感知组件可看视锥、听觉范围和最后已知位置。

感知查询默认预留 128 个碰撞体，仇恨表默认 8 条，均可配置。缓冲区满会标记 Saturated。高密度地图应划分碰撞层、缩短搜索半径、增加 Think Seconds 和 Idle Multiplier。关卡按生成序号错开扫描，独立敌人可配置 Initial Delay。已锁定且可见时，每次决策只复查当前目标，到 Retarget Seconds 或丢失视野时重新全量寻敌。设为零会每次扫描。每步仍推进本地时钟和正在执行的技能。移动、攻击、防御、伤害分别由现有控制器、GAS 和 Hit Group 负责。

## 13.1 配置更新

### 角色和决策

- 在 Create → 2D → Enemy Profile 创建模板并赋给 Combat Brain 的 Profile。角色启用时把视野、记忆、速度、仇恨、射程、恢复和技能设置复制到组件。默认继续使用场景内参数。未授予或不可激活的特殊技能会尝试回退到 Skill。
- Boss 的 Phases 按数组顺序处理。生命比例降到 Health Fraction 或累计战斗时间到达非零 After Seconds 进入下一阶段。可改速度、恢复、霸体、短暂无敌和带权重的候选技能。Cue 发送 GAS Gameplay Cue，EnterPhase 与 ExitPhase 可驱动动画、音乐或增援。阶段数组为空时保留原来的 Phase Threshold。
- `CombatTree2D.Create(Tactic2D.Archer, "Strike", "Nova")` 可创建动态优先级的 NodePlay 行为树。给角色添加 NPRunner，将 Tactic 设为 Graph，使用 Profile.Tree 或 Runner 的 Graph。六种内置战术均有起始模板，具体技能、动画、冷却和目标仍由项目配置。寻敌任务复用调度结果，主动调用 Scan 会发起一次新查询。
- Perception 的 Capacity 在 1 到 8192 之间，Threat Capacity 在 1 到 128 之间，启用时分配。Hidden 与 Untargetable 使用 GAS 标签。Sample Height 大于零时在中心射线受阻后追加上下采样。Lock Seconds、Switch Bias、Decay 与 Hit Weight 控制目标稳定性。Scan Budget 限制每个遭遇每固定步的完整查询次数，零取消限制。可查看 Waiting Scans 和 Deferred Scans。
- 需要自动选路时为横版关卡添加 Platform Graph，Ground 只选地形层，One Way 选可下穿的地面。配置 Size、Spacing、Radius、Height 与 Max Drop，赋给 Brain.Platforms。组件启动时采样现有 Physics2D 碰撞面，Tilemap 需先生成碰撞体。重建地形后调用 Bake()。支持随平台平移更新落点、按跳速和重力筛选弧线、多段路线和单向下落。每列最多采样 32 个命中，最多 256 段地面，查看 Saturated。弧线检查采用离散采样，复杂坡面、旋转平台和窄缝建议配置手工 Links 并实测。

### 生成、回收与重试

Spawns 每项二选一，填写预置 Actor 或根节点带 Combat Life 的 Prefab。首次取用预制体时在禁用的父节点下异步构建，Prewarm 控制一批预置数，单个预制体每个遭遇最多保留 128 个待用角色。Spawn Budget 限制每步激活数量。Alternatives 随机选起点后依次尝试，最后使用 Point 或默认位置。Spawn Blockers 与 Clearance 决定出生处是否被阻挡。

| 操作 | 行为 |
| --- | --- |
| Defeat() | 仅触发一次死亡，导演在结算时发送 Defeated |
| Despawn(actor, true) | 脚本撤场允许推进，不发送击败事件。未通知导演便禁用或销毁存活敌人会进入 Invalid |
| ResetEncounter() | 收回敌人、取消加载、重置波次，等待开战 |
| Restart() | 恢复玩家并按 Retry Point 或触发区域内的默认位置重试 |
| RetryFromCheckpoint(position) | 恢复到给定位置，按触发规则等待进入 |
| Abort() | 取消未完成生成，收回敌人并恢复原始闸门状态 |

复活默认重建非 Instant 出生效果并重启 OnSpawn 被动。关闭 Clear Effects On Revive 可让导演暂时停用角色时保留持续效果。场景移除仍释放效果。Encounter Monitor 在编辑态支持添加、复制、调整顺序和删除波次及 Undo。运行态提供重试、中止、扫描队列与缓存命中统计。

多房间任务、自动复活和跨进程读档见 [2D Levels](../../com.xengine.2d.levels/Documentation~/index.md)。
