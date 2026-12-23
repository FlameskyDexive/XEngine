# 资产导入与 Importer

把外部文件（模型、贴图、音频、字体……）放进 `Assets/`，编辑器会自动分配导入器，产出一个
同名 `.meta`（导入设置 + GUID）和 `Library/cache/` 下的导入产物。导入是增量的：文件没变就
直接复用缓存；改了源文件或 `.meta` 设置则自动重新导入。整个过程由后台的资产监视器驱动，
也可以在 Project 窗口手动 Reimport。

## 支持的资产类型

| 类别 | 扩展名 | 产物 |
|---|---|---|
| 模型 | `.gltf` `.glb` `.fbx` `.obj` | 预制体、网格、动画片段、Avatar |
| 贴图 | `.png` `.jpg` `.jpeg` `.bmp` `.tga` `.dds` `.psd` `.hdr` `.exr` | Texture2D / Cubemap / Sprite |
| 精灵文档 | `.aseprite` `.ase` `.psd` | 多层精灵、精灵表 |
| 音频 | `.wav` `.mp3` `.ogg` `.flac` | AudioClip |
| 视频 | `.mp4` `.mov` `.m4v` `.webm` `.mkv` | VideoClip |
| 字体 | `.ttf` `.otf` | FontAsset |
| 着色器 | `.shader`（双 DSL 文本） | 编译后的着色器 |
| 引擎文本资产 | `.scene` `.prefab` `.mat` `.asset` `.anim` `.controller` `.shadergraph` `.vfx` `.timeline` `.volumeprofile` `.pipeline` `.renderer` `.navmesh` 等 | 直接加载（Echo 文本，不需要转换） |
| 原生插件 | `.dll` `.so` `.dylib` | 平台原生库 |
| 包专属 | `.gpuanim`（GPU Animation）、`.spinedata` 等 | 由对应包的导入器接管 |

包可以自带导入器（如 GPU Animation 包注册 `.gpuanim`），装上即生效。

## .meta 与导入设置

每个资产的 `.meta` 记录 GUID 与导入器设置。设置在 Inspector 底部的导入面板里编辑
（见 [Inspector](../editor/inspector.md)），本质是写回 `.meta` 文本。常用设置：

- **贴图**：最大尺寸（默认 2048）、Alpha 来源、sRGB/线性、mipmap、贴图类型（默认/精灵/
  法线）、立方体贴图布局与卷积（`.hdr` / `.exr` 线性 HDR 会保留原始像素不做过重的转换）；
- **模型**：缩放、轴向、网格优化策略（顶点焊接、法线/切线计算策略、MikkTSpace 切线）、
  动画片段裁剪、骨骼绑定（Humanoid/Generic Avatar）、是否生成碰撞体、材质重映射；
- **音频**：压缩格式、采样率、是否预加载。

模型导入（`.gltf` / `.glb` / `.fbx` / `.obj`）会生成一个只读预制体，外加网格、动画片段等
子资产；生成对象的层级、蒙皮、Blend Shape、灯光/相机节点跟随源文件。材质重映射可以把导入
材质指到工程内已有的 `.mat`。

## GUID 与引用

所有跨资产引用（材质引用贴图、场景引用预制体、材质引用着色器）都存 GUID，而不是路径：

- **移动/重命名**要用编辑器或 `xengine-cli asset-move`——它同步改写所有引用；
- **删除**前编辑器会列出引用者；
- 子资产（模型里的网格/动画）用"主资产 GUID + 子资产名"寻址，也可作为独立资产拖用。

## 导入缓存与常见坑

导入产物在 `Library/cache/{guid}.asset`——注意它也叫 `.asset`，但与源资产 `.asset`
（Echo 文本）不同，是 **Echo 二进制**缓存：

- 不提交、不手改，删掉整个 `Library/` 也安全（重新导入即可）；
- 读取报 *Invalid value found while reading* 几乎都是误读了缓存文件——改用 `Assets/` 下的
  源文件路径；
- AI 工具的 `asset_search` / `asset_inspect` 默认排除 `Library/`，不会踩到缓存。

## 离线工具链

`xengine-cli` 可以不启动编辑器完成检查与编辑：

```bash
xengine-cli asset-search --project <项目路径> --query <关键词>   # 按名搜资产（自动排除 Library/）
xengine-cli asset-inspect --project <项目路径> --asset <路径>    # 读 .meta / GUID / 导入器
xengine-cli asset-data-patch --project <项目路径> --asset <路径> --patches '...'  # 改资产字段
```

配套技能（inspect-assets、edit-pipeline、edit-shader-graph 等）描述了各类资产字段的语义，
见 [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)。

## 下一步

- 运行时怎么按 GUID / 地址加载这些资产：[AssetBundle 与打包收集](assetbundles.md)；
- 材质与着色器资产：[着色器与材质](shader-material.md)；
- 动画片段与状态机：[动画系统](animation.md)。
