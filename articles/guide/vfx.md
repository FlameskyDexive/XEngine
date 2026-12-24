# 粒子与 VFX

引擎提供两套特效系统：**CPU 粒子**（`ParticleSystemComponent`，内置 Runtime，任何
设备可用）与 **Effect Graph**（`com.xengine.vfx` 可选包，节点式 GPU 粒子，需要计算
着色器支持）。2D 骨骼/序列帧动效则由动画与 Spine 包承担（见[动画系统](animation.md)）。

## CPU 粒子：ParticleSystemComponent

[ParticleSystemComponent](xref:XEngine.Runtime.ParticleSystem.ParticleSystemComponent)
挂载自菜单 `GameObject/Effects/Particle System`，以模块化参数驱动：

- **发射**：`Initial` 模块（初始速度、颜色、尺寸、生命周期、随机区间）与 `Emission`
  模块（速率、爆发）；全局参数 `MaxParticles`、`Duration`、`Looping`、`PlayOnEnable`、
  `Prewarm`、`SimulationSpeed`、`RandomSeed`、`SimulationSpace`（局部/世界）。
- **生命周期曲线**：`SizeOverLifetime`、`ColorOverLifetime`、`RotationOverLifetime`、
  `VelocityOverLifetime`、`ForceOverLifetime`、`LimitVelocityOverLifetime`。
- **环境交互**：`Collision`（平面/世界碰撞）、`Noise`（噪声场扰动）。
- **渲染**：`RenderMode` 支持 Billboard、Stretch（`VelocityScale` / `LengthScale`
  拉伸）与 Mesh（`RenderMesh`）；`RenderAlignment` 控制对齐方式，`UV` 模块做翻书
  （flipbook）帧动画，`SizeBySpeed`、`Trails`（拖尾）、`Light`（粒子发光）、
  `SubEmitter`（子发射器，如爆炸火花）与 `ParticleCustomData`（自定义数据通道）。

CPU 粒子适合小中量特效（图标爆闪、落叶、击中火花），在无计算着色器的设备与低配
移动平台上是保底方案。

## GPU 粒子：Effect Graph

`com.xengine.vfx` 提供**节点式 GPU 粒子**，资产为 `.vfx`（Echo 文本：`Contexts` /
`Blocks` / `Operators` / `Edges`），以 `VisualEffect` 组件（菜单
`Effects/Visual Effect`）挂载播放。渲染管线：

1. CPU 统计生成数（恒定速率、按移动距离生成、周期爆发、Play 瞬时爆发）；
2. **Init** 计算着色器：环形缓冲写入新粒子，可按发射器形状（球/盒/锥/圆）偏移，
   可用纹理属性图（`AttributeMap`）覆写位置/颜色/尺寸；
3. **Update** 计算着色器：积分 + 存活压缩，按年龄混合颜色/尺寸曲线；
4. **WriteArgs**：生成间接绘制参数，`DrawIndexedIndirect` 渲染。

输出形态：公告板面片、网格实例（`OutputParticleMesh`）、条带拖尾
（`OutputParticleStrip`）或平面投影贴花（`OutputParticleDecal`）。可选能力包括
翻书帧动画、平面碰撞（关闭/杀死/反弹）与 SDF 碰撞（球/盒/圆柱/锥/3D 纹理）、
卷积噪声湍流、GPU 事件（OnDie 生成子粒子、OnCollide 计数）、Lambert/Blinn-Phong
光照、软粒子（深度渐隐）、折射扭曲（热浪）、粒子点光源、远到近排序、相机距离渐隐、
运动矢量与沿速度取向。

**设备要求**：需要计算着色器（Vulkan 优先）。无计算能力的后端（OpenGL/WebGL2/Null）
保留 Play/Stop 接口但不模拟、不绘制。

### 黑板与模板

`.vfx` 资产在 Effect Graph 窗口（`Window/Effects/Effect Graph`，双击资产打开）中以
节点画布 + 黑板 + 编译 + GPU 预览的方式编辑；`Assets/Create/Effects/Effect Graph`
新建。实例侧用 `SetFloat` / `SetVector3` / `SetVector4` / `SetTexture` 覆写黑板属性
（`SpawnRate`、`Gravity`、`StartColor`、`MainTexture`、`CollisionMode`、
`TurbulenceIntensity` 等），`ResetExposedOverrides()` 恢复图默认值。模板一览：

| 模板 | 生成方式 | 说明 |
|---|---|---|
| Empty | 无 | 四个上下文的空图 |
| Loop | 恒定速率 | 重力 + 平面反弹 + 球形 SDF + 公告板输出 |
| Burst | 爆发 | Play 一次性数量，平面外杀死 |
| Trail | 高速率短寿命 | 颜色渐隐 + 条带拖尾 |
| Mesh | 恒定速率 | 网格实例输出（可 `SetMesh`） |
| Subgraph | 宿主 Loop | 子图算子内联子图的 Update 渐隐 |
| Decal | 恒定速率 | 贴花四边形投影到碰撞平面 |

## agent 与 CLI 工作流

`.vfx` 是文本资产，天然适合工具链操作：

- 离线：`xengine-cli vfxgraph-create`（按模板建图）、`vfxgraph-inspect`（检查结构）、
  `vfxgraph-compile`（编译）。
- 运行中编辑器（`--serve`）：`runtime_vfx_state` / `runtime_vfx_preview` 实时查看与
  预览。
- agent 技能：`inspect-vfx-graph` 与 `edit-vfx-graph`（见 cli/skills）。

## 选型建议

优先级：优先 Effect Graph（GPU 模拟 + 海量粒子 + 丰富输出形态）；目标平台不含计算
着色器或特效量很小时用 CPU 粒子；2D 序列帧动效直接用精灵翻书（`UV` 模块或动画系统
的翻书支持）。
