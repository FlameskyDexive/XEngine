# 预制体与序列化

预制体（`.prefab`）是可复用的 GameObject 模板：把编辑好的对象树存成资产，再在任意场景里
实例化任意多份，并允许每份实例局部覆盖属性。XEngine 的场景、预制体、材质等所有源资产都用
自研的 **Echo** 文本序列化格式——人类可读、`git diff` 可见、可直接手工或工具打补丁。

## Echo 文本格式

打开任意 `.scene` 或 `.prefab`，看到的是带类型标注的 JSON 形文本：

- `$type` 记录每个节点的完整类型名，反序列化按类型重建对象；
- `$id` 处理共享引用与循环引用（同一对象多处出现只序列化一次）；
- 每个 GameObject / 组件都有 `Identifier`（GUID），是编辑、补丁与跨资产引用的稳定地址；
- 资产引用以 GUID 落盘（`AssetRef<T>`），移动资产由编辑器与 `xengine-cli asset-move`
  做 GUID 重定向，直接改名会断链。

`.scene` 文件的根是 GameObject **数组**（场景可以有多个根对象）；`.prefab` 的根是**单个**
GameObject，子对象内嵌在 `Children` 里。序列化实现由源生成器在编译期生成，运行时零反射
开销；`Library/cache/{guid}.asset` 下的二进制导入缓存与 bundle 载荷复用同一套 Echo 编解码
（见[项目结构](../getting-started/project-structure.md)）。

## 预制体资产

`PrefabAsset`（`XEngine.Runtime.Resources.PrefabAsset`）持有序列化的对象树
（`GameObjectData`）。它区分两种来源：

- **手工预制体**：编辑器里把场景中的对象拖进 Project，或用 Create 菜单创建——完全可编辑；
- **模型导入产物**：导入 glTF / FBX 等模型时自动生成的预制体（见
  [资产导入](assets-importing.md)）——整体只读，改模型源文件重新导入即可。

实例化：

```csharp
var prefab = ...;                 // 通过资产系统拿到 PrefabAsset
GameObject? go = prefab.Instantiate();
scene.Add(go);                    // 实例已带 PrefabAssetId，加入场景即生效
```

## 实例身份与嵌套

`Instantiate` 会给实例树里的每个对象和组件发**新的 GUID**，同时把模板里的原 GUID 记录为
`SourceIdentifier`。于是：

- 两个实例永不共享标识，按 ID 寻址的查找与编辑器 UI 不会串扰；
- 覆盖关系依然可寻址——实例的 `PrefabAssetId` 指回模板资产，`SourceIdentifier` 指到模板里
  对应的节点；
- 嵌套预制体天然支持：实例树里已带别的 `PrefabAssetId` 的子树（另一层预制体实例）不会被
  外层重盖。

## 属性覆盖

实例对模板的改动以 `PropertyOverride` 列表存放在**场景侧**的实例对象上，而不是写进
`.prefab`：

- `Path`——被覆盖字段的地址：组件字段形如 `{组件Identifier}.{字段路径}`，GameObject 级
  字段形如 `$.{字段名}`；
- `Value`——Echo 值节点；
- `Reason`——可选的人工/AI 注释，说明**为什么**改（美术决策、玩法调参还是修复），
  方便日后回读；
- `ModifiedAtUtcTicks`——改动时间。

GameObject 上还记录 `PrefabComponentCount` / `PrefabChildCount` 快照，用于检测模板新增了
组件或子节点而实例尚未同步；`ClearPrefabDataRecursive` 把一棵实例树还原为普通对象。
编辑器的 prefab 覆盖面板负责增删覆盖并应用/回滚，见 [Inspector](../editor/inspector.md)。

## 离线编辑预制体

`.prefab` 是 Echo 文本，`xengine-cli` 提供离线读写（不启动编辑器）：

```bash
# 读层级：根 + 递归子树、变换、组件
xengine-cli prefab-hierarchy --project <项目路径> --prefab Assets/Prefabs/Enemy.prefab

# 补丁字段（根或任意后代都能定位；加 --dry-run 只预览不写）
xengine-cli prefab-object-patch --project <项目路径> --prefab Assets/Prefabs/Enemy.prefab \
  --object <GameObject-identifier> \
  --patches '[{"path":"Transform/_localPosition/Y","value":"5"}]' \
  --idempotency-key <唯一键> --intent "抬高地基避免穿模"
```

要点：

- 改**模板**影响所有未覆盖该字段的实例；
- 改**某一实例**要编辑场景侧的属性覆盖（PropertyOverride），不是 `.prefab` 文件；
- `--idempotency-key` 保证重复执行不重复应用；每次改动连同 `--intent` 写入操作日志
  （`.xengine/journal/`），`journal-query` 可回放追溯，见
  [xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)。

## 与场景的关系

- 场景序列化额外包含环境设置（天空、环境光、雾、GI、烘焙光照），预制体只有对象树；
- 场景引用预制体、预制体嵌套预制体，都走 GUID；
- 构建发布时预制体作为普通资产进入 bundle 或 pak（见
  [AssetBundle 与打包收集](assetbundles.md)）；
- 组件的行为编写见[场景与 GameObject](scene-gameobject.md)与
  [C# 脚本](../scripting/csharp.md)。
