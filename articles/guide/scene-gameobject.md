# 场景与 GameObject

XEngine 用组件模式组织世界：[GameObject](xref:XEngine.Runtime.GameObject) 是容器，
[Transform](xref:XEngine.Vector.Transform) 描述层级变换，
[MonoBehaviour](xref:XEngine.Runtime.MonoBehaviour) 的派生类承载行为。场景以 `.scene`
文本资产保存在 `Assets/` 下（Echo 格式，见[项目结构](../getting-started/project-structure.md)），
编辑操作对应 [Hierarchy](../editor/hierarchy.md) 与 [Inspector](../editor/inspector.md) 两个窗口。

## GameObject

每个 GameObject 都有：

- **Name** 与全局唯一的 **Identifier**（GUID）——序列化、补丁与 AI 工具都以 Identifier 寻址；
- **Enabled** / **EnabledInHierarchy**——自身开关与"父链上全部启用"的有效开关；
- **Tag** 与 **Layer**——按名称比较的标签与整型层（见下文"标签与层"）；
- **IsStatic**——静态标记，参与静态合批与光照烘焙收集；
- **HideFlags**——控制对象是否保存、是否在层级里显示。

父子关系构成一棵树：`SetParent(parent, worldPositionStays)` 挂接子节点（可选择保持世界变换），
`Children` 列出直接子节点，`ChildCount`、`GetSiblingIndex` / `SetSiblingIndex` 管理排序，
`GetChildrenDeep` 深度遍历。查找 API：`Find`（按名）、`FindGameObjectWithTag` /
`FindGameObjectsWithTag`（按标签）、`FindChildByIdentifier`（按 GUID）、`IsChildOf` /
`IsParentOf`。

## Transform

Transform 由 GameObject 自动携带（UI 对象可再叠一个 `RectTransform`）：

- 局部空间：`LocalPosition` / `LocalRotation` / `LocalScale` / `LocalEulerAngles`；
- 世界空间：`Position` / `Rotation` / `EulerAngles` / `LossyScale`；
- 方向：`Right` / `Up` / `Forward`；矩阵：`LocalToWorldMatrix` / `WorldToLocalMatrix`；
- 工具：`Translate`、`SetLocalTransform`、`Find`（按路径找子变换）、`DeepFind`（按名递归找）。

每次修改会推进 `Version` 计数——渲染合批与静态批处理用它检测脏变换。

## 组件

组件是继承 `MonoBehaviour` 的 C# 类，公有字段会自动出现在 Inspector 并序列化到场景里：

```csharp
var cube = new GameObject("Cube");          // 构造即带 Transform
scene.Add(cube);                             // 加入场景后生命周期才会运转
cube.AddComponent<MeshRenderer>();
var spin = cube.AddComponent<Spinner>();     // 你自己的脚本
spin.DegreesPerSecond = 90f;

cube.GetComponent<MeshRenderer>();
cube.GetComponentsInChildren<Animator>(includeInactive: false);
cube.GetComponentInParent<Rigidbody3D>();
cube.TryGetComponent<Camera>(out var cam);
```

`AddComponent` / `RemoveComponent` / `GetComponent` 系列（含 InParent / InChildren /
批量与 `TryGetComponent`）覆盖全部日常查询；每个组件同样有 GUID
（`MonoBehaviour.Identifier`），支持精确寻址。

## 生命周期

按顺序触发，全部是可覆写的虚方法：

| 方法 | 时机 |
|---|---|
| `OnAddedToScene` | 加入场景 |
| `OnEnable` / `OnDisable` | 有效开关切换 |
| `Start` | 首次 Update 前，仅一次 |
| `FixedUpdate` | 固定步长物理步 |
| `Update` | 每帧 |
| `LateUpdate` | Update 之后（当前实现紧跟 Update 触发） |
| `OnRenderCollect` | 相机收集渲染物与光源时 |
| `DrawGizmos` / `DrawGizmosSelected` | 编辑器视图辅助线 |
| `OnGui` | 编辑器即时 UI |
| `OnRemovedFromScene` / `OnDispose` | 移出场景 / 销毁 |

游戏回调（Start / Update / FixedUpdate / LateUpdate）只在运行模式执行；给组件加
`[ExecuteAlways]` 可让编辑器也驱动它（配合 `ShouldExecuteGameplay` 门控）。物理与触发器
回调见[物理系统](physics.md)，协程用 [XTask](../scripting/xtask.md) 编写。

## 标签与层

- **Tag**：字符串标签，`CompareTag` 比较，`FindGameObjectWithTag` 查询；工程标签在
  Tag/Layer 设置中管理（见[偏好与设置](../editor/preferences-and-settings.md)）。
- **Layer**：`LayerMask` 位掩码，用于相机 `CullingMask` 过滤与物理查询过滤。
- **RenderingLayerMask**：独立的 8 个命名位（Default、Layer1…Layer7），作用在
  光源、渲染器与贴花投影器上，决定"哪个光/贴花影响哪个物体"——与 GameObject 的
  Layer、相机剔除互不相干，默认全部置 1（不影响光照结果）。

## 场景与环境

`Scene`（`XEngine.Runtime.Resources.Scene`）持有根对象集合、物理世界
（`Physics` / `Physics2D`）与一整套环境状态：

- **天空**：程序化天空、纯色、渐变或自定义天空盒材质（`Skybox`）；
- **环境光**：均匀或半球（天/地双色）（`Ambient`）；
- **雾**：线性 / 指数雾，以及带高度衰减、方向透射的高度雾（`Fog` / `HeightFog`）；
- **全局光照**：方法、追踪模式、质量档位等（`Gi`，详见[光照与全局光照](lighting-gi.md)）；
- **烘焙光照**：光照贴图图集、ShadowMask、光照探针 SH（`BakedLighting`）。

场景生命周期由静态方法驱动：

```csharp
Scene.Load(myScene);        // 卸载旧场景并启用新场景
Scene.Current;              // 当前活动场景
Scene.DontDestroyOnLoad(go); // 跨场景迁移（随下一次 Load 带入）
Scene.Unload();             // 卸载当前场景
```

`Load` 会禁用并释放旧场景，只有标记过 `DontDestroyOnLoad` 的根对象会迁移进新场景。
`Scene.OnSceneLoaded` 事件可用于加载后的初始化。

## 与编辑器的分工

编辑器里对场景的每一次增删改都会写回 `.scene` 文本并记录到操作日志（author/intent/delta），
Play 模式中的改动则不落盘。离线批处理可用 `xengine-cli scene-hierarchy`（读取）与
`scene-object-patch`（打补丁）完成，详见[xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)；
复用对象结构请用[预制体](prefab.md)。
