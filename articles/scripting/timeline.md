# Timeline 时间线

Timeline 在 `XEngine.Playables` 可编程播放图之上提供时间线创作（完整类型清单见
[API 参考 · XEngine.Playables](/api/XEngine.Playables.html)）：把动画、音频与自定义行为组织成
一条按时间调度的轨道图。

## PlayableGraph 基础

播放图的节点（Playable）与输出（PlayableOutput）可嵌套混合，由引擎帧循环按需驱动求值：
准备 → 播放/暂停 → 销毁。动画类 Playable 输出连接 `Animator`，实现片段级动态编排。

一般 gameplay 不直接操作图，而是通过 `.timeline` 资产创作；只有在编写自定义可播放行为
（脚本轨道、自定义混合）时才直接使用 `XEngine.Playables` 的类型。

## 轨道与剪辑

- **动画轨道**：绑定 Animator 的片段级编排，支持混合与覆写（Override）。
- **音频轨道**：与音频系统协同播放。
- **事件/自定义轨道**：通过 Playables 自定义行为扩展。

## 窗口工作流

时间线的编辑（轨道绑定、剪辑拖拽、预览与擦洗）在 **Timeline 窗口**完成——见编辑器手册
"Timeline 窗口"一章。

## 与 Animator / 音频的协同

动画轨道在运行时接管对应 Animator 的片段混合；音频轨道交由音频系统播放。两者都在图的求值
下统一推进，保证时间对齐。
