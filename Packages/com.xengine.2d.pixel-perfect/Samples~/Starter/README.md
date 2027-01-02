# 横版与俯视相机样例

安装 **2D Feature**，或安装 **Tilemap** 和 **2D Navigation**。将 [Camera2DExamples.cs](Camera2DExamples.cs) 导入工程的 Assets。新建空场景，保留一台 Camera，添加 **Samples → Camera 2D Examples**。在 **Example** 选择关卡后运行。关卡在进入游戏时生成，不需要额外图片。

| 关卡 | 操作 | 观察 |
| --- | --- | --- |
| Platformer | 平台自动往返，A / D 平移。长按 S 并按 A / D 慢移。空格小跳，T 传送 | 远景循环，短跳不抬镜头，角色传送时无长距离追赶。 |
| TopDown | 用鼠标点地面，绕树走向四角。按 R 切换小房间。调整 Game 窗口大小 | 角色穿过树前和树后时遮挡改变。大地图限制整个可见区域，小房间居中。 |

在 Play 模式下选择相机查看自动添加的 Camera Follow 2D。横版同时启用像素对齐和裁切，俯视使用 Tilemap 的边界和网格 A*。
