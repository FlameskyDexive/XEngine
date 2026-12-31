# 2D Tilemap 与地形画笔

在 Package Manager 安装 **2D Tilemap & Terrain Painter**。也可以把整个
`com.xengine.2d.tilemap` 目录复制到游戏工程的 `Packages/` 下，重新加载工程。
只需这一个包。运行时组件在 `XEngine.Tilemaps` 命名空间，编辑器工具只在 Editor 程序集中。

## 画第一张地图

1. 选择 **GameObject → 2D → Terrain Tilemap**，或给空物体添加 **2D → Terrain Tilemap**。
   每个物体是一层。使用 XY 平面，局部 +Y 朝上，默认每格 1×1。可在本物体或父物体添加
   `Grid` 来设置格子尺寸。用多层的 Sorting Layer 和 Sorting Order 控制前后关系。
2. 选中图层。点击 Inspector 的 **Open Tile Painter**，或从 **Window → 2D → Tile Painter** 打开。
   初始自带草地、沙地、水面三支画笔。点击缩略图选择画笔。想精确放一张图时切换到 **Atlas**。
3. 在画板上拖动 **Paint**，**Erase** 或右键单击擦除，**Box** 框选填充，**Pick** 吸取，
   **Pan** 平移，滚轮缩放，**1:1** 回到原点。**Fill** 按上下左右替换连通区域。
   可以填空心轮廓，未封口或超过 65,536 格的区域不会写入。每笔可整笔撤销、重做。
4. 也可在 Scene 工具栏点画笔图标直接拖绘，按住 Shift 擦除。调色板图标打开选砖面板，
   四向箭头图标恢复变换工具。Scene 直接绘制使用选中的地形或单砖，框选等工具在画板使用。
5. 保存场景即可保存地形、规则和格子。游戏相机要对准图层，建议使用正交相机。
   [示例地图](../Samples~/Starter/README.md) 提供两层可编辑的小岛。

## 地形规则和自定义图集

**Terrain Tilemap** 是一体式图层，自带分块渲染。无需再添加内置 TilemapRenderer。
绘制时记录地形 ID，渲染时才决定用哪张图。增删和替换格子会更新覆盖其九宫格的
32×32 区块，支持负坐标。不同图层的地形分别计算。精确放置的单砖始终保留原图。

将等距无间隔的 Texture2D 拖给 **Atlas**，设定 **Columns** 和 **Rows**。图号从左上角 0 开始，
逐行向右再向下。在 **Brushes** 中给每种地形设置唯一的正整数 **Id**、名称和起始图号
**First Tile**。调整笔刷顺序不会改变已有格子的 ID。修改 ID 前应先迁移旧格子。
像素画建议使用最近邻采样。留空 Atlas 时提供 8 列 18 行的示例图集，三种地形分别从 0、47、94 开始。

| Mode | 图数 | 选择方法 |
| --- | ---: | --- |
| SidesAndCorners | 47 | 两条相邻直边都连接时才检查它们夹着的斜角，可形成凹角与外角 |
| Sides | 16 | 只看上右下左，适用于道路、围栏 |
| Corners | 16 | 只看右上、右下、左下、左上的斜向接触 |
| Single | 1 | 固定底图，也可按规则覆盖 |

相同地形相邻时，按上 1、右 2、下 4、左 8、右上 16、右下 32、左下 64、左上 128 相加。
Sides 直接使用低四位，Corners 使用高四位右移 4 位。47 图模式先剔除缺少任一相邻直边的斜角，
再用下列掩码在表中的位置作为偏移，第一项为 0。最终图号为起始图号加偏移。

```text
  0   1   2   3   4   5   6   7
  8   9  10  11  12  13  14  15
 19  23  27  31  38  39  46  47
 55  63  76  77  78  79  95 110
111 127 137 139 141 143 155 159
175 191 205 207 223 239 255
```

### 自定义覆盖规则

在 Inspector 添加 **Rule**。点击九宫格方向依次切换匹配、排除和忽略。在 **Brushes → Rules**
中设置 **Compare To**。0 匹配本地形，−1 匹配空格，正数匹配指定地形。
**Tile** 是图集绝对图号，**Variants** 从该图开始选择连续的变体，同一坐标的选择保持稳定。
例如在草地画笔中把 Compare To 设为 3，只要求右侧匹配，Tile 设为自制的右岸图号，
就能在水面左边沿使用该图。规则按列表顺序匹配，首条命中生效。全部忽略的规则会匹配所有格子。
没有命中时回到所选模式。缺少图号或 ID 的格子保留数据并跳过绘制。

本包针对方格邻接。相比 [Godot 地形连接](https://docs.godotengine.org/en/stable/tutorials/2d/using_tilesets.html#creating-terrain-sets-autotiling)，这里按每格一种地形加定向覆盖处理过渡，不求解整套多地形边角约束。
规则优先级和三态邻居参考 [Unity 2D Tilemap Extras 的 Rule Tile](https://docs.unity3d.com/Packages/com.unity.2d.tilemap.extras@4.0/manual/RuleTile.html)。
需要的边缘、凹角、过渡画面应由图集提供。

## 脚本

```csharp
using XEngine.Runtime;
using XEngine.Tilemaps;

[RequireComponent(typeof(TerrainTilemap))]
public sealed class PaintExample : MonoBehaviour
{
    public override void Start()
    {
        var map = GetComponent<TerrainTilemap>()!;
        map.FillRect(-4, -2, 4, 2, 1);
        map.SetCell(0, 0, 0);             // 擦除，邻格出现凹角
        map.FloodFill(0, 0, 3);           // 用水填入封闭的空格
        map.PaintLine(-4, 2, 4, 2, 2);
        map.SetTile(5, 2, 0);             // 手动固定图集第 0 张
        int tile = map.GetTileIndex(0, 0);
    }
}
```

运行时改动 Brushes 列表、规则或图号后调用 `map.Refresh()`。
`GetCell` 返回 0、正地形 ID 或按位取反的固定图号，可直接交给 `SetCell` 恢复。
在包目录执行 `python3 Tests~/validate.py --graphics metal` 或
`python3 Tests~/validate.py --graphics vulkan` 可通过已安装的 xengine CLI 验证临时工程。
