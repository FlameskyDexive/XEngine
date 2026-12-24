# 音频系统

音频运行时位于 [API 参考 · XEngine.Runtime.Audio](xref:XEngine.Runtime.Audio)，由三部分
组成：设备抽象（`AudioContext` + 后端）、组件层
([AudioSource](xref:XEngine.Runtime.AudioSource) /
[AudioListener](xref:XEngine.Runtime.AudioListener)) 与混音/效果链（`AudioMixer` +
`IAudioEffect`）。

## 设备与后端

[AudioContext](xref:XEngine.Runtime.Audio.AudioContext) 是全局入口：`Initialize` 指定
采样率、声道数与缓冲帧数（典型 44100/48000 Hz、立体声、2048 帧）。实际输出由可替换
的 `IAudioBackend` 承担：

- **桌面与移动端**默认使用 miniaudio 后端（原生音频库，已在第三方声明中登记）。
- **Web（WASM）**使用 Web Audio 后端；无原生音频能力的宿主（如小游戏容器）可注入
  InnerAudio 适配器（宿主提供播放/暂停/停止/音量回调），完全不做原生 P/Invoke。
- 后端能力（采样率、声道、特性位）经 `AudioBackendCapabilities` 查询；输出设备变化
  （拔插耳机）后原生混音总线按新设备自动重建。

相同数据的多个 `AudioClip` 共享一份原生分配（引用计数管理），退休缓冲在主线程宽限期
后释放，避免音频线程访问已释放内存。

## AudioSource 与 AudioListener

`AudioSource` 挂在 GameObject 上，核心属性：

- 基础：`Clip`、`PlayOnStart`、`Loop`、`Volume`、`Pitch`、`Pan`（含 `PanMode`）。
- 空间化：`Spatial` 开启后按与监听器的距离衰减（`MinDistance` / `MaxDistance`、
  `AttenuationModel`：inverse / linear / exponential），`DopplerFactor` 提供多普勒
  频移。
- 播放控制：`Play` / `Stop`、`PlayOneShot(clip, volumeScale, pitchScale)`
  （内置一击发声池，上限 16 个并发实例）、`PlayProcedural`（程序化生成 PCM）。
- 事件：`End`（播完）、`Process`（逐块处理，可改写输出帧）、`Read`（读取解码帧）——
  全部在音频线程语义上工作。

`AudioListener` 定义听者位置与朝向；场景中应保持一个激活的监听器。

## 混音器与快照

[AudioMixer](xref:XEngine.Runtime.Audio.AudioMixer) 以资源资产描述混音拓扑：

- 分组总线：`Master` 为根，`AddGroup(name, parent)` 建子总线；每组的增益实时作用于
  挂到该组的 `AudioSource`（`EffectiveVolume = Volume × 组增益`）。
- 快照（Snapshot）：一组命名好的总线音量组合；`ApplySnapshot(name)` 平滑切换场景
  氛围（如进入水下整体压低高频总线）。`ActiveSnapshot` 记录当前状态。
- 总线图（`AudioMixerBusGraph`）在原生层惰性重建，配合自动化组件
  （`AudioMixerAutomation`）可以做渐进混音（音乐随战斗状态切换）。

## 效果器

实现 `IAudioEffect` 并 `AudioSource.AddEffect(effect)` 挂载，按总线串联：

- `ReverbEffect`：混响（腔体参数化）。
- `DelayEffect`：延迟/回声（`DelayLine`）。
- `FilterEffect`：滤波器（低通/高通等）。
- `DistortionEffect`：失真。
- `PhaserEffect`：移相器。

效果参数可序列化（`AudioEffectSerialization`），`Envelope` 提供包络控制——适合做
脚步、枪声这类需要动态塑形的单发声。

## 音频事件资产

[AudioEventAsset](xref:XEngine.Runtime.Audio.AudioEventAsset) 把"一个游戏事件"打包为
可调资产：候选 `AudioClip` 列表 + 随机音量/音高范围（`VolumeMin/Max`、
`PitchMin/Max`）+ 触发冷却（`CooldownSeconds`，防止人群音效叠爆）+ 并发上限
（`MaxConcurrentVoices`）+ 目标混音组。触发由 `AudioEventPlayer` 完成，逻辑代码只需
"播放事件"而不挑具体片段——同一个事件在不同 Surface 上自动变化。

## 平台差异速查

| 平台 | 后端 | 备注 |
|---|---|---|
| Windows / Linux / macOS | miniaudio | WASAPI/ALSA/CoreAudio 由 miniaudio 抽象 |
| Android / iOS / HarmonyOS | miniaudio | 软键盘与音频焦点由播放器层协调 |
| Web（WASM） | Web Audio 或 InnerAudio | 无原生 P/Invoke；注意浏览器自动播放策略需要用户手势解锁 |

调试时先确认 `AudioContext` 初始化日志与设备信息，再排查总线增益与效果链顺序；
混音拓扑改动只影响挂到对应组的源。
