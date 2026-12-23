# 导航系统

导航由官方可选包 `com.xengine.ai.navigation` 提供：基于 Recast/Detour 的体素化网格
烘焙（DotRecast，Recast Navigation 的 C# 移植，已在 `THIRD_PARTY_NOTICES.md` 登记），
覆盖 NavMesh 烘焙、查询、代理（agent）与人群。包随编辑器分发，在 Package Manager 点击
Install 后挂载（见[包概览](../packages/index.md)）。引擎 Runtime 只保留几何收集接口
（见文末"引擎侧契约"）。

## 烘焙

- `NavMeshSurface`：挂在场景对象上收集场景几何、执行烘焙、可视化和导出；经
  `GameObject/AI` 菜单的 Surface 项创建（同菜单还有 Modifier、Link、Agent、Obstacle）。
- `NavMeshModifier` / `NavMeshModifierVolume`：按对象或体积忽略几何、覆盖区域类型
  （如"此楼梯是可行走区域"）。
- `NavMeshLink`：手工放置的离网格连接（跳跃、传送门、梯子）。
- 烘焙面板在 `Window/AI/Navigation`：设置代理半径/高度/爬坡角度、体素与单元格尺寸，
  一键烘焙。
- 产物是 `.navmesh` 资产（Echo 文本清单 + Detour 二进制瓦片载荷）。它与场景一起保存；
  支持瓦片缓存（`NavMeshTileCache`）增量重建大世界。

烘焙的 `.navmesh` 是 Echo 文本，可 diff、可手工检查；不要去读 `Library/cache/` 下的
二进制缓存（详见[项目结构](../getting-started/project-structure.md)）。

## 查询

静态门面 `NavMesh` 提供运行时查询：

- `CalculatePath(from, to, path)`：两点间寻路，填充 `NavMeshPath`（拐点序列）。
- `SamplePosition(pos, out hit, maxDistance)`：把任意位置吸附到最近的网格点。
- `Raycast`：沿网格的视线/阻挡检测。
- `FindClosestEdge`：最近网格边缘（用于"别走出边界"类逻辑）。

## NavMeshAgent 与人群

`NavMeshAgent` 是挂载在角色上的代理组件：

- 移动参数：`Speed`、`Acceleration`、`AngularSpeed`、`StoppingDistance`、`AutoBraking`。
- 体积与寻径：`Radius` / `Height`，`SetDestination(target)` 发起寻路，`ResetPath()` 取消；
  `RemainingDistance`、`Velocity`、`HasPath` 供逻辑查询。
- 避障：`ObstacleAvoidanceType`（从关闭到高质量档位）与 `AvoidancePriority` 决定绕行
  质量与让路优先级；`NavMeshCrowd` 批量驱动大量 agent。
- 离网格连接：`AutoTraverseOffMeshLink` 开启后自动穿越 `NavMeshLink` / `OffMeshLink`
  （可自定义跨越动画）；`NavMeshObstacle` 让移动物体（门、木箱）实时在网格上挖洞、
  触发重路径。

典型用法（先确认脚下有网格，再下发目标）：

```csharp
if (NavMesh.SamplePosition(transform.Position, out var hit, 1.5f))
    agent.SetDestination(player.Position);
```

## 离线与 live 工具

烘焙结果不依赖引擎进程也能使用：

```bash
xengine-cli nav-inspect       --project <root> --navmesh Assets/X/Demo.navmesh
xengine-cli nav-query-path    --project <root> --navmesh <path> --from 2,0,2 --to 18,0,18
xengine-cli nav-export        --project <root> --navmesh <path> --format obj --output Exports/nav.obj
xengine-cli nav-settings-patch --project <root> --navmesh <path> --agent-radius 0.4
```

`nav-inspect` 校验资产并报告 `contentHash`；`nav-query-path` 离线寻路（验证关卡是否
可达）；`nav-export` 导出 OBJ 供 DCC 检查；`nav-settings-patch` 修改烘焙参数。运行中的
编辑器里可用 live 工具驱动 `NavMeshAgent` 并截图验证（见 cli/skills 的 `navigate`）。

## 引擎侧契约

引擎 Runtime（[XEngine.Runtime.Navigation](xref:XEngine.Runtime.Navigation)）只定义
几何收集接口 `INavMeshGeometryCollector` / `INavMeshTriangleSink`：地形等内置几何按
高度图光栅化输入，而不依赖 Recast 类型。因此烘焙管线可以在包内替换实现，地形与场景
收集始终可用——这也是"运行时核心在引擎、工作流在包"的又一例（对比
[2D 套件](2d-suite.md)的组织方式）。

## 选型与常见问题

- 需要简单直线遮挡检测时用物理射线（见[物理系统](physics.md)）；需要"绕墙走"级别
  的寻路才上 NavMesh。
- 角色频繁瞬移后先 `SamplePosition` 重新挂网格，再 `SetDestination`，否则目标可能落在
  不可达区域。
- 修改了场景几何后重新烘焙受影响的瓦片即可；`contentHash` 变化的资产会在下次构建时
  重新收集。
