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

### 异步切换场景

在游戏主线程调用 `Scene.LoadSceneAsync`，传入场景的 GUID 或 `AssetRef<Scene>`。最简单的写法是 `await Scene.LoadSceneAsync(nextScene)`。旧场景会继续运行，直到新场景完成构建并激活。

需要等过场动画播放完再切换时，可以暂停激活。

```csharp
var load = Scene.LoadSceneAsync(nextScene);
load.AllowSceneActivation = false;
await PlayTransitionAsync();
load.AllowSceneActivation = true;
Scene scene = await load;
```

`Progress` 是估算值，等待激活时停在 0.9，激活成功后变为 1。等待期间可以调用 `Cancel()`。发起新请求、同步切换或卸载场景也会取消旧请求。轮询时检查 `IsDone`、`IsCanceled` 和 `Error`。使用 `await` 时，取消会抛出 `OperationCanceledException`，读取或构建失败会抛出对应异常。激活沿用 `Scene.Load` 的对象迁移和事件顺序。

支持线程的平台在后台读取和解析场景。Web 单线程构建在主线程读取。对象层级、标识和注册分帧处理。激活完成后，材质和纹理仍可继续加载。

### 每帧加载预算

`XEngine.Runtime.AssetLoadingConfig` 提供以下运行时设置。

| 属性 | 默认值 | 作用 |
| --- | --- | --- |
| `SceneLoadBudgetMilliseconds` | 8 | 每帧构建场景的时间预算，单位为毫秒 |
| `SceneLoadStepsPerFrame` | 2048 | 每帧最多处理的对象创建、标识恢复和注册步骤总数 |
| `TextureUploadBudgetMilliseconds` | 2 | 异步加载的 2D 纹理共享的每帧提交时间预算，单位为毫秒 |
| `TextureUploadBytesPerFrame` | 4 MiB | 异步加载的 2D 纹理共享的每帧字节预算 |
| `PreloadDependencies` | 开 | 异步加载时自动发现资源引用 |
| `DependencyRequestsPerFrame` | 8 | 每帧最多放入加载队列的预加载请求数 |
| `PredecodeSceneVideos` | 开 | 提前准备勾选 Play On Awake 的视频 |
| `WarmupSceneShaders` | 开 | 从异步场景收集材质和网格组合 |
| `ShaderWarmupBudgetMilliseconds` | 1 | 主线程每帧预热的软预算，最多处理一个 Pass，设为 0 关闭 |
| `CacheBudgetBytes` | 512 MiB | 资源缓存软上限，设为 0 关闭超限回收 |
| `CacheEvictionsPerFrame` | 4 | 超限时每帧最多回收的资源数 |

场景构建达到时间或步数上限就暂停。引擎取目标帧间隔的三分之二，扣除本帧已用的模拟时间，再与 `SceneLoadBudgetMilliseconds` 取较小值。未限帧时按 60 FPS 计算预算。即使预算用尽，每帧也会推进一个构建步骤。

支持多线程的平台在后台读取并校验内置资源流中的包，CRC 和文件哈希共用一次遍历。调度器在操作之间检查 `XEngine.Runtime.AssetBundles.AsyncOperationSystem.MaxTimeSlice`，默认 2 毫秒。超时后在下一次调度中继续。显式同步加载仍会等到操作完成。

在 Player 中，后台加载纹理时，主线程可以同时读取其他 GUID 的资源。相同 GUID 的并发请求会等待正在进行的加载，并复用成功缓存的实例。访问同一个压缩包的共享文件流时仍需排队，编辑器导入也保留原有顺序。自定义 `AssetBackendBase` 仅在不同资源可以安全并行读取和反序列化时才应将 `SupportsConcurrentLoads` 设为 `true`。

Metal 上的非压缩 2D 纹理分行上传。复制和后续绘制使用同一条命令队列，CPU 提交下一批像素时无需逐批等待 GPU 完成复制。

开启异步资源加载后，`AssetRef<Texture2D>.Res` 在上传期间返回 `null`。渲染管线会等待已指定的材质、着色器和纹理就绪，未指定的贴图槽仍可使用默认值。直接持有纹理时可检查 `IsReadyForRendering`。显式调用 `EnsureLoaded()` 或 `AssetDatabase.Get` 会同步完成该纹理的剩余上传。运行时调用 `SetData` 仍然立即提交。

时间预算在步骤之间检查。单个对象的反序列化、整行像素、压缩纹理的单个 mip 层和最终激活回调都可能超过预算。请避免在 `OnEnable` 中执行耗时的同步工作。

### 自动预加载和预热

启用异步资源加载时，场景构建和后续流式反序列化会收集 `AssetRef<T>`，包括网格、材质、Shader、纹理、Sprite、字体、音频和动画。相同 GUID 共用请求。引擎跳过场景、预制体和任意脚本对象。预加载按需推进，不会阻止场景激活。动态拼接路径或运行时生成的资源需要由游戏指定。

在支持视频的构建中，自动播放组件会在场景激活前开始解码，内部纹理可提前缓存首帧。共享渲染目标等到播放才写入。手动播放时可以在过场前调用以下代码。

```csharp
await player.PrepareAsync();
if (player.IsReady) player.Play();
```

网格和蒙皮网格会预热材质变体及匹配的图形管线，Sprite 和粒子会预热已指定材质的变体。自动预热优先使用最近的标准相机颜色目标。自定义管线可在主线程调用 `ShaderWarmup.Request(material, mesh, target)`。省略目标时使用交换链，省略网格时只预热 Shader。关键字、顶点布局、渲染状态或目标格式改变后，首次绘制仍可能需要创建新管线。单个 Pass 的编译时间可能超过预算。

### 缓存和卡顿诊断

缓存按入库时的纹理、网格和音频等有效载荷估算，每秒检查一次。超限时先回收最久未访问的资源，目标为预算的 90%。锁定、最近两秒内使用和仍在上传的资源会保留。显存对齐、驱动开销和解码临时缓冲不计入估算。需要长期持有的资源可以调用 `assetRef.LockToScene(scene)`。在 Asset Database 面板查看用量和回收次数，也可读取 `AssetDatabase.Current` 的 `EstimatedCacheBytes` 和 `BudgetEvictions`。

Profiler 会显示最近一次慢帧的 CPU 计时、扣除子调用后最耗时的区段，以及耗时至少 1 毫秒的最慢脚本回调。默认阈值约为 33.3 毫秒。主线程可以读取最近 64 条记录。

```csharp
using XEngine.Runtime.Profiling;

FrameStutterDiagnostics.ThresholdMilliseconds = 25;
if (FrameStutterDiagnostics.Count > 0)
{
    var slow = FrameStutterDiagnostics.Get();
    Debug.Log($"Frame {slow.Frame}  {slow.Operation}  {slow.SelfMilliseconds:F1} ms");
}
```

统计范围是主线程已标记的区段。游戏代码可通过 `ProfilerMarker.Auto()` 增加区段。GPU 执行时间和未标记的帧间等待不计入。设 `TrackScripts = false` 可关闭回调计时，阈值设为 0 可关闭慢帧记录。

## 与编辑器的分工

编辑器里对场景的每一次增删改都会写回 `.scene` 文本并记录到操作日志（author/intent/delta），
Play 模式中的改动则不落盘。离线批处理可用 `xengine-cli scene-hierarchy`（读取）与
`scene-object-patch`（打补丁）完成，详见[xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)；
复用对象结构请用[预制体](prefab.md)。
