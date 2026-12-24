# AssetBundle 与打包收集

XEngine 的运行时资产分发有四种打包模式（`AssetPackagingMode`），AssetBundle 是其中面向
热更新与大体量项目的一种：

| 模式 | 形态 | 适用 |
|---|---|---|
| LooseFiles | `Assets/` 下逐 GUID 的 `.asset` 文件 | 调试最友好 |
| XEnginePak | ZipArchive 风格的 `.xenginepak`，可流式、自动分卷 | 桌面成品 |
| **AssetBundle** | 每包一组 `*.bundle` + 包清单 | 热更新、分包下载 |
| Embedded | 内嵌进播放器程序集 | Web/WASM 构建 |

本文讲第三种。编辑器内开发不需要它——编辑器直接读工程资产库；进入 Play 或出包时才按下面
的收集规则装箱。

## 收集规则：Package → Group → Collector

收集配置是 `ProjectSettings/AssetBundles.yaml`（Echo 文本，也可在 Bundle Collector 窗口
编辑）。层级关系：

- **Package**：运行时加载的单元（`AssetPackage`）。默认包叫 `default`；可开地址化寻址、
  地址小写化、包级扩展名黑名单（如 `png,meta` 永不入包）。
- **Group**：共享打包规则与标签的一组收集器，可整体停用。
- **Collector**：一条收集规则，指定：
  - `CollectPath`——`Assets/` 下的目录或单个文件；
  - `AssetTypeFilter`——类型过滤（空 = 全收）；
  - `PackRule`——装箱粒度：整目录一个 bundle / 每个顶层资产一个 bundle / 每个子目录一个
    bundle / 全组合并；
  - `AddressRule`——可寻址地址的来源：相对路径（无扩展名）/ 文件名 / GUID / 禁用
    （仅按 GUID 加载）/ 工程相对路径；
  - `FilterRule`——收主资产、主资产 + 子资产、还是仅子资产；
  - `Tags`——给收集到的资产打标签（可驱动下载分组）。

## 构建管线

Bundle Collector / 构建任务链按四步走：

1. **Collect**——按收集规则枚举资产，产出资产 → bundle 的映射与依赖图；
2. **ComputeDependency**——沿引用闭包（材质 → 贴图/着色器、预制体 → 网格/材质）补齐依赖
   bundle 名单；
3. **WriteBundles**——写出 bundle 容器；
4. **WriteManifest**——写出包清单（资产/Bundle 两级表、依赖、地址、哈希与 CRC）。

### Bundle 容器格式

每个 `.bundle` 是自描述的 XEBN 容器：84 字节头（魔数、版本、平台、压缩模式、索引/数据/
清单三段偏移、内容哈希、头 CRC32）+ varint 索引表 + 数据区 + 尾部清单（主资产、直接依赖
bundle 名、内容 CRC）。数据区默认 **LZ4 分块压缩**，也可不压缩以省解压开销；载荷是逐资产的
Echo 二进制 blob，与编辑器导入缓存字节完全一致——同一资产在编辑器与运行时反序列化路径相同。
容器支持可选的清单/载荷解密器接口。

## 运行时 API

运行时入口是 `XAssets`（`XEngine.Runtime.AssetBundles` 命名空间）：创建命名包、逐帧驱动
异步调度（`XAssets.Tick`）、按帧时间片限制（默认 2 ms）执行加载操作。

```csharp
using XEngine.Async;
using XEngine.Runtime.AssetBundles;

XAssets.Initialize();
var package = XAssets.CreatePackage("default");

// 1) 请求版本号，2) 加载清单，然后即可按地址/GUID 加载。
//    异步操作实现了 GetAwaiter，可直接 await（也可 WaitForCompletion 同步等待）。
string? version = await package.RequestPackageVersionAsync();
PackageManifest? manifest = await package.LoadPackageManifestAsync(version);
package.SetActiveManifest(manifest);

var handle = package.LoadAssetAsync<PrefabAsset>("Assets/Prefabs/Enemy.prefab");
while (!handle.IsDone)                          // 或轮询 IsDone/Progress，或 WaitForAsyncComplete()
    await XTask.NextFrame();
GameObject? go = handle.GetAssetObject<PrefabAsset>()?.Instantiate();
scene.Add(go);

handle.Release();                              // 用完释放引用
package.UnloadUnusedAssets();                  // 引用计数归零的资产与 bundle 卸载
XAssets.UnloadAllUnusedAssets();               // 全局兜底（如小程序内存告警）
```

三种播放模式（`AssetPlayMode`）：

- **EditorSimulate**——编辑器模拟：不建包、不读包，存储层直连工程资产库；Play 即可用
  收集规则验证地址与依赖，且强制走真实收集结果（不回退未收集资产）；
- **Offline**——全部 bundle 随包体分发（内置存储），无下载；
- **Host**——内置 bundle 作基线 + 沙箱目录放下发更新；清单来自远端版本端点，缺失的 bundle
  由 `CreateResourceDownloader` 下载（并发数可调，HTTP 后端可替换）。

加载面：`LoadAssetAsync<T>(location | guid)` / `LoadAssetSync<T>`，返回引用计数的
`AssetHandle`；地址由收集器的 AddressRule 决定，未地址化的资产按 GUID 加载。

## 存储与流式

存储层由可插拔的 `IAssetStreamProvider` 组成：本地目录、只读目录、Zip 包、HTTP 远端、以及
**资产虚拟文件系统**（把多个提供者挂载到 `Assets/Bundles/...` 这样的统一路径下）。下载落盘
走内容寻址缓存：按期望的 SHA-256 命名、校验后原子落位，重复下载自动复用。

## 编辑器工具

- **Bundle Collector 窗口**：编辑 `AssetBundles.yaml` 的包/组/收集器与规则别名；
- **AssetBundle 构建**：一键跑完收集 → 依赖 → 写包 → 清单；
- **模拟运行**：以真实 bundle 结果进 Play（EditorSimulate），上线前验证地址与依赖；
- **CLI**：收集与构建任务可通过 `xengine-cli` 与构建配置驱动，见
  [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md) 与
  [构建与发布流程](../platforms/build-publish.md)。

## 下一步

- 资产如何进入工程（GUID、导入器）：[资产导入与 Importer](assets-importing.md)；
- 预制体实例化与覆盖：[预制体与序列化](prefab.md)。
