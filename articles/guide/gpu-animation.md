# GPU Animation（VAT）

[GPU Animation](../packages/index.md) 是可选官方包（`com.xengine.gpu-animation`），把蒙皮
动画**烘焙成顶点动画纹理（Vertex Animation Texture, VAT）**，再用 GPU 实例化渲染成百上千
个同款动画角色（人群、怪海、弹幕单位）。播放完全由着色器按时间采样纹理驱动，**每实例零
CPU 逐帧成本**——与骨架驱动的 [Animator](animation.md) 是互补关系，不是替代。

## 烘焙原理

编辑器里对每个动画片段做一次离线采样：

- 纹理列 `x = 顶点索引`（列宽取顶点数的下一个 2 的幂），行 `y = 帧索引`；
- 头less 地经引擎的可播放 API 采样片段，**CPU 蒙皮**每个顶点后写入
  `texel(j, i) = (pos.xyz, 1)`；开启"烘法线"时再写第二张纹理（着色人群需要）；
- 生成网格副本时往 **UV2 通道**编码 `(j + 0.5) / W`，着色器按 UV2 取本顶点的纹素，不依赖
  顶点 ID；
- 多个片段打进同一张**图集**：每个片段记录起始行、帧数、时长与采样帧率
  （`GpuAnimationClipInfo`）；
- 可选半精度（RGBA16F）图集减一半显存；可选"根部钉回绑定姿势"让人群原地跑。

产物是一个 `.gpuanim` 资产（`BakedGpuAnimation`，Echo 序列化）+ 一个带 UV2 的网格，正常
进资产库、被打包（见[AssetBundle 与打包收集](assetbundles.md)）。

## 烘焙入口

- **编辑器窗口**：`Window / Animation / GPU Animation Baker`——选中带
  `SkinnedMeshRenderer` 的角色、勾选片段、设烘焙帧率（默认 30）与法线开关，点 Bake；
  支持人形 Avatar（走肌肉空间采样路径）；
- **代码 API**：`GpuAnimationBaker.Bake(new GpuAnimationBakeRequest { Target = …,
  Clips = …, Avatar = …, Fps = 30, BakeNormals = true, HalfPrecision = false,
  PinRootToReferencePose = true, Progress = 回调 })`，返回 `BakedGpuAnimation` + VAT 网格；
  可用于流水线化的批量烘焙。

另有一个**骨骼蒙皮纹理**变体（`GpuBoneSkinningBaker` / `BakedGpuBoneSkinning`）：烘的是
逐帧骨骼矩阵而非逐顶点位置，网格保持骨架结构，适合仍需骨骼数据做附件跟随的场景。

## 渲染：GpuAnimatedCrowd

场景组件 `GpuAnimatedCrowd`（`XEngine.GpuAnimation` 命名空间）持有烘焙资产与网格，通过
引擎实例化管线一次提交整群：

```csharp
var crowd = go.AddComponent<GpuAnimatedCrowd>();
crowd.BakedAsset = ...;   // .gpuanim 资产引用
crowd.CrowdMesh   = ...;  // 烘焙产出的网格引用
crowd.Lit         = true; // 受光变体（法线图 + 方向光 lambert）
crowd.Instances.Add(GpuAnimatedInstance.Place(
    position: new Float3(0, 0, 0),
    phase: 0.3f,          // 相位偏移 [0,1)，打散整群同步感
    speed: 1.0f,          // 播放速度倍率
    clip: 0,              // 图集里的片段序号
    headingDegrees: 90f));
```

每个 `GpuAnimatedInstance` 独立拥有位置 / 旋转 / 缩放 / 相位 / 速度 / 片段序号 / RGBA
染色。着色器里按 GPU 时间取帧：`v = fract((时间 / 片段长 + 相位) * 速度)`，双线性过滤在
相邻帧之间过渡，Repeat 寻址让循环无缝衔接——所以**改相位与速度不需要重新提交或重新蒙皮**，
只是换一个采样坐标。

- **无光 / 受光**两种着色器变体；受光变体用烘焙法线 + 组件上的 `LightDirection` /
  `LightColor` / `AmbientColor`（方向光 lambert）；
- **动画中的投影**：人群以动画姿态参与阴影投射（烘焙姿势即阴影姿势）；
- `TimeOverride` 可把着色器时间钉死在某个值，供验收测试与逐帧检查；
- 播放由 GPU 时间驱动，整群一帧一次实例化提交，实例数据（位置/相位/速度/染色）只在
  变更时更新。

## 与 Animator 的取舍

| | Animator（骨架） | GPU Animation（VAT） |
|---|---|---|
| 单位成本 | 每实例 CPU 蒙皮 + 骨骼更新 | 一次 draw call，GPU 时间采样 |
| 动态融合 | 可叠层、混合树、IK、重定向 | 只有相位/速度/片段切换 |
| 适合 | 主角、精英怪、需要交互反馈的角色 | 背景人群、大量重复单位 |

常见组合：玩家与关键 NPC 走 Animator，千级杂兵走 VAT 人群。示例包里有
**Crowd** 样例（程序化蒙皮旗帜自烘焙 + 一万个实例），可作为起步模板
（Package Manager → GPU Animation → 内置示例页）。

## 平台与依赖

包声明支持 Windows / Linux / macOS / Android / HarmonyOS；渲染路径依赖引擎的 GPU 实例化
与纹理采样能力。安装与版本见[包概览](../packages/index.md)，烘焙器属于编辑器面板
（编辑器手册：[Animator 窗口](../editor/animator-window.md) 一章可了解骨架动画的对应
工作流）。
