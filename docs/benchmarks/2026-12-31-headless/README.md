# 无头运行帧率与编辑器空闲开销

环境为 Apple M4（10 核）、macOS 15.8.3、.NET SDK 11.0.101、.NET 11.0.1 Arm64、Release。

## 运行时

运行 `dotnet run --file Tools/benchmark_headless.cs -c Release`。追加 `-- --check-only` 可只跑回归检查。

旧实现只在写入遥测时记录帧开始时间，关闭遥测后限速计算失效。在带计数脚本的最小场景中，
目标 60 FPS 的 60 次更新在 25.6 ms 内跑完。现在限速和遥测都能独立启用计时。
固定步长回放按机器速度运行，同时遵守显式指定的实际时间上限。

BenchmarkDotNet 0.15.8 使用 InProcess，预热 3 轮、测量 8 轮，每轮一次完整启动、12 帧模拟和退出，
包含 11 次等待。分配量按完整运行统计，开启遥测的组包含 JSON 写入。

| 遥测 | 平均耗时 | 99.9% 置信区间半宽 | 标准差 | 托管分配 |
| --- | ---: | ---: | ---: | ---: |
| 关闭 | 197.7 ms | 1.50 ms | 0.78 ms | 21.02 KB |
| 开启 | 198.0 ms | 1.53 ms | 0.80 ms | 32.91 KB |

两次独立运行中，关闭遥测的均值分别为 197.1 和 197.7 ms，开启遥测均为 198.0 ms。
系统调度和休眠精度会影响实际帧率。

## 无头编辑器

运行 `python3 Tools/validate_headless_editor.py Build/Editor/Release/net11.0/XEngine.Editor`，
验证启动、工程锁、场景与 Prefab 编辑、保存回读、撤销和脚本编译失败处理。

在空工程上使用 `--headless --serve --project`，完成 MCP 初始化和首次 `runtime_state` 后等待 3 秒。
用 `ps -p <pid> -o time=` 每隔 3 秒采样进程累计 CPU 时间。三段实耗为 3.015、3.011 和 3.017 秒，
每段 CPU 时间增量均低于命令的显示精度。随后发送 130 个不同 ID 的 `runtime_state` 请求，全部收到回复。
关闭标准输入后进程正常退出。带自定义后台任务的工程可能有额外开销。
