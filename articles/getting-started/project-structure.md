# 项目结构

XEngine 游戏工程是一个自描述的目录。了解它的布局、资产格式与缓存规则，是安全手工编辑、
diff 合并与 AI agent 协作的基础。

## 顶层布局

```
MyGame/
├── .xengine/
│   └── game.json          # 工程身份与元数据
├── Assets/                # 全部源资产与脚本
├── ProjectSettings/       # 工程级设置（管线、物理、Audio、AssetBundles.yaml 等）
├── Packages/              # npm 风格的包清单与已安装包
├── Library/               # 编辑器生成的缓存（可随时删除重建，勿提交、勿手改）
└── Logs/
```

## 文本优先的源资产

`Assets/` 下的所有**源资产**都是 Echo 文本格式——人类可读、`git diff` 可显示、可直接编辑：

`.scene`（场景）、`.prefab`（预制体）、`.mat`（材质）、`.asset`（ScriptableObject 类资产）、
`.controller`（Animator 状态机）、`.anim`（动画片段）、`.shadergraph`、`.vfx`、`.timeline`、
`.volumeprofile`、`.pipeline` / `.renderer`（渲染管线资产）、`.navmesh`、以及每个资产的
`.meta`。

这意味着：合并冲突可读可手工解决；代码评审能看到资产改动；AI agent 可以精准打补丁。

## .meta 与 GUID

每个资产旁边都有一个同名 `.meta` 文件，记录导入器设置和资产的 **GUID**。跨资产引用（材质引用
贴图、场景引用预制体）都通过 GUID 而不是路径。

- **移动/重命名资产**要用编辑器或 `xengine-cli asset-move`（带 GUID 重定向），直接改文件名会
  断开引用。
- `.meta` 与源资产一起提交。

## Library：二进制导入缓存

编辑器把导入产物（模型转换、贴图压缩、着色器编译等）缓存到 `Library/cache/{guid}.asset`。
注意这些缓存文件也叫 `.asset`，但是 **Echo 二进制格式**，不是源资产：

- 不要手改、不要提交（`.gitignore` 默认排除 `Library/`）；
- 删掉整个 `Library/` 是安全的——编辑器会重新导入；
- 如果某个"`.asset`"读取报错 *Invalid value found while reading*，几乎可以肯定它是
  `Library/cache/` 下的二进制缓存，不是源资产——改用 `Assets/` 下的源文件路径。

## ProjectSettings 与包清单

- `ProjectSettings/` 保存工程级配置：渲染管线资产引用、物理参数、音频设置，以及
  `AssetBundles.yaml`（AssetBundle 收集规则，见[AssetBundle 与打包收集](../guide/assetbundles.md)）。
- `Packages/manifest.json` 声明依赖的 `com.xengine.*` 包；安装/更新通过 Package Manager 或
  `xengine-cli package-install` 完成（见[包概览](../packages/index.md)）。
