# 2D Levels

安装 **2D Levels** 或 **2D Feature**。包含 [Progression](../../com.xengine.progression/Documentation~/index.md)、[2D Encounters](../../com.xengine.2d.encounters/Documentation~/index.md)、Combat 与 Input System 依赖。

## 试跑 Beacon Keep

1. 在包管理器中安装或更新 [2D Feature](../../com.xengine.feature.2d/Documentation~/index.md)，选择 **Samples → Beacon Keep → Import**，打开 `Scenes/BeaconKeepDemo.scene` 自动演示。手动游玩选 `BeaconKeep.scene` 或 `BeaconKeepTopDown.scene`。旧的分项脚本仍可按 Twin Arenas、Beacon Keep 的顺序导入并挂载到自建的 Renderer2D 场景。
2. 前两间使用同一片场地，脚下出生点附近按 E 开箱、通过传送点、点亮检查点、消耗钥匙开门、进入要塞。最后一间进行两波战斗。A/D 移动，俯视用 W/S 控制纵向，空格跳跃，J 近战，K 闪避，L 射击，左 Shift 格挡。
3. 击败 Boss 后应为 2 级、60 金币。重开同槽位保留结算并停止刷怪。想重新体验可选择另一个空槽位。Play 中选中相机打开 **Window → 2D → Level Monitor**，查看房间、进度、背包、检查点和保存状态。

## 搭建自己的关卡

| 设置 | 做法 |
| --- | --- |
| 入口 | 在常驻场景放置独立 Level Flow。设置 Level Id、Slot、Player、Rules、First Room。Player 引用有 GAS 和 Combat Life 的角色，保持在房间层级外。需要平滑跟随时引用 Camera Follow 2D |
| 房间 | 每间放置一个 Level Room 组件，指定唯一 Id、Spawn、Camera Bounds 和可选 Encounter。把房间根拖入 Flow 的 Rooms → Local，链接的 Id 与房间相同。开局建议只启用常驻对象。Neighbours 为空时允许前往任一已注册房间 |
| 分场景 | Local 与 Scene 二选一。独立场景加入构建清单，使用一个与链接同名的 Level Room，房间根下包含所有场景对象。玩家必须是独立根，常驻 Flow 不可挂在玩家上。启用 Preload Neighbour 预构建首个相邻外部场景，也可调用 Preload(id) 和 CancelPreload()。同时只保留一个预加载 |
| 过渡 | 调用 Go(roomId, entryId) 或设置 Portal。入口留空时使用目标房间 Spawn，否则按目标房间的 Interaction Id 查找。Spawn Blockers 只选障碍层。异步请求被接受后以 Entered 确认到达，失败查看 LastError。CancelTransition() 取消等待中的切换 |
| 战斗 | 正数 Trigger Radius 在靠近后开战，零立即开战。默认战斗时锁定出口。清场、战败与重试复用 Encounter。击败由 Defeated 通知，脚本撤场不计数 |
| 复活 | Checkpoint 记录房间与对象 ID。死亡后按 Respawn Delay 自动返回，Protection 为短暂无敌时间。关闭 Auto Retry 可手动 Retry()。角色恢复满血，保留已获得成长、物品、世界标记与已付奖励。未完成的生存和保护计时重置。中途退出后读档从已保存的房间入口恢复，等待复活时优先使用检查点 |
| 保存 | Continue 默认尝试读档。Auto Save 会合并同一固定步里的变更。需要显式控制时关闭 Auto Start，设置 Store 后 Open() 或 Open(new ProgressData())。后者从新数据开始，保存会更新所选槽位。测试务必使用隔离目录 |

## 交互

把 Interaction 挂到对象上，加入所属房间 Objects。对象、房间和目标 ID 不得为空或包含斜杠，同一列表中不能重复。不要在发布后直接更改这些 ID。玩家默认自动绑定 Interactor，也可关闭 Auto Bind Interactor 并自行绑定。使用 Input System 的 Interact 按钮或调用 `Command(press, held)`。按优先级和距离选取目标，Hold 以秒计。UI 可监听 FocusChanged，读取 Focus.Prompt、CanUse() 和 Held。

- Door、Chest、Pickup 与 Breakable 默认只能结算一次。Door 可消耗 Key 并切换 Barrier。Pickup 支持 Magnet 吸引范围和 Pull Speed。Breakable 需要 Combat Life，收到死亡后结算。Available Visual 和 Used Visual 绑定独立的表现子物体。
- Lever 切换标记。Plate 在玩家离开范围后恢复 Barrier。Trigger 每次进入时触发。Hazard 按冷却施加 GAS 效果或直接扣生命。Occluders 可指定交互遮挡层。
- NPC 可用最低等级、物品、标记、GAS 标签和价格限制交易。Activated 事件供对话、音效和动画使用。Portal 和 Exit 用 Destination/Entry 切换房间，支持 Require Clear 和钥匙持有条件。需要消耗物品的门先使用 Door，再以标记解锁传送点。

## 目标与奖励

Objectives 按顺序配置。Requires 引用同房间中靠前的目标 ID，留空表示并行。Reach 的 Target 是房间 ID，Defeat 为敌人对象名，留空统计所有敌人。Collect 检查当前持有数量，Interact 使用交互 ID。Survive 和 Protect 的 Count 使用秒，后者还需保护对象。Clear 需要遭遇胜利。也可通过 Signal(kind, target, amount) 传入项目事件。目标与房间各有独立的奖励记录。清场且所有必做目标已完成后发放房间奖励，Final 房间进入 Completed。

本实现遍历当前房间的交互列表。建议把大型地图按房间分区。预加载使用引擎的异步场景预算。读档、进房校验、物品掉落、场景切换及磁盘写入有额外成本，空闲固定步数据不代表这些操作。

[关卡测试](../Tests~/LevelProbe.cs) · [示例代码](../Samples~/BeaconKeep/BeaconKeep2D.cs)
