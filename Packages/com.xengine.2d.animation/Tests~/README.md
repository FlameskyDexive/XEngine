# 2D Animation 验证

## 第十阶段：原生蒙皮

macOS 在仓库根目录运行：

```sh
python3 -B 'Packages/com.xengine.2d.animation/Tests~/validate-skin-mac.py' all
```

可将 `all` 改为 `solution`（完整构建）、`cpu`（Release 播放与分配）、`metal`（编辑器接口与 Metal 离屏像素）。脚本要求 MacData 已挂载、`tmp` 可写且有超过 16 GiB 空间，独立副本结束后清理。`metal` 和 `all` 可加 `--preview 新文件名.png`，只在测试成功时导出四帧实测图，不覆盖已有文件。

- `SkinChecks.cs`：混合及纯骨骼片段、四骨上限、导入网格、相对绑定、权重、三种 IK、图库依赖、场景快照和 153 顶点热路径。
- `SkinProbe.cs`：建骨与笔刷撤销、旋转录制、移动、镜像、子矩形换装、禁用和再启用、离屏及重新入镜、示例四帧。直接调用编辑器 API，不模拟真实鼠标。

## 第五阶段增加的检查

- 用真实场景的 FixedUpdate 和 Update 验证到达、最后方向、角色接管、松键和一次渲染帧内的零步与多步情况。
- 同格追踪用实际 A* 计数验证无重复搜索。覆盖跨格、偏离路径、修改网格、六个六边形相邻方向与负坐标。新增同格 SetDestination 预热后三轮各 10,000 次，当前线程分配均为 0 B。
- 编辑器验证同时导入 Hero、Stand 和 150 帧 Long.aseprite。通过实际片段保存、取消、重新加载、批量改时长、图集缩放与平移测试。

## 运行时基准记录

在隔离的引擎源码副本中运行，保留仓库的 GC 和分层编译配置。macOS 上按仓库 AGENTS.md 把副本、构建产物、临时目录和缓存放在 MacData 独立测试目录中，结束时一并清理。

```sh
dotnet run --project 'Packages/com.xengine.2d.animation/Tests~/AnimationProbe.csproj' -c Release --disable-build-servers
```

测量环境为 Apple M4、macOS 15.8.3 arm64、.NET 11.0.1、Release、Server GC。测量两次，每次启动新进程。每项预热 2,048 次，之后独立记录三轮，每轮 10,000 次。每轮用 `GC.GetAllocatedBytesForCurrentThread()` 计量，非零即失败。下表每项每轮均测得 **0 B**，Gen0 和 Gen1 回收次数增量均为 0。

| 测量路径 | 第一次运行的三轮 ns/op | 第二次运行的三轮 ns/op |
| --- | ---: | ---: |
| Animator2D playback | 545 / 53 / 48 | 611 / 56 / 52 |
| Animator2D.Play(clip) + playback | 137 / 138 / 139 | 146 / 150 / 151 |
| 64 Animator2D, shared clips | 2234 / 2197 / 2073 | 2113 / 2095 / 2095 |
| Animator2D.Play + authored event | 215 / 218 / 205 | 220 / 223 / 219 |
| A\* + agent move + Animator2D + playback | 5445 / 5490 / 5414 | 7328 / 6129 / 6069 |
| Animator2D.Update | 122 / 121 / 124 | 126 / 130 / 124 |
| Animator2D + playback | 188 / 186 / 183 | 194 / 194 / 195 |
| Move + directional switch + Animator2D | 3531 / 3494 / 3477 | 3795 / 3821 / 3734 |
| Move + directional switch + Animator2D + playback | 3487 / 3485 / 3505 | 3756 / 3913 / 3739 |
| Animator2D.Play(name) + playback | 279 / 283 / 279 | 299 / 298 / 297 |

- 64 人组每次操作推进 64 个独立 Animator2D 的播放时钟，共享动画片段，一半循环播放，另一半在单次播放结束后保持最后一帧。单人测试还验证不等长帧、空引用清屏、循环和单次播放停帧、拖帧、暂停、续播和速度倍率。另测了包含一次简单计数回调的片段。
- 移动测试交替改变方向。寻路测试在 5 × 3 网格的相邻两格间往返，每次重新设目标并完成移动。额外断言覆盖遮挡、到达、朝向、跳跃、落地、外部动作、手动播放和片段列表更换。
- 计时受 JIT、系统负载等影响，保留每轮原始读数。这里只测当前线程上已预热的调用，不包含首次绑定、场景和资源加载、渲染、任意游戏脚本的开销、编辑器操作或整个物理世界的步进。

## 编辑器

构建 XEngine.sln，并让同一构建的 `xengine` 命令在 PATH 中可用。使用 `python3 -B 'Packages/com.xengine.2d.animation/Tests~/validate.py'` 启动临时工程和无窗口 Metal 编辑器。

脚本在测试工程中生成普通 PNG 和带标签、无标签的 Aseprite 文档。验证切片、透明帧、标签顺序与时长、导入设置、外部引用、时间轴模型、另存、事件保留、独立绑定 Animator2D、组件检查器的播放和拖帧、原图恢复、无状态机资源生成、撤销和重做。然后更改原始帧时长，重新打开工程和场景，检查 GUID、独立片段、绑定列表、追加片段、设为默认、Animation 窗口和 Play 模式下的 SpriteRenderer 输出。不会模拟鼠标拖动或评估屏幕布局。
