# 视频播放

视频运行时位于 [API 参考 · XEngine.Runtime.Video](xref:XEngine.Runtime.Video)：解码由
FFmpeg 原生库承担（LGPL 动态链接，版本与 ABI 在 `THIRD_PARTY_NOTICES.md` 登记），
[VideoPlayer](xref:XEngine.Runtime.Video.VideoPlayer) 组件把它包装成帧循环友好的播放
 surface。

## VideoClip 资产

`.mp4` / `.mov` / `.m4v` / `.webm` / `.mkv` 源文件导入为
[VideoClip](xref:XEngine.Runtime.Video.VideoClip) 资产（记录源扩展名、内容哈希与容器
信息），载荷按 GUID 存放、随 AssetBundle 打包。容器与编解码能力取决于随播放器分发的
FFmpeg 构建（H.264/H.265/VP9/AV1 等），导入时会探测并报告流信息。

## VideoPlayer 组件

挂到 GameObject 上的 `VideoPlayer` 组件（编辑器提供带预览的自定义 Inspector）覆盖常见
播放需求：

- **源**：`Source` 选择 `VideoClip` 资产（`Clip`）或网络地址（`Url`）；
  `PlayOnAwake`、`IsLooping`、`PlaybackSpeed`、`Volume`、`Mute` 控制行为。
- **渲染模式**（`VideoRenderMode`）：
  - `TextureOnly`——帧上传到引擎创建的 `Texture2D`，经 `Texture` 属性读取（UIRawImage
    直接显示，见[XGUI](ui-xgui.md)）；
  - `RenderTexture`——写入 `TargetRenderTexture`（后处理链或相机叠加消费）；
  - `MaterialOverride`——写入目标 `MeshRenderer` 材质的指定属性（`MaterialPropertyName`，
    如 `_MainTex`），适合世界内电视屏、广告牌。
- **音频输出**（`VideoAudioOutputMode`）：`None`（静音、无音频时钟）或 `AudioSource`
  （PCM 路由到指定或自动创建的 `TargetAudioSource`，复用音频系统的 3D 空间化与混音
  组，见[音频系统](audio.md)）。
- **状态查询**：`State` / `IsPlaying` / `IsPreparing` / `IsReady`、`Time` / `Length`
  （秒）。
- **事件**：`StateChanged`（状态机迁移）、`PlaybackFailed`（错误码 + 描述）、
  `Ended`（自然播完）。

## 异步 API

准备与跳转是异步的，返回 [XTask](../scripting/xtask.md)，可与游戏逻辑组合：

```csharp
await player.PrepareAsync(cts.Token);   // 打开流、探测流信息、分配解码器
player.Play();
await player.SeekAsync(12.5, cts.Token);
```

## 帧管线

控制 API（`PrepareAsync` / `Play` / `Pause` / `Stop` / `SeekAsync`）全部在主线程调用；
解码工作线程（线程池纤程）独占解码器，产出池化的 `VideoFrame`（零拷贝复用），主线程
在 `Update` 中按渲染模式上传。音频 PCM 经环形缓冲（`VideoPcmRing`）喂给目标
`AudioSource`。解码器经 `IVideoDecoder` 抽象，可替换；`FFmpegAudioFilter` 支持在解码
侧做音量/格式过滤。

## 错误处理

失败以错误码枚举（`VideoErrorCode`）+ 描述经 `PlaybackFailed` 事件上报（文件缺失、
不支持的编解码、设备丢失等），不抛异常打断游戏循环；`VideoException` 保留给同步 API
的即时错误。处理模式：

```csharp
player.PlaybackFailed += (code, message) => {
    // 降级：换占位图 / 重试流 / 提示用户
};
```

## 平台备注

FFmpeg 原生库按 RID 随播放器分发（Windows、Linux、macOS、HarmonyOS；各 RID 的许可
文本随库附带）。设备丢失/恢复时 GPU 上传的帧纹理会自动重建，播放状态在 `StateChanged`
中体现。
