# 地址化加载与内容更新

[设计提案 #70](https://github.com/FlameskyDexive/XEngine/issues/70) · 基于现有 [AssetBundle](assetbundles.md)。
游戏以 `live` 包里的 `ui/welcome` 读取欢迎语。v1 随应用发布，v2 只改文字。
**先在独立包中验证 v2，最后再把新请求切到 v2。** 下载失败时，画面上的文字和新请求都继续使用 v1。

`AddressablePackage` 管理清单、差异下载、版本切换和离线恢复。`Tools/validate_addressable_updates.cs`
用本地文件模拟 CDN，可以直接验证这套运行时 API。

## 1. 从资源生成地址

在 **Window → AssetBundles → Bundle Collector** 中配置以下规则，保存到
`ProjectSettings/AssetBundles.yaml`。准备两个文本资源，`Assets/Live/UI/Welcome.bytes`
内容为 `v1`，`Assets/Live/Common/Welcome.bytes` 内容为 `unchanged`。

| 层级 | 配置 | 结果 |
|---|---|---|
| Package | `live`，开启 Enable Addressable 和 Location To Lower | 本例有意统一为小写，原大小写会丢失 |
| Group | 启用 `Boot`，Asset Tags 填 `startup` | 两个资源都能按 `startup` 查到 |
| Collector | `Assets/Live`，`MainAssets`，`ByPath`，`PackSeparately`，标签 `copy` | 去掉收集根和扩展名，得到 `ui/welcome`、`common/welcome`，各占一个 bundle |

**内容目录**就是某个包、某个版本的 `PackageManifest`。其中 `ManifestAsset` 记录地址、
源路径、资产 GUID、合并去重的标签，以及指向 `BundleList` 的 `BundleId`。
`GetAllAssetDependencies(entry)` 给出加载它所需的全部 bundle。表下标只在当前目录有效。

- **地址**供业务代码使用。同包内按 `OrdinalIgnoreCase` 查找，即使关闭小写转换也不能靠大小写区分。
  改用 `ByFileName` 会让两个不同 GUID 同名。收集预览的 `AddressErrors` 会列出两条路径，
  构建失败，改回 `ByPath` 或重命名后重新构建。外部清单的索引遇到重名会记错并保留首项，
  发布前和启用前都应拒绝这样的清单。
- **资产 GUID**来自项目元数据。保留 `.meta` 时移动资源可以保留 GUID，派生地址可能改变。
  开启地址化时，`NoAddress` / `ByGuid` 生成 GUID 字符串。关闭包级地址化时，字符串查询走
  `AssetPath`。精确定位用 `Guid` 重载。
- **失效地址**先用 `IsLocationValid` 或 `GetAssetInfo` 检查，未命中分别返回 `false`、`null`。
  直接加载缺失键会在返回句柄前抛出 `KeyNotFoundException`。记录包名、版本和地址。
  有已知 GUID 时可用 `TryGetAssetByGuid` 确认迁移，可选内容用占位资源，必需内容缺失则拒绝更新。
- **标签**用于集合查询。按标签预取要对每个条目求依赖并按 `BundleGuid` 去重。
  默认下载器扫描整份目录，不按标签筛选。

## 2. 构建和发布

在已打开的编辑器工程里，`config` 为上面的 `AssetBundleCollectorPackage`。先用 `v1` 构建，
随应用带上整个 `v1/live/`。保留 GUID，把 UI 文件改成 `v2` 并重新导入，再构建到新目录。

```csharp
// XEngine.Editor.AssetBundles.Builder
AssetBundleBuilder.Build(config, new()
{
    OutputRoot = Path.Combine(releases, "v2"),
    Version = "v2",
    Platform = AssetBundlePlatform.Any
});
```

以下是建议的 CDN 布局。按构建目标和渠道隔离根目录。这个纯文本示例使用 `Any`。

```text
live.version                   → v2
v1/live/live_v1.bytes
v1/live/…                      (v1 bundles)
v2/live/live_v2.bytes
v2/live/live_v2.hash
v2/live/<BundleInfo.FileName>
```

1. 先上传 v2 的所有 bundle，使用清单里的 `FileName`。跨版本可能同名，保持版本目录不可变。
2. 上传 `live_v2.bytes` 和 `.hash`，确认文件可读。后者是按清单顺序拼接各 `FileHash` 后
   计算的 `BundleHash`。它不覆盖地址和标签，不能用来验证清单来源。
3. 最后用构建产物中的 `live.version` 更新渠道入口。客户端一次检查只读一次入口，
   后续请求固定在该版本目录。保留旧目录供在途客户端完成请求。

## 3. 启动与离线加载

`builtinRoot` 指向随应用发布的本地 `v1/live/`，`cacheRoot` 指向可写缓存根目录。
控制器独占 `cacheRoot/live/`。同一个包在游戏运行期间保留一个控制器，关闭前等所有更新结束并释放句柄。
游戏循环继续驱动 `XAssets.Tick()` 和 XTask。下面两段代码在同一异步方法中运行，`ct` 是取消令牌。

`trusted` 是按版本索引的只读字典，值为对应清单原始字节的 SHA-256 十六进制摘要。
示例随程序分发可信摘要。动态发布也可在验签后保存可信版本信息，保证离线可用。
验证回调在工作线程执行，接到未知或无效清单时应返回 `false`。内置清单从受信任的应用目录读取。

```csharp
using System;
using System.IO;
using System.Security.Cryptography;
using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

XAssets.Initialize();
using var content = new AddressablePackage("live", builtinRoot, cacheRoot,
    AssetBundlePlatform.Any, (version, bytes) =>
        trusted.TryGetValue(version, out var hash) &&
        Convert.ToHexString(SHA256.HashData(bytes.Span)).Equals(hash, StringComparison.OrdinalIgnoreCase))
{
    ProbeAddress = "ui/welcome",
    UpdateTimeout = TimeSpan.FromMinutes(2)
};
await content.RestoreLastGoodAsync(ct);
await XTask.SwitchToMainThread();

var startup = content.Active.GetAssetInfos("startup");
using (var handle = content.Active.LoadAssetAsync<TextAsset>("ui/welcome"))
{
    while (!handle.IsDone) await XTask.NextFrame();
    if (!handle.IsValid || handle.GetAssetObject<TextAsset>() is not { } text)
        throw new InvalidDataException(handle.Error ?? "Missing ui/welcome");
    Console.WriteLine(text.Text);
}
```

首次启动读内置版。已有缓存时，`RestoreLastGoodAsync` 依次尝试已提交版本、上一版、内置版，
校验成功即停止。回退时尝试修复指针，忽略未提交目录。所有版本都不可用时向调用方报告错误。

## 4. 检查并准备更新

```csharp
var channel = new DefaultRemoteService("https://cdn.example.com");
var catalog = await content.FetchCatalogAsync(channel, cancellation: ct);
if (catalog != null && catalog.Version == "v2")
{
    await content.PrepareUpdateAsync(catalog, maxConcurrency: 8, cancellation: ct);
    try
    {
        await XTask.SwitchToMainThread();
        ct.ThrowIfCancellationRequested();
        content.CommitUpdate();
    }
    catch
    {
        content.DiscardUpdate();
        throw;
    }
}
```

`FetchCatalogAsync` 只读一次渠道入口。与当前版本相同则返回 `null`。有更新时固定版本目录，
验证原始清单、包名、版本、平台、地址、GUID、文件名、依赖下标和必需地址。
程序按渠道策略决定是否接受该版本，本例只接受 v2。包名和版本限 1–100 个 ASCII 字母、数字、
`.`、`_`、`-`，禁止单独的 `.` 和 `..`。候选只能用于获取它时的活动包。

`PrepareUpdateAsync` 先复用内置 Common，复制上版沙箱中未变的文件，再并发下载缺失项。
每个版本的目录可独立配合内置文件使用。它在后台等待全部写入结束，调用方无需手动调度下载器。
获取和准备各自受 `UpdateTimeout` 限制。自定义 `IDownloadBackend` 需响应取消，返回前结束写入。
失败或取消时清理本次目录，现有包继续可用。同一控制器一次只允许一个更新操作。

**校验范围。** 当前支持普通文件系统上的未加密 XEBN 包。`BundleGuid` 是包头的内容标识。
准备和恢复时，按存储实际选择的文件核对长度、CRC32、整文件 `FileHash`、包头、平台和资产索引。
即使现有文件命中了缓存，内容不符也会拒绝该版本。`ProbeAddress` 可选，指定后还会读取该资产的
序列化数据，不在工作线程实例化引擎对象。CRC 和 `FileHash` 用于检测损坏，发布渠道仍需可信。

## 5. 切换、回退与释放

- **提交。** 在主线程暂停分发新请求，调用 `CommitUpdate()`。它将当前与上一版目录标识分别写到
  `active.tmp` 的两行，刷盘后原子替换同目录的 `active`，再切换 `Active`。替换失败时可重试，
  也可以像示例一样调用 `DiscardUpdate()` 丢弃已准备的版本。
- **请求与句柄。** 每次加载从 `content.Active` 获取当前包。已发出的请求和句柄仍使用旧包，
  最后一个请求完成且句柄全部释放后旧包自动销毁。结束 `using` 或调用 `Release()` 后，
  可在空闲时调用 `content.CollectUnused()` 回收过期目录。当前和上一版保留在磁盘上。
- **接入边界。** 控制器拥有包的生命周期，调用方只查询和加载资源。它独立于 `XAssets.GetPackage`
  注册表和全局 `AssetDatabase`。切换不会改写播放器已经建立的 `BundleAssetBackend` 映射或对象缓存。

## 6. 验收

在按仓库规则隔离的测试工作区运行 `dotnet run --file Tools/validate_addressable_updates.cs`。
脚本用实际采集器、构建器、沙箱和下载器，预期先看到故意触发的同名诊断，最后输出 `PASS`。

| 场景 | 预期 |
|---|---|
| 从 `ByFileName` 改为 `ByPath` | 同名诊断消失，地址和 GUID 指向同一文本，两种标签均可查，失效键不命中 |
| 注入坏清单、重复键、越界依赖、路径穿越、错误平台 | 下载 bundle 前拒绝候选 |
| 中断、超时、取消、错误 CRC、提交失败 | 写入结束后清理失败目录，旧句柄和新请求继续读 v1，指针写入失败可重试 |
| 提交 v2，再检查相同版本 | 两个 bundle 只下载一个，同版本跳过更新。在途请求和旧句柄仍读 v1，新请求读 v2 |
| 只改 Common 并发布 v3，离线重启 | 复用 v2 的 UI，仅下载 Common。损坏 v3 的 bundle 后恢复 v2，再损坏 v2 清单后恢复内置 v1 |
| 后续集成测试 | 在真实 CDN 和设备上覆盖断网、磁盘写满及指针替换前后进程被终止的情况 |
