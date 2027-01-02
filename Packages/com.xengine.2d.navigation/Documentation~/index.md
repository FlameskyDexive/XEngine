# 2D Navigation

在 Package Manager 里安装 **2D Navigation**（`com.xengine.2d.navigation`）。
使用手动程序集引用时添加 `XEngine.2D.Navigation.Runtime`，脚本引入 `using XEngine.Runtime;`。
安装 **2D Feature** 会同时安装本包和 Tilemap。

## 创建独立网格

1. 在空物体上添加 **AI → Navigation Grid 2D**。Origin 是起始格，Size 是宽和高，默认 32 × 32。
   区域外不可通行。可在本物体或父级添加内置 **Grid** 控制坐标换算和格子尺寸。
2. 在角色物体上添加 **AI → NavMesh Agent 2D**，把 Navigation Grid 2D 拖进 **Grid** 字段。
   把角色放在可通行的起始格上。
3. 在脚本里设置障碍和目标。默认每格代价为 1，设为 0 表示阻挡。正数越大越不愿通过该格。

```csharp
var agent = GetComponent<NavMeshAgent2D>()!;
var floor = (NavigationGrid2D)agent.Grid!;
floor.SetWalkable(3, 1, false);
floor.SetMoveCost(2, 1, 5);
bool reachable = agent.SetDestination(floor.GetCellCenterWorld(6, 1));
```

使用 `floor.SetWalkable(3, 1, true)` 恢复默认代价。**Auto Repath** 会在路径受阻时重新规划，
暂时无法通过时停下，并在网格变化后重试。**Allow Diagonal** 默认关闭，开启后斜向移动需要两侧都能通行。
矩形和等距地图默认四邻接，开启斜向后为八邻接。**Hexagon** 布局始终使用六邻接，
包括沿同一轴移动一格，以及轴坐标偏移 `(+1, -1)` 或 `(-1, +1)`，六种方向按同一距离计费。

追踪移动目标时可反复调用 `SetDestination`。目标仍在原格、角色仍在当前路径段、
网格与寻路设置均未变化时，只更新最后一段和剩余距离，保留物理阻挡与绕行进度。
目标跨格、角色离开路径段或地图变化后，再次设置目标会重新规划。
`floor.GetPathSearchCount()` 记录该地图所有代理和查询实际执行 A* 的累计次数。
起终点位于同一可通行格时直接返回该格，无需搜索。

## 使用 Tilemap 或自定义数据

已有 Tilemap 时，将地面图层直接拖进角色的 **Grid**，无需额外创建 Navigation Grid 2D。
TileSet 的 **Move Cost** 决定每格代价，空格不可走。旧版 `agent.Tilemap` 赋值仍可使用。
脚本创建的二维数组也可以实现 `IGridData2D`，为有限范围内每格返回通行成本，范围外返回 0。
自定义场景组件可继承 `GridLayer2D`，局部编辑后调用 `NotifyNavigationChanged(min, max)`（包含两端），整图变化调用 `MarkGridChanged()`。
地面 Tilemap 可指定对齐的 **Obstacle Tilemap**。墙层被占用的格子会挡路。

```csharp
var path = new System.Collections.Generic.List<XEngine.Vector.Int2>();
bool found = agent.Grid!.CalculatePath(new(0, 0), new(6, 1), path);
```

结果含起点和终点。不可达时返回 false 并清空列表。重复查询可复用同一个列表。

## 让角色跟着路径走，并被墙挡住

给 **NavMesh Agent 2D** 所在物体添加 **Physics 2D → Character Controller 2D**。
控制器需要一个运动学刚体，会使用已有的实体碰撞体。在启用时找不到实体碰撞体就会补一个胶囊。
对于一格宽的过道，请把碰撞体的宽和高都调到小于格子尺寸，留出 Skin Width。
设置目标的代码不变。**Use Character Controller** 默认开启，角色会在固定步中按俯视模式沿 XY 平面移动，保留 Z。
此时让 Agent 负责移动，避免另一个脚本在同一步又调用 Move。没有控制器或关闭此选项时，仍由 Update 移动 Transform。

切换到手动移动时先设置 `agent.IsStopped = true` 暂停，或用 `agent.ResetPath()` 清除路径，
再让角色控制器执行 `Move`。Animator2D 会读取最新提交者的实际位移。
每次物理更新后，`controller.HasMoveThisStep` 表示本步是否调用过移动方法，包括零位移。
没有新物理步时，渲染帧沿用上一次采样。有新物理步但未移动时，动画切回待机。
到达后可从 `agent.LastMoveVelocity` 读取最后一段非零位移对应的速度，用于保持朝向。

- 用 `agent.IsBlocked` 和 `agent.LastHit.Collider` 判断下一段被什么挡住。被挡住时目标保留，Velocity 根据实际位移计算。
- 开启 **Auto Repath** 后，遇到地图以外的障碍会尝试绕开当前被挡的路径格。
  每个 Agent 单独记住这些格子，最多 16 个。重算间隔由 **Repath Interval** 控制，默认 0.25 秒。
  没有绕路时会保留原路线等待障碍移开。关闭 **Auto Repath** 仍会检测物理阻挡。
- 物理检测负责沿路径扫掠真实形状。平台跳跃需要单独定义轨迹与通行规则。

## 窄门和动态避障

| 场景 | 操作 |
| --- | --- |
| 角色有碰撞体 | 保持 **Auto Detect Size**。同一物体上启用的非触发圆、框和胶囊会按缩放、偏心和控制器的 Skin Width 估算半径。选中角色可看半径和剩余路线。 |
| 手调体积 | 设置正数 **Radius**，单位为世界单位，覆盖自动值。宽 1 的门可以通过半径 0.45 的角色，半径 0.55 需要绕路。等距等斜交网格会保守检查角落。 |
| 多个角色相遇 | 在各角色上打开 **Avoidance Enabled**。无可用碰撞体时默认半径 0.25。默认只考虑同一图层 3 个世界单位内最近的 8 个邻居。**Avoidance Priority** 越小越优先。 |
| 门、推箱子 | 给物体加 **AI → NavMesh Obstacle 2D**，拖入地面到 **Grid**，可选 Box 或 Circle。保持 **Carving**，路径会避开它的实际位置。关闭或移动组件可恢复原区域。 |
| 短暂经过的障碍 | 关闭障碍的 **Carving**，角色会局部转向或等待。路径查询忽略这种障碍。 |

角色启用时可以使用父级的可行走图层，障碍也可以放在地面图层下自动关联。代码改动障碍后若需立即查询，同步调用 `obstacle.Refresh()`。
`NeighborDistance` 最多 32 个世界单位，`MaxNeighbors` 最多 32，`TimeHorizon` 控制预判秒数，默认 0.6。
单通道没有侧向空间时，局部避让可能停住，需要游戏逻辑处理让路或换目标。碰撞体始终交给物理控制器做最后的扫掠检测。

```csharp
var agent = GetComponent<NavMeshAgent2D>()!;
agent.Radius = 0.35f;
agent.AvoidanceEnabled = true;
agent.AvoidancePriority = 25;
var floor = agent.Grid!;
Int2 goal = new(8, 3);
if (floor.IsWalkable(goal.X, goal.Y, agent.EffectiveRadius))
    agent.SetDestination(floor.GetCellCenterWorld(goal.X, goal.Y));
```

每层每帧最多安排 32 次地图变化触发的自动重算。排队时 `PathPending` 为真，角色暂停前进。
显式 `SetDestination` 和 `CalculatePath` 同步执行。局部编辑在路径范围外时保留现有路线，远处出现的新捷径需要主动请求新路线。
最近 64 次局部编辑可追溯，历史溢出、批量替换与全图修改会保守地重新检查路线。

## 复用查询缓冲区

```csharp
Span<Int2> path = stackalloc Int2[64];
int count = agent.CalculatePath(target, path);
if (count > 0)
{
    ReadOnlySpan<Int2> route = path[..count];
    // route[0] 是起点，route[^1] 是终点
}
```

`grid.CalculatePath(start, end, path, radius: .4f, allowDiagonal: true)` 也接受 Span。返回 0 表示不可达，负数的绝对值是所需格子数，容量不足时不会写入半条路径。
A* 的开放集、访问记录会在首次查询或路线规模增加时扩容，稳定规模下可重复使用。
