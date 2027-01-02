# XEngine 内置包与公开可选包总览

本文档整理 XEngine 当前全部 **63 个**内置与公开可选第一方包（**4 个默认内置包 + 59 个公开可选包**），说明各包版本、安装方式、核心功能，并给出其在 Unity 生态中大致对应的官方包或常用插件，方便开发者快速选型。

- **包名约定**：引擎内使用 `com.xengine.*`；官方 npm 注册表（`https://registry.npmjs.org/`）使用 `@inxep/*` 命名空间，由编辑器包管理器与 `xengine-cli` 自动映射。
- **安装方式**：
  - 默认内置包随编辑器默认挂载，无需手动安装。
  - 公开可选包可在编辑器 **Package Manager** 中按需安装，或执行 `xengine-cli package-install --name com.xengine.<名称>`。
  - 示例：`xengine-cli package-install --name com.xengine.xtween`
- **开源许可**：以下公开包代码均以 **MIT** 协议发布（使用 `com.xengine.spine` / `com.xengine.spine38` 的项目仍需自行持有 Spine Editor 授权）。

---

## 一、默认内置包（4 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.xgui` / `@inxep/xgui` | `0.2.1` | 保留模式 GameObject UI 框架（`Graphic`、`Image`、`RawImage`、`Text` 富文本、布局组、输入与事件系统），内置虚拟化滚动视图（`ListView` 吸附/循环、`GridView` 二维网格、`StaggeredGridView` 瀑布流） | **Unity UI (uGUI)** + **SuperScrollView**（虚拟化列表/网格部分） |
| `com.xengine.timeline` / `@inxep/timeline` | `0.1.0` | 基于 `PlayableGraph` 的多轨过场动画与序列编辑器，支持信号轨、轨道混合与编辑器预览 | **Unity Timeline** |
| `com.xengine.2d.common` / `@inxep/2d.common` | `0.1.1` | 2D 通用基础类型、排序规则与共享工具，供 Sprite、Tilemap 与 Pixel Perfect 复用 | **Unity 2D Common** |
| `com.xengine.2d.sprite` / `@inxep/2d.sprite` | `0.1.1` | 精灵图集、`SpriteRenderer` 绘制模式、保留合批与 `SortingGroup` 排序分组 | **Unity 2D Sprite** / Sprite Atlas |

---

## 二、2D 生态公开可选包（14 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.feature.2d` / `@inxep/feature.2d` | `0.2.8` | 一键安装 2D 套件及成长系统，含可导入的 [Beacon Keep 示例](../Packages/com.xengine.feature.2d/Documentation~/index.md) | **Unity 2D Feature** |
| `com.xengine.2d.animation` / `@inxep/2d.animation` | `0.2.1` | `SpriteSkin`、`Bone2D`、`SpriteLibrary`、2D IK 与精灵对象引用动画轨道 | **Unity 2D Animation**（含 2D IK） |
| `com.xengine.2d.aseprite` / `@inxep/2d.aseprite` | `0.2.1` | Aseprite 图层、帧、标签、切片、图块集与瓦片地图导入器（基于 AsepriteDotNet） | **Unity 2D Aseprite Importer** |
| `com.xengine.2d.pixel-perfect` / `@inxep/2d.pixel-perfect` | `0.1.1` | 像素完美相机裁剪、拉伸填充、网格像素对齐与放大预览 | **Unity 2D Pixel Perfect** |
| `com.xengine.2d.psdimporter` / `@inxep/2d.psdimporter` | `0.1.1` | Photoshop PSD/PSB 分层导入器，输出图层树、扁平合成贴图与逐层精灵 | **Unity 2D PSD Importer** |
| `com.xengine.2d.spriteshape` / `@inxep/2d.spriteshape` | `0.1.1` | 样条曲线轮廓、填充/边缘/转角精灵与 2D 碰撞体自动生成 | **Unity 2D Sprite Shape** |
| `com.xengine.2d.tilemap` / `@inxep/2d.tilemap` | `0.2.1` | 瓦片图层、地形画笔、调色板、分块渲染与碰撞；Grid 仍为引擎内置 | **Unity 2D Tilemap Editor** |
| `com.xengine.2d.tilemap.extras` / `@inxep/2d.tilemap.extras` | `0.2.1` | 兼容包，安装 Tilemap 以使用规则瓦片、动画瓦片与扩展笔刷 | **Unity 2D Tilemap Extras** |
| `com.xengine.2d.tooling` / `@inxep/2d.tooling` | `0.1.1` | 2D 共享编辑器窗口、检视面板与调色板辅助工具 | **Unity 2D Editor Tooling** |
| `com.xengine.2d.navigation` / `@inxep/2d.navigation` | `0.1.1` | 带权网格寻路，可直接读取 Tilemap 通行代价 | A* Pathfinding Project（网格寻路） |
| `com.xengine.2d.combat` / `@inxep/2d.combat` | `0.1.1` | 基于 GAS 时间轴的攻击窗口、命中判定与受击反馈 | 2D 战斗框架 |
| `com.xengine.2d.encounters` / `@inxep/2d.encounters` | `0.1.1` | 敌人感知、NodePlay 战斗任务与波次管理 | 行为树与遭遇管理 |
| `com.xengine.2d.levels` / `@inxep/2d.levels` | `0.1.1` | 房间切换、交互、关卡目标和检查点 | 关卡流程管理 |
| `com.xengine.progression` / `@inxep/progression` | `0.1.1` | 角色等级、物品、装备、技能与本地存档 | RPG 成长与存档系统 |

---

## 三、UI、HUD 与 Web 视图（4 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.xui` / `@inxep/xui` | `0.1.1` | 面向 AI 创作的声明式 `.xui` XML UI 应用层，运行于 XGUI 之上，支持逻辑/渲染分离与离线校验 | **Unity UI Toolkit (UXML)** / 声明式 UI 框架 |
| `com.xengine.fairygui` / `@inxep/fairygui` | `0.1.1` | FairyGUI 运行时（`UIPackage`、`GComponent`、`GList`、`GTree`、控制器、动效、`GTween`、遮罩、滤镜、富文本） | **FairyGUI for Unity** |
| `com.xengine.hudmesh` / `@inxep/hudmesh` | `0.1.2` | 世界空间头顶 HUD 网格合批系统（血条/姓名/称号/公会徽标名牌、伤害飘字、聊天气泡），单材质动态合批 | **UnityHUD** / Floating Text & Nameplate 插件 |
| `com.xengine.websurface` / `@inxep/websurface` | `0.1.0` | 托管式 Web 内容表面（会话管理、帧管线与 XGUI 呈现） | **Vuplex 3D WebView** / Embedded Browser |

---

## 四、渲染、特效、地形与程序化世界（7 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.postprocessing` / `@inxep/postprocessing` | `0.1.2` | 基于 Layer / Volume / Profile 的后处理框架，驱动 Bloom、色调映射、景深、GTAO、SSR 等效果 | **Unity Post Processing Stack v2** / URP Volume |
| `com.xengine.vfx` / `@inxep/vfx` | `0.1.1` | 节点式 GPU 粒子与视觉特效图（Effect Graph） | **Unity Visual Effect Graph (VFX Graph)** |
| `com.xengine.terrain` / `@inxep/terrain` | `0.1.0` | 3D 高度图地形系统，支持纹理混合层、草地、树木散布与雕刻工具 | **Unity Terrain System / Terrain Tools** |
| `com.xengine.tile3d` / `@inxep/tile3d` | `0.1.1` | 干净室 MIT 3D 瓦片程序化世界生成：分层占用掩码、细胞洞穴/FBM/几何/随机游走生成器、形态学与连通域修改器、16 种双网格与四向自动拼接、分块拉伸网格、散布与实时笔刷（内置 AI 生成无缝地形地标示例） | **3D 程序化瓦片/关卡生成插件**（概念类似 TileWorldCreator / Dungeon Architect） |
| `com.xengine.voxelworld` / `@inxep/voxelworld` | `0.1.19` | 体素世界运行时：`16³` 分块、Greedy Meshing、生态群系地形与第一人称建造/挖掘工具 | **体素沙盒插件**（概念类似 Voxel Farm / TerraVol） |
| `com.xengine.geometrybuilder` / `@inxep/geometrybuilder` | `0.1.1` | 参数化基础 3D 几何体构建器（平面、立方体、楼梯、斜坡），自动挂载 `MeshRenderer` 与静态 `MeshCollider` | **Unity ProBuilder**（基础白模建模部分） |
| `com.xengine.camerarig` / `@inxep/camerarig` | `0.1.1` | 虚拟相机系统：`CameraRigBrain` 优先级融合、`Transposer/Composer` 管线、三环自由视角与碰撞拉近 | **Unity Cinemachine** |

---

## 五、动画、骨骼与布料物理（5 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.gpu-animation` / `@inxep/gpu-animation` | `0.1.3` | 顶点动画纹理（VAT）烘焙与大规模 GPU 实例化蒙皮动画播放 | **GPU Instancer / MeshAnimator / VAT Baker** |
| `com.xengine.bonecloth` / `@inxep/bonecloth` | `0.1.1` | 骨骼链布料模拟（Verlet 积分、距离/约束、风场、球/胶囊/平面碰撞体与动画后旋转写回） | **Magica Cloth / Dynamic Bone / Spring Bone** |
| `com.xengine.spine` / `@inxep/spine` | `0.2.3` | Esoteric Spine 4.x 2D 骨骼动画运行时（与 3.8 版互斥；需自持 Spine Editor 授权） | **Spine-Unity Runtime (4.x)** |
| `com.xengine.spine38` / `@inxep/spine38` | `0.2.4` | Esoteric Spine 3.8 2D 骨骼动画运行时（与 4.x 版互斥；需自持 Spine Editor 授权） | **Spine-Unity Runtime (3.8)** |
| `com.xengine.spinegenerator` / `@inxep/spinegenerator` | `0.1.1` | AI Spine 资产生产管线：文生图角色、自动拆件与遮挡补全、一键绑骨蒙皮与文生动画 | Unity 无直接官方对标（AI 骨骼资产管线） |

---

## 六、玩法框架、AI、输入、补间与存储（7 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.gas` / `@inxep/gas` | `0.4.1` | 数据驱动战斗与技能框架：`GameplayTag`、`AttributeSet` / 聚合器、`GameplayEffect`（MMC/GEEC/堆叠）、`XTask` 技能与 `GameplayCue` 及编辑器工具 | **Gameplay Ability System**（对标 UE GAS / Unity 社区 GAS 插件） |
| `com.xengine.nodeplay` / `@inxep/nodeplay` | `0.2.0` | 统一节点图核心上的可视化行为树、分层状态机与多角色对话树编辑器 | **Behavior Designer / NodeCanvas / Yarn Spinner** |
| `com.xengine.ai.navigation` / `@inxep/ai.navigation` | `0.1.0` | 基于 Recast/Detour 的导航网格烘焙、寻路查询、代理与 Navigation 窗口 | **Unity AI Navigation** |
| `com.xengine.inputsystem` / `@inxep/inputsystem` | `0.1.2` | 动作映射输入系统：`InputActionAsset`、多映射与控制方案、`.inputactions` JSON 导入、`PlayerInput` 与在线改键 | **Unity Input System** |
| `com.xengine.xtween` / `@inxep/xtween` | `0.1.0` | 零分配、`XTask` 友好的补间动画引擎：30+ 缓动、`XSequence` 序列、循环、抖动/冲击与对象销毁自动解绑 | **DOTween / PrimeTween / LitMotion** |
| `com.xengine.localsql` / `@inxep/localsql` | `0.1.0` | 跨平台自包含 SQLite3 本地数据库（基于 SQLite3MultipleCiphers，零 OpenSSL 依赖），支持整库多算法加密、ORM、FTS5、迁移、`XTask` 异步与数据库浏览窗口 | **SimpleSQL / SQLite4Unity3D** |
| `com.xengine.savesystem` / `@inxep/savesystem` | `0.1.0` | 轻量级多槽位存档系统：JSON/二进制双封包、SHA-256 完整性校验、版本迁移、稳定 ID 场景状态快照与可选 LocalSQL 存储适配器 | **Easy Save 3 / Save System 插件** |

---

## 七、脚本、热更新、广告与资产导入（4 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.xts` / `@inxep/xts` | `0.1.3` | TypeScript 游戏脚本与热更新工具链，基于 QuickJS 与版本化原生 ABI（支持绑定生成与内容更新） | **PuerTS** |
| `com.xengine.ilinterpreter` / `@inxep/ilinterpreter` | `0.1.0` | 面向 NativeAOT 播放器的 C# IL 热更新解释器（程序集分类、模块加载、VM 与宿主绑定） | **ILRuntime / HybridCLR** |
| `com.xengine.ads` / `@inxep/ads` | `0.1.0` | 激励视频与插屏广告抽象层（支持 HarmonyOS Ads Kit、穿山甲与编辑器 Mock 提供者） | **Unity Ads / LevelPlay / 广告 SDK 适配层** |
| `com.xengine.unityimporter` / `@inxep/unityimporter` | `0.1.0` | 共享 Unity 资产直导层：YAML 解析、内容嗅探、确定性 GUID 与 `.mesh`/`.prefab`/`.mat` 转换 | 引擎迁移基础设施（Unity 无直接对标） |

---

## 八、DOTS / ECS 高性能数据导向家族（14 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.feature.dots` / `@inxep/feature.dots` | `0.1.0` | DOTS 包家族一键启用元包 | **Unity DOTS Feature** |
| `com.xengine.ecs` / `@inxep/ecs` | `0.1.0` | 数据导向实体组件系统（Entity / Component / System / Query） | **Unity Entities** |
| `com.xengine.ecs.animation` / `@inxep/ecs.animation` | `0.1.0` | ECS 动画状态与批量求值 | **Unity Entities Animation**（概念对标） |
| `com.xengine.ecs.editor` / `@inxep/ecs.editor` | `0.1.0` | ECS 编辑器诊断、分配/任务遥测、Baking 与 MCP 世界检视工具 | **Unity Entities Hierarchy / Baking Tools** |
| `com.xengine.ecs.graphics` / `@inxep/ecs.graphics` | `0.1.0` | ECS 变换、SIMD 视锥剔除、共享组件合批与 RHI 实例化渲染 | **Unity Entities Graphics** |
| `com.xengine.ecs.netcode` / `@inxep/ecs.netcode` | `0.1.0` | ECS 快照同步、预测与回滚契约 | **Unity Netcode for Entities** |
| `com.xengine.ecs.physics` / `@inxep/ecs.physics` | `0.1.0` | ECS 3D 物理桥接层（底层复用 Jitter2） | **Unity Physics** |
| `com.xengine.ecs.physics2d` / `@inxep/ecs.physics2d` | `0.1.0` | ECS 2D 物理桥接层（底层复用 Box2D.NET） | **Unity Entities 2D Physics** |
| `com.xengine.ecs.sourcegen` / `@inxep/ecs.sourcegen` | `0.1.0` | ECS 组件、系统与 Aspect 源生成器契约 | **Unity Entities Source Generators** |
| `com.xengine.burst` / `@inxep/burst` | `0.1.0` | Burst 兼容特性与编译器外观层（托管回退） | **Unity Burst Compiler**（外观兼容） |
| `com.xengine.collections` / `@inxep/collections` | `0.1.0` | 非托管集合与内存分配契约 | **Unity Collections** |
| `com.xengine.jobs` / `@inxep/jobs` | `0.1.0` | 基于 `XEngine.Runtime.JobSystem` 的强类型 Job 调度契约 | **Unity Job System** |
| `com.xengine.mathematics` / `@inxep/mathematics` | `0.1.0` | 面向 DOTS 的 SIMD 感知数学外观层 | **Unity Mathematics** |
| `com.xengine.dots.voxelworld` / `@inxep/dots.voxelworld` | `0.1.0` | 基于 DOTS 的大世界体素压测示例（AVX2 地形生成、并行 Greedy Meshing、双层视锥剔除） | **官方 DOTS 大世界示例** |

---

## 九、平台构建支持模块（4 个）

| 包名 / npm 名称 | 版本 | 功能说明 | Unity 大致对应 |
| --- | --- | --- | --- |
| `com.xengine.platform.android` / `@inxep/platform.android` | `0.1.0` | Android 工具链清单：一键安装/解析 JDK 21、Android SDK、NDK 与 bundletool（仅元数据，不再分发二进制） | **Android Build Support** |
| `com.xengine.platform.harmonyos` / `@inxep/platform.harmonyos` | `0.1.0` | OpenHarmony / HarmonyOS 构建支持与 SDK 解析清单（仅元数据） | **HarmonyOS Build Support**（团结引擎平台模块） |
| `com.xengine.platform.ios` / `@inxep/platform.ios` | `0.1.0` | iOS Xcode 定位、版本校验与 Windows 侧预检清单（不下载/分发 Xcode） | **iOS Build Support** |
| `com.xengine.platform.web` / `@inxep/platform.web` | `0.1.0` | Web 浏览器、微信小游戏与抖音小游戏构建工具链检测（`wasm-tools` 与开发者工具 CLI 定位） | **WebGL Build Support** + 小游戏平台插件 |
