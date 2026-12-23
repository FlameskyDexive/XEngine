# 物理系统（2D/3D）

每个场景同时拥有一个 2D 物理世界与一个 3D 物理世界：2D 由 Box2D（Box2D.NET 绑定）驱动，
3D 由 Jitter2 驱动，两者都在 `THIRD_PARTY_NOTICES.md` 登记。 gameplay 脚本面对的是
引擎自己的组件与门面 API——[Physics](xref:XEngine.Runtime.Physics) 与
[Physics2D](xref:XEngine.Runtime.Physics2D) 分别转发到当前场景的
`PhysicsWorld` / `PhysicsWorld2D`；多场景、测试或工具代码建议直接持有场景实例上的世界
对象。约定 1 引擎单位 = 1 米。

## 刚体与碰撞体

3D 侧组件（[API 参考 · 刚体](xref:XEngine.Runtime.Rigidbody3D)）：

- [Rigidbody3D](xref:XEngine.Runtime.Rigidbody3D)：`UseGravity`、`IsKinematic`、
  `Mass`、线性/角阻尼与休眠阈值；`AddForce` / `AddTorque`（`ForceMode`）施力，
  `MovePosition` / `MoveRotation` 运动学移动，支持插值与碰撞检测模式选择。
- 碰撞体：[BoxCollider](xref:XEngine.Runtime.BoxCollider)、
  [SphereCollider](xref:XEngine.Runtime.SphereCollider)、
  [CapsuleCollider](xref:XEngine.Runtime.CapsuleCollider)、
  [CylinderCollider](xref:XEngine.Runtime.CylinderCollider)、
  [ConeCollider](xref:XEngine.Runtime.ConeCollider)、
  [MeshCollider](xref:XEngine.Runtime.MeshCollider)（可由烘焙网格生成）。
- 角色与载具：[CharacterController](xref:XEngine.Runtime.CharacterController)（胶囊
  推进 + 地面/斜坡判定，回调 `OnControllerColliderHit`）、
  [WheelCollider](xref:XEngine.Runtime.WheelCollider)。
- 无刚体的触发区域：[TriggerVolume](xref:XEngine.Runtime.TriggerVolume)。

2D 侧对应 [Rigidbody2D](xref:XEngine.Runtime.Rigidbody2D)（`AddForce` /
`AddForceAtPosition` / `AddTorque`、`MovePosition` / `MoveRotation` / `Teleport`，
`ForceMode2D`），碰撞体家族为
[BoxCollider2D](xref:XEngine.Runtime.BoxCollider2D)、
[CircleCollider2D](xref:XEngine.Runtime.CircleCollider2D)、
[CapsuleCollider2D](xref:XEngine.Runtime.CapsuleCollider2D)、
[EdgeCollider2D](xref:XEngine.Runtime.EdgeCollider2D)、
[PolygonCollider2D](xref:XEngine.Runtime.PolygonCollider2D)（内置凹多边形分解）与
[CompositeCollider2D](xref:XEngine.Runtime.CompositeCollider2D)。两侧都有
`PhysicsMaterial`（摩擦/弹性），`PlatformEffector2D` 实现单向平台（在求解器 PreSolve
阶段拦截，零分配）。

## 触发与碰撞事件

3D 侧在 `MonoBehaviour` 上重写虚方法（每步物理后按 Enter/Stay/Exit 相位派发）：

```csharp
public override void OnTriggerEnter(Collider other) { /* 进入触发器 */ }
public override void OnCollisionEnter(Collision collision) { /* 碰撞开始，含接触点 */ }
```

`Rigidbody3D` 还暴露 C# 事件 `BeginCollide` / `EndCollide`（携带接触信息）。2D 侧的
`Collider2D` 暴露事件：`CollisionEnter` / `CollisionStay` / `CollisionExit` 与
`TriggerEnter` / `TriggerStay` / `TriggerExit`（参数为 `Collision2D`）。事件目标失效
（对象销毁、跨场景）时派发会被安全跳过。

## 物理查询

3D（`Physics` 门面，均可带 `LayerMask` 与 `QueryTriggerInteraction`）：

- `Raycast` / `RaycastAll` / `Linecast`：射线与线段检测，结果 `RaycastHit`。
- 形状扫描：`SphereCast` / `BoxCast` / `CapsuleCast`（含 `All` 版本），结果
  `ShapeCastHit`。
- `ClosestPoint`：到最近碰撞体的查询。

2D（`Physics2D` 门面）：`Raycast`、`RaycastNonAlloc`（写入 `Span<RaycastHit2D>`，零
分配）、`Linecast` 等。查询默认不命中触发器，可用 `QueriesHitTriggers` 全局开关；
`AutoSyncTransforms` 控制查询前是否同步位移，`SyncTransforms()` 手动同步。

## 碰撞矩阵与过滤

- 层级碰撞矩阵（`CollisionMatrix`）按 Layer 决定哪些层互撞；`LayerFilter` 提供查询
  期过滤。
- `Physics.IgnoreCollisionBetween(a, b)` 让一对刚体永不互撞（如玩家与所乘载具），作用
  域限于它们所在的物理世界，不跨场景泄漏。
- `BounceThreshold`、默认材质等世界参数在工程设置与运行时均可调。

## 步进与多线程

物理在固定步长下推进（与帧率解耦），刚体支持渲染插值消除抖动。3D 世界支持两种线程
模型：`Regular`（步进时创建/销毁工作线程）与 `Persistent`（常驻线程换取空闲期更低
延迟）。位移后未同步的变换会在下一步前自动修正，保证事件与查询的一致性。

## 地形与静态几何

大型静态网格可烘焙为物理网格（`BakedPhysicsMesh`）加速命中；地形经高度图代理
（`TerrainHeightmapProxy`）直接参与 2D/3D 检测，无需生成网格碰撞体。

## 调试

物理调试器（`PhysicsDebugger`）与编辑器 Gizmos 可视化所有碰撞体形状；2D 世界会把实时
形状画进调试视图。排查"为什么没撞上"时，先确认两对象层级在碰撞矩阵中互撞、触发器
查询开关符合预期，再用 Gizmos 检查碰撞体尺寸是否与视觉一致。
