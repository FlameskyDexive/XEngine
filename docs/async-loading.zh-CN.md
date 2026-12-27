# 异步资源、场景加载与物体实例化

游戏从主线程发起操作，帧循环会推进加载、构建物体、挂接场景并通知完成。Player 启动、编辑器进入 Play 和游戏内切换场景都使用分帧构建。

## 加载线程

在「项目设置 → Assets → 加载」中，「异步资源加载」控制 `AssetRef.Res` 遇到未缓存资源时是否先返回空值。「移动端后台线程加载资源」控制 Android、iOS 和 HarmonyOS 的资源读取、场景数据解析和 `DecodeAsync` 是否使用后台线程，默认开启。修改后重新构建并启动播放器。桌面端保持后台加载，Web 固定使用单线程。

关闭移动端后台线程后，仍可保留异步请求和分帧构建。每帧的资源队列默认有 4 毫秒软预算，单次读取或解码不能中途暂停，大资源仍可能造成长帧。对比两种配置时，在同一设备、相同场景下记录加载耗时和帧时间，并观察持续运行后的变化。

## 音频和视频

已有 GUID 时，直接传入资源引用。主线程发起请求，组件会在资源就绪后开始播放。用 `await` 等待播放请求处理完毕，或用 `.Forget()` 让业务继续执行。

```csharp
using XEngine.Async;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Video;
```

```csharp
music.Loop = true;
music.PlayAsync(new AssetRef<AudioClip>(musicId)).Forget();
effects.PlayOneShotAsync(new AssetRef<AudioClip>(clickId), 0.35f).Forget();
await player.PlayAsync(new AssetRef<VideoClip>(videoId));
```

对同一组件再次调用 `PlayAsync`、调用 `Stop()` 或禁用组件，会使上一次尚未完成的主音轨或视频请求失效。一次性音效可以重叠，禁用组件会丢弃待播放的一次性音效。视频播放请求返回时解码器可能仍在准备首帧。要切换画面，应等当前视频的 `Texture` 可用，并处理 `PlaybackFailed`。

## 资源与数据解析

`AssetDatabase.LoadAsync<T>` 接受 GUID 或 `AssetRef<T>`。相同资源共享一次读取，取消一个等待者不影响其他调用者。请求会优先于普通预取，支持并发读取的后端可同时处理新请求和预取。加载失败或类型不符时会抛出异常。贴图会等到上传完成再返回。

例如，项目用带有 `Json` 字符串的 `ChapterData` 资产保存剧情。下面的代码在引擎帧循环内调用。

```csharp
var chapter = await AssetDatabase.LoadAsync<ChapterData>(chapterId, token);
var book = await AssetDatabase.DecodeAsync(chapter.Json,
    static json => System.Text.Json.JsonSerializer.Deserialize<Book>(json), token);
```

解码函数只处理独立数据或不可变快照。启用后台加载时，解码在工作线程上执行，随后回到主线程。单线程模式直接在调用线程执行解码。不要在解码函数中访问场景、组件或 GPU。等待结束后应核对场景和对象是否仍有效。

需要生成 CPU 遮罩时，可使用 `var (texture, pixels) = await AssetDatabase.LoadTextureWithPixelsAsync(id, token);`。若仍有未压缩的上传源数据，可直接使用这份只读内存。已完成上传或使用压缩纹理时，`pixels.IsEmpty` 可能为真。提取所需区域后应释放对原始像素的引用。

## 首次渲染

桌面、iOS 和 HarmonyOS 的 Player 在加载初始场景期间准备渲染设置依赖。初始场景激活、文字更新和覆盖层 UI 构建共用场景加载预算。预算耗尽时保留启动清屏，等待布局或几何构建完成后再提交相机。离屏渲染和已有场景间的切换不走这一流程。分析启动时请同时检查首次相机帧、启动期间所有长帧和用户能看到的首帧时间。

## 实例化

在 `MonoBehaviour` 里可以直接调用 `InstantiateAsync`。移植 Unity 脚本时可用别名保留 `Object.InstantiateAsync` 和 `Vector3` 写法。

```csharp
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using Object = XEngine.Runtime.EngineObject;
using Vector3 = XEngine.Vector.Float3;
```

在异步方法中可等待整个批次。结果顺序和传入的位姿顺序一致。位置、旋转数组各自循环使用。传入组件时会复制它所属的物体，并返回每个副本上对应的组件。

```csharp
var copies = await Object.InstantiateAsync(original, 3, parent,
    new Vector3[] { new(0, 0, 0), new(2, 0, 0) },
    new Quaternion[] { Quaternion.Identity });
```

游戏手里只有预制体 GUID 时，直接传资源引用。这样调用方无需同步解析资源。已经持有 `PrefabAsset` 时可直接调用 `await prefab.InstantiateAsync()`。

```csharp
var op = Object.InstantiateAsync(new AssetRef<PrefabAsset>(prefabGuid),
    count: 3,
    parameters: new InstantiateParameters { parent = parent, worldSpace = false },
    cancellationToken: token);
GameObject[] instances = await op;
```

- `InstantiateParameters.parent` 是 `Transform`。指定父节点后，使用父节点所在场景。无父节点时使用 `scene` 或当前场景。
- 只传父节点时沿用原物体的局部变换。传父节点和显式位姿的简写重载使用世界坐标。传 `InstantiateParameters` 时由 `worldSpace` 控制。
- 复制现有物体时默认会在调用时序列化一次快照。若能保证完成前原物体保持不变，设置 `originalImmutable = true` 可将快照推迟到帧调度阶段。预制体直接复用序列化数据。
- 设置 `op.allowSceneActivation = false` 可暂缓挂接。准备好后 `op.progress` 为 0.9，`op.IsWaitingForSceneActivation()` 返回真。允许激活后各副本按预算加入场景，全部完成才能拿到 `op.Result`。
- 可通过 `op.completed`、`op.isDone` 或 `await` 观察完成。取消或失败时检查 `IsCanceled` 和 `Error`，等待方会收到相应异常。调用 `Cancel()` 会清理该批次已创建的物体。已运行的脚本回调可能产生其他副作用。
- `AsyncInstantiateOperation.SetIntegrationTimeMS(2f)` 设置每帧共享的实例化时间目标，默认 2 毫秒。单个节点的组件回调及单份层级的最终挂接无法中途暂停。显式调用 `WaitForCompletion()` 会阻塞并解除激活等待，正常游戏流程应使用 `await`。

## 场景切换

直接使用 `await Scene.LoadSceneAsync(sceneGuid)` 或传入 `AssetRef<Scene>`。如果过场需要等待玩家确认，可在开始加载时暂缓激活。

```csharp
var load = Scene.LoadSceneAsync(sceneGuid);
load.allowSceneActivation = false;
load.BeforeActivation += scene => CopySettingsTo(scene);

// 玩家确认时执行
load.allowSceneActivation = true;
Scene activeScene = await load;
```

`BeforeActivation` 在新场景构建完成、旧场景仍可访问时执行。回调抛出异常会中止此次切换并保留旧场景。再次请求加载会取消尚未激活的旧请求。等待玩家确认期间可在 Update 里读取进度，允许激活后再等待完成。

可对照 [Unity 6 物体异步实例化](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Object.InstantiateAsync.html)、[实例化参数](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/InstantiateParameters.html) 与 [异步实例化操作](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AsyncInstantiateOperation.html)。
