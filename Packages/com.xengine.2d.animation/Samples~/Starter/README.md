# Ribbon Fish：三骨蒙皮示例

![Metal 实测：绑定姿态、摆尾、换装、双骨 IK](poses.png)

从左到右：绑定姿态、播放至 0.4 秒、切换花色、用双骨 IK 改变尾尖位置。

1. 安装 **2D Animation**，将 [RibbonFish2D.cs](RibbonFish2D.cs) 复制到游戏的 `Assets` 下。
2. 在空场景的相机上挂 **Samples → Ribbon Fish 2D**。进入 Play。脚本设置正交相机并生成共享纹理、角色和动画，不需要额外图片、灯光或插件。
3. 按空格切换 Lagoon / Ember，按住 I 用 IK 控制尾尖，松开回到片段动画。

脚本创建 `Head/Middle/Fin` 骨链和 36 × 10 的网格（407 个顶点）。两套花色来自同一张纹理的不同区域。示例是运行时创建的；需要手工建骨，请看[单图制作指南](../../Documentation~/index.md#用一张图片制作骨骼动画)。
