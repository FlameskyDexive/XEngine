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

## 2D 物理关节

在 **Physics 2D** 菜单添加关节时会自动补齐同物体的 `Rigidbody2D`。请另外添加碰撞体以便提供形状与转动惯量。
`ConnectedBody` 留空表示连到世界，否则必须选择同一个物理世界内的另一个刚体。两端至少有一端是 Dynamic。
未激活、暂停模拟、连接自身或跨物理世界的约束不参与求解，不会自动改为世界锚点。

| 组件 | 典型用途 | 参数 |
|---|---|---|
| `DistanceJoint2D` | 定长摆杆、链节 | `Distance` 是两锚点间距（米），不是只限制最大长度的软绳 |
| `SpringJoint2D` | 弹簧 | `Distance` 为原长，`Frequency` 单位 Hz，`DampingRatio` 为阻尼比；频率为 0 时用刚性距离 |
| `HingeJoint2D` | 门、转轴 | 角限位相对于初始姿态；`MotorSpeed` 单位度/秒，正值为逆时针 |
| `SliderJoint2D` | 电梯、滑轨 | `AxisAngle` 为方向角（度），`MotorSpeed` 单位米/秒，`MaxMotorForce` 单位 N |
| `FixedJoint2D` | 可断裂连接 | 保持锚点重合和初始相对角度 |
| `WheelJoint2D` | 驱动轮和悬挂 | 默认沿 Y 轴，行程以米为单位；马达速度为度/秒，最大扭矩为 N·m |

`Anchor` 是本体局部坐标，`ConnectedAnchor` 是对端局部坐标（未指定刚体时为世界坐标）。滑轨和车轮的轴向相对于对端，
未指定对端时相对于世界 +X。铰链、滑轨、固定与车轮关节的 `AutoConfigureConnectedAnchor` 默认在绑定时将两端对齐，
不会每帧追踪本体。使用 `UseLimits` 限制行程或转角，使用 `UseMotor` 驱动马达。两端默认互不碰撞，
可在运行时修改 `EnableCollision`。参数在下一个固定步生效。

**试做摆锤**：将带 `BoxCollider2D` 的物体放在 `(0, -2, 0)`，添加 `DistanceJoint2D`，保留世界锚点 `(0, 0)`。
点 **Use Current Distance** 将长度设为 2 米。在脚本的 `Start` 中设置 `GetComponent<Rigidbody2D>()!.LinearVelocity = new(2, 0);`，
运行后摆锤会围绕原点摆动。用 **Edit Anchors** 拖动蓝色本体端或橙色连接端；重合时按住 Shift 拖连接端，
这会切换到手动锚点。Ctrl 使用移动吸附，Esc 取消本次拖动，完成后可撤销和重做。

**断裂**：`BreakForce`（N）和 `BreakTorque`（N·m）各自小于等于 0 时不检查该项。Box2D 子步达到任意已启用阈值后，
关节解除约束，标记 `IsBroken`，并在求解结束后向本体上启用的脚本发送一次 `OnJointBreak2D(Joint2D joint)`。
`ReactionForce` 和 `ReactionTorque` 来自最后一个子步，不是触发断裂的峰值。关节组件会保留；
调用 `Repair()` 或在运行时点击 **Repair Joint**，下一固定步会重新绑定。若负载仍超限，可能再次断裂。

运行时在 **Window → Analysis → Rendering Debugger → Physics 2D** 分别打开形状、关节和接触点与法线，
在 Scene 视图查看。面板同时显示刚体、独立静态碰撞体、关节、接触及传感器重叠数量。Profiler 的 `Physics2D.Joints`
统计本次物理步有效关节数。没有物理世界的场景不会因打开调试器而初始化 Box2D。

## 2D 角色移动

在角色物体上添加 **Physics 2D → Character Controller 2D**。控制器把同物体的
`Rigidbody2D` 设为运动学并锁定旋转，复用挂在该刚体上的实体形状。若没有实体碰撞体，启用时会补一个
`CapsuleCollider2D`。定制尺寸时可先添加盒形、圆形或胶囊碰撞体。请由同一个脚本或寻路组件负责移动。

```csharp
private readonly RaycastHit2D[] hits = new RaycastHit2D[4];
private CharacterController2D motor = null!;

public override void OnEnable() => motor = GetComponent<CharacterController2D>()!;

public override void FixedUpdate()
{
    motor.Velocity.X = 3;
    motor.Velocity.Y -= 20 * Time.FixedDeltaTime;
    if (motor.MoveAndSlide(hits))
    {
        ReadOnlySpan<RaycastHit2D> contacts = hits.AsSpan(0, motor.LastSlide.ResultsWritten);
        // 按发生顺序处理本次滑动碰到的表面
    }
}
```

- `Velocity` 的单位是每秒世界单位。平台模式由脚本施加重力和起跳速度。用 `IsGrounded`、
  `GroundNormal`、`IsOnWall`、`IsOnCeiling` 判断落地、坡面和碰撞。
  `SlopeLimit` 用角度表示，`FloorSnapLength` 控制下坡时保持接地的距离。起跳时会解除吸附。
  `FollowMovingPlatforms` 跟随脚下的平台。调用 `DropThrough()` 后继续给向下速度，可穿过单向平台，实心砖仍阻挡角色。
- 俯视游戏选择 **Top Down**。使用 `Move(displacement)` 滑动或
  `MoveAndCollide(displacement, out hit)` 在首次碰撞时停下，参数均为本次位移。
  已有刚体可使用 `Rigidbody2D.Slide(velocity, dt, settings, hits)`。
- 安装 **2D Navigation** 后，同物体的 `NavMeshAgent2D` 会自动使用控制器。
  继续调用 `SetDestination` 即可。用 `IsBlocked` 和 `LastHit` 查看阻挡。没有控制器的旧场景保留原来的移动行为。
- `RaycastHit2D` 和 `ContactPoint2D` 含托管引用，建议复用数组并传入 Span，按返回的写入数量读取。
  缓冲区短只会截断记录，不影响角色滑动。首次使用、形状增加或结果集增大时，内部容器可能扩容。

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

脚本还可重写 `OnCollisionEnter2D(Collision2D collision)` 和 `OnTriggerEnter2D(Collider2D other)`，
以及对应的 Stay、Exit。物理步产生的事件会发送到碰撞体与所属刚体物体上启用的脚本。
`collision.Collider` 是自身，`collision.OtherCollider` 是对方，法线指向自身。
运动学角色在接触前留有 Skin Width，判断扫掠阻挡请使用 `LastSlide`。

## 物理查询

3D（`Physics` 门面，均可带 `LayerMask` 与 `QueryTriggerInteraction`）：

- `Raycast` / `RaycastAll` / `Linecast`：射线与线段检测，结果 `RaycastHit`。
- 形状扫描：`SphereCast` / `BoxCast` / `CapsuleCast`（含 `All` 版本），结果
  `ShapeCastHit`。
- `ClosestPoint`：到最近碰撞体的查询。

2D（`Physics2D` 门面）：`Raycast`、`RaycastNonAlloc`（写入 `Span<RaycastHit2D>`，零
分配）、`Linecast` 等。查询默认不命中触发器，可用 `QueriesHitTriggers` 全局开关；
`AutoSyncTransforms` 控制查询前是否同步位移，`SyncTransforms()` 手动同步。

使用 `Collider2D.Cast` 投射单个碰撞体，或用 `Rigidbody2D.Cast` 一次投射所属形状。
`Physics2D.CapsuleCast` 的 size 是完整宽高。射线、线段、盒形、圆形和胶囊投射都支持
`ContactFilter2D` 配合 `Span<RaycastHit2D>`，按距离从近到远返回。默认构造的过滤器排除触发器，
`ContactFilter2D.NoFilter` 包含触发器。可用 `SetLayerMask`、`SetDepth` 和 `SetNormalAngle` 限定目标。

`ClosestPoint` 查询最近点，`Physics2D.Distance(a, b)` 返回有符号间距，重叠时为负。
`IsTouching`、`IsTouchingLayers`、`GetContacts` 读取最近物理步的接触。触发器没有接触点。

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
