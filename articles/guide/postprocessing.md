# 后处理与 Volume

XEngine 的后处理有两条并存的路线：

1. **内置 Volume 框架**——核心管线自带：`Volume` 组件 + `.volumeprofile` 资产，效果值随
   相机位置在场景中的 Volume 之间平滑混合，由管线内建阶段执行；
2. **Post Processing 包**（`com.xengine.postprocessing`，可选安装）——层/体积/配置文件
   三件套：相机挂 `PostProcessLayer`，场景放 `PostProcessVolume`，效果定义在
   `.postprofile`；按相机逐层启用与抗锯齿。

一条画面风格走一条路线即可；两者都在 [Standard Render Pipeline](rendering-pipeline.md)
的"后处理"阶段执行，受质量档位控制（编辑器 Preview 档自动跳过重后处理）。

## 内置 Volume 框架

- **Volume 组件**：`IsGlobal`（全局生效）或按 Transform 的缩放作为 AABB 半 extents 的
  局部盒；`Weight`（0–1 权重）、`BlendDistance`（盒外渐出距离）、`Priority`（低优先级先
  应用，高优先级覆写）；`Profile` 引用一个 `.volumeprofile`；
- **VolumeProfile 资产**：一组 `VolumeComponent` 效果块；每个字段都有对应的
  `Override…` 开关——只有勾选覆写的字段才参与混合；
- **VolumeManager**：注册所有 Volume，按相机位置算权重、插值出一份混合栈（`VolumeStack`），
  管线各阶段从栈里取效果参数。

内置效果块（`XEngine.Runtime.Rendering` 命名空间）：

| 效果块 | 控制 |
|---|---|
| `BloomVolumeComponent` | 强度、阈值、迭代、软膝、扩散半径、染色、钳制、合成曲线 |
| `TonemapVolumeComponent` | 色调映射类型（AgX 等）、对比度、饱和度 |
| `DepthOfFieldVolumeComponent` | 焦点（自动/手动）等散景景深 |
| `MotionBlurVolumeComponent` | 运动模糊 |
| `ColorAdjustmentsVolumeComponent` | 曝光、色温、色调、后期饱和 |
| `ColorGradingLutVolumeComponent` | LUT 调色 |
| `VignetteVolumeComponent` | 暗角 |
| `RadialBlurVolumeComponent` / `ScreenFadeVolumeComponent` | 径向模糊、屏幕淡入淡出 |
| `ScreenSpaceLensFlareVolumeComponent` | 屏幕空间镜头光晕 |
| `CameraFilterVolumeComponent` | 相机滤镜 |
| `FogVolumeComponent` / `GiVolumeComponent` | 体积雾、实时 GI 覆写（见[光照与全局光照](lighting-gi.md)） |

自定义效果：继承 `VolumeComponent`，实现 `Interp`（向目标状态按系数插值）与
`ResetToDefault`（重置默认值，供栈复用），再把字段加 `Override…` 开关即可参与混合。

`.volumeprofile` 是 Echo 文本，可离线编辑：

```bash
xengine-cli volume-inspect --project <项目路径> --volume Assets/Settings/Default.volumeprofile
xengine-cli volume-patch --project <项目路径> --volume Assets/Settings/Default.volumeprofile \
  --patches '[{"path":"Components/$values/0/OverrideType","value":"true"},
              {"path":"Components/$values/0/Type","value":"3"}]' \
  --expected-before-hash <hash> --idempotency-key <key> --intent "默认改用 AgX 色调映射"
```

场景 `Volume` 组件本身用 `scene-component-patch` 改（`IsGlobal`/`Weight`/`BlendDistance`/
`Priority`/`Profile`），见[xengine-cli 与 MCP](../getting-started/cli-and-mcp.md)。
新工程的 `Assets/Settings/DefaultVolumeProfile.volumeprofile` 默认开了 AgX 色调映射。

## Post Processing 包

从 Package Manager 安装（可选官方包，见[包概览](../packages/index.md)），支持
Windows / Linux / macOS / Android / HarmonyOS。

**快速上手**：

1. 选中相机挂 **Post-process Layer** 组件（或 GameObject / Volume / Post-process Layer）；
2. `Assets / Create / Rendering / Post-process Profile` 创建 `.postprofile`；
3. 在配置文件上加效果（Bloom、Color Grading、Vignette……）；
4. 场景里放 **Post-process Volume**，勾 **Global** 并绑定配置文件。

层的混合逻辑：按相机变换（或 `volumeTrigger`）找出影响它的所有 `PostProcessVolume`，
按权重混合出最终参数，再以引擎 `ImageEffect` 的形式注入管线；每相机的 **Anti-aliasing**
下拉可再叠 FXAA / SMAA / TAA。`breakBeforeColorGrading` 可跳过色调映射做 HDR 导出。

内置效果清单：

| 效果 | GPU 实现 |
|---|---|
| Bloom | `BloomEffect` |
| Color Grading | `CinematicEffects` + `TonemapperEffect` |
| Vignette / Chromatic Aberration / Grain | `CinematicEffects` |
| Depth of Field | `BokehDepthOfFieldEffect` |
| Motion Blur | `MotionBlurEffect` |
| Ambient Occlusion | `GTAOEffect`（不透明后） |
| Screen-space Reflections | `ScreenSpaceReflectionEffect`（不透明后） |
| Auto Exposure | `AutoExposureEffect` |

**自定义效果**：设置类继承 `PostProcessEffectSettings`，字段用 `FloatParameter` 等
`ParameterOverride` 包装（自带 enabled/override 语义），渲染器继承
`PostProcessEffectRenderer<T>`，用 `[PostProcess(typeof(渲染器), "菜单/名称")]` 注册：

```csharp
[PostProcess(typeof(ExampleRenderer), "Custom/Example")]
public sealed class ExampleEffect : PostProcessEffectSettings
{
    public FloatParameter intensity = new() { value = 0f };
    public override bool IsEnabledAndSupported() => enabled.value && intensity.value > 0f;
}
```

包路径与内置框架互不覆写：层会把自持的 `ImageEffect` 设为不接收 Volume 覆写，所以同一
场景里两套参数不会打架——但仍建议按项目约定只选其一。

## 与相机的分工

相机上的 `Effects` 列表是最原始的挂法（直接往相机加 `ImageEffect`）；Volume 框架在其上提供
混合与覆写；Post Processing 包再提供逐相机开关与独立抗锯齿。GTAO/SSR/SSGI 这类"不透明后"
效果也可以走渲染器特性（见 [Standard Render Pipeline](rendering-pipeline.md)）。

## 相关页面

- 管线阶段与质量档位：[Standard Render Pipeline](rendering-pipeline.md)
- 实时 GI 的 Volume 覆写：[光照与全局光照](lighting-gi.md)
- 全屏效果着色器写法：[着色器与材质](shader-material.md)
