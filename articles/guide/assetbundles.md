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
  - `AddressRule`——启用地址化时，可选收集根相对路径、文件名、GUID 或工程相对路径。
    路径和文件名去掉扩展名，`NoAddress` 使用 GUID 字符串；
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

以收集了 `live` 包的 AssetBundle 播放器为例。播放器在启动时注册包并设置清单，游戏循环每帧
调用 `XAssets.Tick()`。在包就绪后按地址加载，复制出文本后由 `using` 释放句柄。

```csharp
using System.IO;
using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

static async XTask<string> ReadWelcomeAsync(AssetPackage package)
{
    const string key = "ui/welcome";
    if (!package.IsLocationValid(key))
        throw new InvalidDataException($"{package.Name} / {package.ActiveManifest?.PackageVersion} / {key}");

    using var handle = package.LoadAssetAsync<TextAsset>(key);
    while (!handle.IsDone) await XTask.NextFrame();
    if (!handle.IsValid || handle.GetAssetObject<TextAsset>() is not { } asset)
        throw new InvalidDataException(handle.Error ?? key);
    return asset.Text;
}

string welcome = await ReadWelcomeAsync(XAssets.GetPackage("live"));
```

`LoadAssetAsync<T>` 和 `LoadAssetSync<T>` 都接受地址或 `Guid`。纹理等对象仍在使用时要保留
句柄，所有使用者释放后再调用 `package.UnloadUnusedAssets()`。

- **EditorSimulate** 用实际构建或复用的包进入 Play，验证收集范围与依赖。
- **Offline** 只使用随播放器分发的内容。
- **Host** 可组合内置包和可写沙箱。当前 `SandboxStorage` 从本地读取版本和清单，
  使用 `AddressablePackage` 可以拉取远端清单、准备差异并在指定时机提交更新。

[地址化加载与内容更新](addressable-loading.md) 介绍如何配置 `ui/welcome`、初始化独立包、
发布清单，以及在更新失败时保留旧版本。

## 存储与流式

播放器可以用 `IAssetStreamProvider` 从目录、Zip、HTTP 或虚拟文件系统读取资产。
`ContentAddressedAssetCache` 提供 SHA-256 缓存。Host 的 `ResourceDownloader` 另走
`SandboxBundleStore`，默认校验整文件 CRC32 和 `BundleHash`，按 `BundleGuid` 存储。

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
