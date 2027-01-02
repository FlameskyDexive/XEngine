# GameObject 联机运行时设计文档（Design Spec）

> **状态**：设计定稿（待按里程碑实现）
> **范围**：面向 `GameObject` / `MonoBehaviour` 项目的权威服务端联机运行时（连接管理、网络对象生命周期、RPC 与持续状态复制）
> **相关模块**：[`XEngine.Runtime/Networking/`](README.md)、`ThirdParty/Wicked/`、`Packages/com.xengine.ecs.netcode/`

---

## 1. 目标与边界

本设计定义普通 `GameObject` 工程如何：

1. 启动服务端、客户端（及后续 Host 模式），完成鉴权、心跳与断开清理。
2. 分配全局唯一网络对象 ID，完成网络对象的生成（Spawn）、销毁（Despawn）、所有权（Ownership）转移与权限校验。
3. 在同一套主循环里区分**一次性远程调用（RPC / Command）**与**持续状态复制（NetworkVariable / SyncVar）**。
4. 以**一台服务端 + 两个客户端**的最小场景完成设计验证（覆盖中途加入、断线清理与重新连接后的状态恢复）。

本文不涉及 Relay / Lobby / Matchmaker 托管后端实现，也不要求业务强制接入 ECS。

---

## 2. 现状评估与分层职责

### 2.1 `ThirdParty/Wicked` 复用评估

`ThirdParty/Wicked` 已提供成熟的权威 C/S 语义、观察域（`Map.Observers`）、IL 织入 RPC（`[EntityCommand]` / `[EntityRpc]` / `[MapRpc]` / `[StaticCommand]` / `[StaticRpc]`）、`RpcPromise<T>`、`SyncVar<T>` / `SyncVarInterpolated`、时间同步（Ping/Pong EMA RTT）与鉴权钩子。

**结论：复用 Wicked 的协议语义、观察域模型与 `IServerTransport` / `IClientTransport` 抽象，通过独立可选包 `com.xengine.netcode` 封装为 `GameObject` 组件层；不直接将 `XEngine.Wicked` 硬挂入 `XEngine.Runtime.csproj`。**

原因在于当前代码核查到的 5 项硬约束：

| # | 现状约束（已在源码核实） | 设计对策 |
| :--- | :--- | :--- |
| 1 | `Server` / `Client` 为进程级静态单例，不支持同进程 Host Mode | 阶段 1 采用独立 Server 进程或 `InMemoryTransport` 测试；阶段 2 将 Wicked 重构为实例化的 `WickedServer` / `WickedClient` 后开放 `StartHostAsync()` |
| 2 | `XEngine.Wicked.Weaver` 为 `net8.0` + `Mono.Cecil 0.11.6` 构建后 IL 织入工具（`build/XEngine.Wicked.targets`，`AfterTargets="Build"`） | 避免在 `XEngine.Runtime` 引入构建后重写链路；在可选包内先接入显式织入验证，中长期评估 Roslyn Source Generator 替代以适配编辑器热重载与多平台 AOT |
| 3 | `NetworkEntity.DiscoverSyncVars()` 与实体/地图类型发现依赖运行时反射与程序集扫描（且 `DiscoverSyncVars` 使用了 LINQ） | 在适配层引入静态注册表 / 源生成元数据表，热点路径零 LINQ、零反射；NativeAOT 下通过注册表根保活 |
| 4 | `TcpServerTransport` / `TcpClientTransport` 使用 **4 字节小端** `int32` 长度前缀，而 `XEngine.Runtime.Networking.LengthPrefixedFrameWriter` 使用 **4 字节大端** | 传输适配层显式声明线协议帧格式，桥接层内统一做字节序转换（绝不混用） |
| 5 | `XEngine.Wicked` 内部未接 `XTask` 主线程回调与 `Application.Quitting` 会话清理 | 由适配层统一接入 `XEngine.Runtime.Networking.NetworkLifecycle` 与 `XTask.Post(..., FrameTiming.Update)` |

### 2.2 三层职责划分（含 ECS 快照对比）

| 层级 | 模块位置 | 核心职责 | 不负责什么 |
| :--- | :--- | :--- | :--- |
| **1. 公共传输 API** | `XEngine.Runtime/Networking/` | `GameWebSocket` / `GameTcpClient` / `GameUdpClient`、`NetworkCapabilities`、超时/取消、退出与销毁保护、`XTask` 主线程派发 | 对象同步、RPC、预测回滚 |
| **2. 传输适配层** | `com.xengine.netcode` 传输适配器 | 实现 Wicked `IServerTransport` / `IClientTransport`（TCP、WebSocket、InMemory），负责帧边界与协议字节序转换（Web/WASM 走 WebSocket） | 游戏对象语义与权限判断 |
| **3. GameObject 联机组件层** | `com.xengine.netcode`（拟新增） | `NetworkManager`、`NetworkObject`（组件）、`NetworkBehaviour`、`NetworkVariable<T>`、`NetworkTransform`、预制体白名单、RPC/Command 校验、与 `Game.SimulationStep` 集成 | DOTS Chunk 级大规模物理快照 |
| **4. ECS 快照与预测层** | `Packages/com.xengine.ecs.netcode/` | `EcsNetcodeWorld`、`NetworkSnapshotCodec`（固定 32 字节小端快照 + 零分配 `WriteDelta`）、`SnapshotBuffer` 环缓冲，面向高频大规模实体的确定性预测与回滚 | 连接管理、鉴权、GameObject RPC |

> **关键原则**：GameObject 组件同步与 ECS 快照保持正交，可以共享同一底层传输通道或连接会话，但彼此无编译依赖，项目按需启用其一或按子系统混用。

### 2.3 构建与 AOT 兼容性验证项

| 验证项 | 风险点 | 验证动作 / 通过标准 |
| :--- | :--- | :--- |
| **Weaver 工具链版本** | `XEngine.Wicked.Weaver` 当前 target 为 `net8.0`，主工程已运行在 `net11.0` | 在目标 SDK 下验证 `BuildWeaver` 发布与 `Exec` 调用；或迁移至 `net11.0` / Roslyn Source Generator |
| **编辑器脚本热重载** | 内存编译脚本程序集时不会自动触发 NuGet `.targets` 的 `AfterTargets="Build"` | 在脚本编译管线增加显式 weave/sourcegen 阶段，并验证 PDB 保留与断点调试可用 |
| **NativeAOT（桌面 / Android）** | `DiscoverSyncVars()` 与程序集自动发现依赖反射，裁剪后字段/类型可能丢失 | 生成/登记所有 `NetworkBehaviour` 与 `NetworkVariable` 元数据；无反射路径可完成 Spawn、SyncVar 与 RPC |
| **iOS AOT** | 禁止运行时代码生成（JIT/Emit） | 全量编译期织入或源生成，真机验证连接、Spawn、SyncVar、RPC 无 `ExecutionEngineException` |
| **HarmonyOS** | 独立构建与原生 ABI / AOT 规则 | 验证传输层权限（`ohos.permission.INTERNET`）与 AOT 包内序列化链路 |
| **Web / WASM** | 不支持原生 TCP/UDP；`ClientWebSocket` 禁用自定义请求头；体积裁剪敏感 | 传输适配器自动切换为 `GameWebSocket`（`wss://`），并验证 `NetworkCapabilities.IsSupported` 降级提示 |
| **独立服务端构建** | 无图形设备/窗口与编辑器依赖 | 提供无头 `Server.Tick()` 驱动模式（`Application.IsBatchMode`），不依赖渲染后端 |
| **热点路径与 GC** | `DiscoverSyncVars` 使用 LINQ；每帧收发不应高频堆分配 | 迁移进引擎侧的代码清零 `PR0001`；复用收发缓冲与快照池，记录每帧分配字节 |

---

## 3. 公共 API 草案

### 3.1 主循环接入

```text
Game.SimulationStep:
  FixedUpdate (权威模拟步):
    1. NetworkManager.PumpIncoming()        // 拉取网络消息并校验、分派 Command / Spawn / SyncVar
    2. 执行各场景 FixedUpdate 与物理步进
    3. NetworkManager.FlushOutgoing()       // 批量收集脏 NetworkVariable 并按 SyncInterval 发送
  Update (渲染插值步):
    1. XTask.Post 排队的网络事件回调在主线程执行
    2. NetworkTransform / SyncVarInterpolated 平滑插值到显示层
Application.NotifyQuitting():
  1. 触发 OnApplicationQuit（允许脚本发送收尾通知）
  2. NetworkLifecycle 取消并释放所有底层连接，会话代际递增
```

### 3.2 `NetworkManager`（连接管理与对象生成入口）

```csharp
using System;
using XEngine.Async;
using XEngine.Runtime;
using XEngine.Runtime.Networking;
using XEngine.Runtime.Resources;

namespace XEngine.Netcode;

public enum NetworkMode : byte { Stopped = 0, Server = 1, Client = 2, Host = 3 }

public sealed class NetworkConnection
{
    public uint ClientId { get; }
    public bool IsAuthenticated { get; }
    public string? UserId { get; }
    public NetworkObject? PlayerObject { get; }
    public object? UserData { get; set; }
    public void Disconnect(string? reason = null) { /* 服务端主动断开 */ }
}

public sealed class NetworkManager : MonoBehaviour
{
    public static NetworkManager? Singleton { get; private set; }

    public NetworkMode Mode { get; }
    public uint LocalClientId { get; }
    public double ServerTime { get; }
    public double RoundTripTime { get; }
    public float TickRate { get; set; } = 30f;
    public float ConnectionTimeoutSeconds { get; set; } = 6f;

    public NetworkPrefabRegistry Prefabs { get; } // 仅白名单内 PrefabAsset GUID 可 Spawn
    public INetworkTransport? Transport { get; set; }

    // 鉴权与连接事件（全部经主线程派发，且受组件销毁与退出保护）
    public event Action<NetworkConnection, string, Action<string>, Action<string>>? OnClientAuthenticate;
    public event Action<NetworkConnection>? OnClientConnected;
    public event Action<NetworkConnection, NetworkDisconnectReason>? OnClientDisconnected;
    public event Action? OnConnectedToServer;
    public event Action<NetworkDisconnectReason>? OnDisconnectedFromServer;

    // 启停 API（均返回 XTask）
    public XTask StartServerAsync(int port, CancellationToken ct = default) => throw new NotImplementedException();
    public XTask StartClientAsync(string address, int portOrPath, string? authToken = null, CancellationToken ct = default) => throw new NotImplementedException();
    public XTask StartHostAsync(int port, string? authToken = null, CancellationToken ct = default) => throw new NotImplementedException(); // 阶段 2（Wicked 实例重构后）
    public XTask ShutdownAsync() => throw new NotImplementedException();

    // 服务端对象生命周期（客户端调用抛 InvalidOperationException）
    public NetworkObject Spawn(Guid prefabAssetId, Guid scopeId, uint ownerClientId = 0, Action<NetworkObject>? init = null) => throw new NotImplementedException();
    public void Despawn(NetworkObject networkObject, bool destroyGameObject = true) => throw new NotImplementedException();
    public void AssignPlayerObject(NetworkConnection connection, NetworkObject playerObject) => throw new NotImplementedException();
    public void TransferOwnership(NetworkObject networkObject, uint newOwnerClientId) => throw new NotImplementedException();
    public void DisconnectClient(uint clientId, string? reason = null) => throw new NotImplementedException();
}
```

### 3.3 `NetworkObject`、`NetworkBehaviour` 与 `NetworkVariable<T>`

```csharp
namespace XEngine.Netcode;

public enum NetworkWritePermission : byte { ServerOnly = 0, Owner = 1 }
public enum NetworkReadPermission  : byte { Observers = 0, Owner = 1 }

public sealed class NetworkObject : MonoBehaviour
{
    public uint NetworkId { get; internal set; }      // 0 = 未分配，服务端单调递增
    public uint OwnerClientId { get; internal set; }  // 0 = 服务端/无主，>0 = 客户端 ID
    public Guid ScopeId { get; internal set; }        // 对应 Wicked Map ID（观测作用域）
    public Guid PrefabAssetId { get; internal set; }
    public bool IsSpawned { get; internal set; }
    public bool IsServer { get; internal set; }
    public bool IsClient { get; internal set; }
    public bool IsOwner => IsClient && NetworkManager.Singleton != null
                           && OwnerClientId == NetworkManager.Singleton.LocalClientId;

    public void Despawn(bool destroyGameObject = true) { /* 仅服务端 */ }
    public void ChangeOwnership(uint newOwnerClientId) { /* 仅服务端 */ }
}

public abstract class NetworkBehaviour : MonoBehaviour
{
    public NetworkObject NetworkObject { get; internal set; } = null!;
    public uint NetworkId => NetworkObject.NetworkId;
    public bool IsServer => NetworkObject.IsServer;
    public bool IsClient => NetworkObject.IsClient;
    public bool IsOwner  => NetworkObject.IsOwner;

    public virtual void PackSpawnData(NetworkWriter writer) { }
    public virtual void UnpackSpawnData(NetworkReader reader) { }

    public virtual void OnNetworkSpawn() { }
    public virtual void OnNetworkDespawn() { }
    public virtual void OnGainedOwnership() { }
    public virtual void OnLostOwnership() { }
    public virtual void OnNetworkTick(float fixedDeltaTime) { }
}

public sealed class NetworkVariable<T>
{
    public T Value { get; set; }
    public NetworkWritePermission WritePermission { get; }
    public NetworkReadPermission ReadPermission { get; }
    public float SyncInterval { get; set; } // 秒；0 = 每 Tick 批处理发送
    public event Action<T, T>? OnValueChanged;
    public void ResetInterpolation() { }
}
```

### 3.4 ID、生成、销毁、所有权与权限契约

| 维度 | 契约规则 |
| :--- | :--- |
| **NetworkId 分配** | `uint`，`0` 保留为无效值；**仅服务端单调递增分配**（与 Wicked `NetworkEntity.NetworkId` 1:1 映射）。客户端请求携带的未知或伪造 `NetworkId` 一律丢弃并记录告警。 |
| **生成（Spawn）** | 仅服务端可调用；校验 `PrefabAssetId` 在 `NetworkPrefabRegistry` 白名单内 → 分配 `NetworkId` → 执行 `init` 回调 → 写入 `PackSpawnData` 与全量初始 `NetworkVariable` → 仅发送给 `ScopeId` 观测者（`Map.Observers`）。客户端实例化预制体、解包状态并回调 `OnNetworkSpawn()`。 |
| **销毁（Despawn）** | 仅服务端可调用；通知所有观测者 `Despawn(NetworkId)` → 双方对称触发 `OnNetworkDespawn()` → 注销对象表并销毁 `GameObject`（或仅解绑）。销毁后到达的迟到 RPC/State 一律丢弃。 |
| **所有权（Ownership）** | `OwnerClientId == 0` 表示无主/服务端控制；非 `0` 为具体客户端 `ClientId`。客户端只能通过 `OwnerClientId` 区分“无主 NPC”和“他人玩家”，不能本地篡改。`TransferOwnership` 仅服务端有效，触发旧主 `OnLostOwnership()`、新主 `OnGainedOwnership()`。 |
| **权限校验矩阵** | ① **未鉴权连接**：只允许鉴权握手，拒绝所有游戏 `Command` 与 `Spawn` 订阅；<br>② **`EntityCommand` / `ServerRpc`**：默认 `RequireOwner = true`，服务端同时校验 `sender.IsAuthenticated` 与 `entity.OwnerClientId == sender.ClientId`；`RequireOwner = false` 仅用于查询或业务自行校验；<br>③ **`NetworkVariable`**：默认 `ServerOnly`，`ReadPermission = Owner` 的私有字段（如金币/背包）仅同步给拥有者，绝不广播给其他观察者；<br>④ **`ClientRpc`**：仅服务端可发起，客户端调用本地抛出或忽略。 |

---

## 4. 操作校验与双端同步流程（1 服务端 + 2 客户端）

### 4.1 时序图

```mermaid
sequenceDiagram
    autonumber
    participant CA as "Client A (Owner)"
    participant S as "Server (Authoritative)"
    participant CB as "Client B (Observer)"

    Note over CA,CB: 阶段 1：连接、鉴权与初始同步
    CA->>S: Connect + AuthToken
    S-->>CA: AuthAccepted (ClientId=1)
    S-->>CA: Spawn(PlayerA, NetId=101, Owner=1, HP=100)
    CB->>S: Connect + AuthToken
    S-->>CB: AuthAccepted (ClientId=2)
    S-->>CB: Spawn(PlayerA, NetId=101, Owner=1, HP=100)
    S-->>CB: Spawn(PlayerB, NetId=102, Owner=2, HP=100)

    Note over CA,CB: 阶段 2：一次性 Command -> 服务端校验 -> 状态复制 + RPC
    CA->>S: EntityCommand CmdAttack(targetNetId=102) [RPC, RequireOwner=true]
    S->>S: 校验 IsAuthenticated / Owner / 冷却 / 距离 / 存活
    alt 校验失败（越权或冷却未好）
        S-->>CA: RpcError("cooldown or invalid target")
    else 校验通过
        S->>S: PlayerB.Hp.Value = 80 (标脏，进入本 Tick 批处理)
        S-->>CA: EntityRpc RpcPlayHitVfx(target=102, dmg=20) [Observers]
        S-->>CB: EntityRpc RpcPlayHitVfx(target=102, dmg=20) [Observers]
        Note over S,CB: Tick 结束批处理发送持续状态复制
        S-->>CA: SyncVarDelta(NetId=102, Hp=80) [Observers]
        S-->>CB: SyncVarDelta(NetId=102, Hp=80) [Observers]
    end
```

### 4.2 RPC 与持续状态复制的区分

| 对比维度 | 一次性 RPC（`EntityCommand` / `EntityRpc` / `RpcPromise`） | 持续状态复制（`NetworkVariable` / `SyncVar`） |
| :--- | :--- | :--- |
| **语义** | 离散事件或意图请求（攻击、开门、播放特效、弹窗提示） | 实体当前权威状态（血量、坐标、朝向、分数、阶段枚举） |
| **中途加入（Late Join）** | **不补发**历史一次性 RPC | **自动包含**在 `Spawn` 初始状态快照中 |
| **合批与限频** | 逐条按序发送 | 按 `SyncInterval` 限频，同 Tick 多次写入合并为最新值 |
| **私有可见性** | 支持 `RpcTarget.Owner` / `Player` / `ExcludeOwner` | 支持 `ReadPermission = Owner` 仅向拥有者复制 |
| **响应返回** | `RpcPromise<T>` 支持异步回包与服务端异常透传 | 单向权威推送，变更触发 `OnValueChanged(oldVal, newVal)` |

### 4.3 最小示例代码（服务端校验 + 双客户端同步）

```csharp
public sealed class CombatBehaviour : NetworkBehaviour
{
    public NetworkVariable<float> Hp = new(100f); // 持续状态：所有观察者可见
    private double _lastAttackTime;

    [EntityCommand] // Client A -> Server（RequireOwner 默认为 true）
    public RpcPromise<bool> CmdAttack(uint targetNetworkId)
    {
        // 仅在服务端执行：绝不信任客户端传来的伤害值或位置
        if (!IsServer) return false;
        double now = NetworkManager.Singleton!.ServerTime;
        if (now - _lastAttackTime < 0.5) return false;

        if (!TryFindTarget(targetNetworkId, out CombatBehaviour? target)) return false;
        if (Float3.Distance(Transform.Position, target!.Transform.Position) > 5.0f) return false;

        _lastAttackTime = now;
        const float serverDamage = 20f;
        target.Hp.Value = MathF.Max(0f, target.Hp.Value - serverDamage); // 持续状态复制

        RpcPlayHitVfx(targetNetworkId, serverDamage); // 一次性 RPC 表现
        return true;
    }

    [EntityRpc(Target = RpcTarget.Observers)]
    private void RpcPlayHitVfx(uint targetNetworkId, float damage)
    {
        // Client A 与 Client B 同步播放受击粒子/音效
    }
}
```

---

## 5. 可复现验证步骤（1 服务端 + 2 客户端）

建议先使用 `InMemoryTransport` 跑通无套接字确定性单元测试，再用本地回环（`127.0.0.1`）启动 1 个服务端 + 2 个客户端窗口/进程做端到端验收：

| 步骤 | 操作 | 预期结果（通过标准） |
| :--- | :--- | :--- |
| **1. 启动与鉴权** | 启动 Server（监听随机或固定端口 `7777`）；Client A 使用合法 token 连接；尝试用无效 token 的 Client X 连接 | Client A 通过鉴权并收到 `Spawn(NetId=101, Owner=1)`；Client X 触发拒绝回调并被断开，不接收任何 `Spawn` 数据 |
| **2. 权限校验与双端同步** | Client B 连接并获得 `NetId=102`；① Client A 攻击 `102`（合法距离）；② Client A 在冷却期再攻击；③ Client A 伪造调用非自己拥有的 `102` 的 `[EntityCommand(RequireOwner=true)]` | ① 服务端扣血并同步 `Hp=80` 到 A 与 B，双端同时播放一次 `RpcPlayHitVfx`；② 冷却期请求返回 `false`，`Hp` 不变；③ 越权请求被服务端丢弃且记录安全日志 |
| **3. 中途加入（Late Join）** | 仅 Server + Client A 在场时，将 A 移动到 `(12, 0, 5)`、动态 Spawn 一个宝箱 `NetId=200` 并开启、触发一次一次性爆炸 RPC；然后才启动 Client B 连入同一 `ScopeId` | Client B 连接后收到 A 的最新位置 `(12, 0, 5)` 及宝箱 `NetId=200` 的已开启状态；**不会**补播之前已经发生过的爆炸 RPC |
| **4. 断线清理** | ① Client A 主动调用 `ShutdownAsync()`；② 另开一局强制中断 Client A 的传输/停止心跳超过 `ConnectionTimeoutSeconds`（默认 6 s） | 两种情况下服务端均触发 `OnClientDisconnected(A)`，销毁或按策略移交 A 的玩家对象并广播 `Despawn(101)`；Client B 场景内无幽灵对象或报错，不再向已销毁对象派发回调 |
| **5. 重连与状态恢复** | Server 保留按 `UserId` 索引的会话存档（位置、HP、已开启宝箱）；Client A 携带同一 `UserId` token 重新连接 | 服务端分配新 `ClientId`，关联并恢复 A 的状态（重新 Spawn 或重绑玩家对象并同步当前房间全量快照）；Client A 恢复 `IsOwner == true` 并调用 `ResetInterpolation()`（位置瞬移到位不拉扯）；Client B 看到正确状态；旧连接残留回调被 `SessionId` 丢弃 |

---

## 6. 建议实施里程碑

| 阶段 | 内容 | 退出门槛 |
| :--- | :--- | :--- |
| **M0：传输适配** | 新建 `Packages/com.xengine.netcode`；实现 `INetworkTransport`（TCP 小端帧适配器、WebSocket 适配器、`InMemoryTransport`） | `InMemoryTransport` 与本地回环跑通 1 S + 2 C 收发与断线测试 |
| **M1：核心组件层** | 接入 Wicked 协议并封装 `NetworkManager` / `NetworkObject` / `NetworkBehaviour` / `NetworkVariable<T>` / `NetworkTransform` | 第 5 节全部 5 步验证通过 |
| **M2：Host 与工具** | 重构静态 `Server`/`Client` 为实例会话（支持 `StartHostAsync`）；补齐编辑器检视器与多实例联调工具 | 编辑器内一键启动 Host + Client 联调 |
| **M3：AOT 与跨平台** | 评估并推进 Roslyn Source Generator 替代 `Mono.Cecil` 后置织入；完成 Desktop / Android / iOS / HarmonyOS / Web 与无头 Dedicated Server 构建验收 | 通过第 2.3 节全部构建与 AOT 检查项 |
