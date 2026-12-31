# 2D Tilemap 与地形画笔

在 Package Manager 安装 **2D Tilemap & Terrain Painter**。也可以把整个
`com.xengine.2d.tilemap` 目录复制到游戏工程的 `Packages/` 下，重新加载工程。
只需这一个包。运行时组件在 `XEngine.Tilemaps` 命名空间，编辑器工具只在 Editor 程序集中。

## 画第一张地图

1. 选择 **GameObject → 2D → Terrain Tilemap**，或给空物体添加 **2D → Terrain Tilemap**。
   每个物体是一层。使用 XY 平面，局部 +Y 朝上，默认每格 1×1。可在本物体或父物体添加
   `Grid` 来设置格子尺寸。用多层的 Sorting Layer 和 Sorting Order 控制前后关系。
2. 选中图层，在 Inspector 点击 **Open Tile Painter**，或从 **Window → 2D → Tile Painter** 打开。
   **Layer** 菜单切换绘制目标，**+ Layer** 在同一父物体下新建一层，沿用当前层的局部变换、
   网格尺寸和 Sorting Layer，Sorting Order 加 1。浏览 Project 里的素材时，画板保持上一次的目标。
3. 新图层会显示空白选图区。点击 **选择图集… / Choose atlas...**，或把 Project 中的 PNG 原图拖到
   图层栏下方的大框里。已有图集时，拖动纹理也会显示这个框。请选原图，展开后的小图是单个 Sprite。
4. 在 **图块 / Atlas** 检查列数和行数。以已按 24 像素切好的 `Starter24.png` 为例，
   应显示 **8 × 18**。如果只显示一格，点 **切成 8 × 18 / Slice 8 × 18**，
   或点 **切片… / Slice... → 24 px**。点一块图，在下方方格或 Scene 里拖动即可绘制。
5. 对于符合示例布局的图集，点 **自动地形 / Terrains**，再选草地 Meadow、沙地 Sand 或水面 Water。
   用草地画一个圈，按 **G** 点击圈内填满，再按 **B** 并按住 **Shift** 挖一格，
   即可看到凹角随之出现。补回这一格，凹角自动消失。其他布局需先配置下方的地形规则。
6. 保存场景即可保存地形、规则和格子。游戏相机要对准图层，建议使用正交相机。
   [示例地图](../Samples~/Starter/README.md) 提供两层可编辑的小岛。

## 从 Unity Tile Palette 上手

Scene 工具栏的画笔图标进入绘制模式，调色板图标打开 Tile Painter。将鼠标放在 Scene、
画板或选砖区再按快捷键。画笔、选择的图块和图层由 Scene 与面板共用。Play 时暂停编辑。

| 按键 | 工具 | 操作 |
| --- | --- | --- |
| B | Paint | 拖动铺砖，快速斜向拖动也能画出连续边界 |
| U | Box | 按住左键拖出矩形，松开填入地形或重复图案 |
| I | Pick | 单击吸取一格，拖框吸取一组，成功后切回画笔 |
| D | 橡皮 / Erase | 拖过的格子会被擦掉。在上方图集中拖选可改变橡皮尺寸，保持擦除模式 |
| 选中橡皮后按住 Shift 拖动 | 框擦 / Box Erase | 也可直接点工具栏的「框擦」。拖出红框，松开鼠标时只擦当前层，整次操作可一步撤销 |
| G | Fill | 用单砖或地形替换四向连通区域，未封闭的空白区域不写入 |
| 中键拖动 | 临时平移 | 在 Scene、画板或上方图集按住滚轮拖动。松开后继续使用原来的工具，图层和笔刷保持不变 |
| Shift | 临时擦除 | 配合画笔擦一笔。用 U 框填时，松开鼠标前按住 Shift 可切换成框擦 |
| Ctrl / Cmd | 临时吸取 | 按住后单击或拖框，临时取样 |
| Esc | 退出 Scene 绘制 | 拖框中按 Esc 取消本次框选。空闲时按 Esc 恢复变换工具 |

画板还支持右键单击擦除、滚轮缩放、**1:1** 回到原点。没有中键时可选 **平移 / Pan** 再用左键拖动画板。
在框填、框擦或取样途中按下中键会取消未提交的框选。已画出或擦掉的部分仍能一步撤销。
拖框时移出画板松开会取消本次框选。先确认面板顶部的目标图层，擦除不会删除图层本身。

### 撤销和重做

用画板右上角的 **撤销 / Undo** 和 **重做 / Redo**。鼠标悬停可查看下一步操作和编辑器快捷键。
按钮与 **编辑 / Edit** 菜单共用整个编辑器的历史，其他对象上的操作也会按时间顺序撤销。

- Mac 默认用 **⌘Z** 撤销、**⌘Y** 重做。指针在已配置图集的画板网格、选砖区或 Scene 视图上时，
  也可按 **⇧⌘Z** 重做。自定义的重做快捷键及已有键位绑定优先。
- 其他桌面平台默认用 **Ctrl+Z** 和 **Ctrl+Y**。
- 松开鼠标后，整笔拖绘或擦除占一步。每次框填、连通填充、在画板里换图或切片也各占一步。
  选砖、取样、平移、缩放和无变化的笔画不会产生记录。撤销后进行新编辑会清空重做记录。
- 切换场景或重载脚本会清空历史。

悬浮时预览落笔后的瓦片及相邻地形变化，红框表示擦除。预览不会写入场景。超过 256 格的选区
或连通块仅提示范围或光标，框填和连通填充单次最多 65,536 格。

## 导入图集和组合画笔

1. 将 PNG 导入工程，从 **Project** 拖到 **Tile Painter** 的图层栏下方，在高亮框内松手。
   空层会直接生成选砖面板。在已有格子的图层换图时，可选新建图层或替换当前图集。
   同一层只绑定一张图集，替换时保留图号和规则。
2. 已有规则网格的 Multiple Sprite 图集优先沿用切片。未切片时尝试能整除宽高的常用方格，
   先试 32 像素。检查 **Atlas** 显示的列数和行数，可用 **Slice** 切换尺寸，
   也可以在 Inspector 改 **Columns** 和 **Rows**。这个操作只配置图层，不改原图和导入设置。
3. 在 **Atlas** 中点击单砖，或按住左键拖选矩形。滚轮上下翻动，Shift + 滚轮横移，
   **Expand** 展开图集，**Board** 恢复画板。组合笔刷最多 4,096 格，左上角对准落笔格。
   拖绘按整组间距平铺，框填裁掉越界的部分。吸取地图上的图案时跳过空位，地形会按新邻居重新衔接。
4. **Atlas** 选的是固定图块。要自动接边，请在 **Brushes** 配好地形后选 **Terrains**。
   可复用 Unity 工程里的规则网格 PNG。Unity 的 Tile、Rule Tile 资产和场景需要在 XEngine 重新配置。

## 地形规则和自定义图集

**Terrain Tilemap** 是一体式图层，自带分块渲染。无需再添加内置 TilemapRenderer。
绘制时记录地形 ID，渲染时才决定用哪张图。增删和替换格子会更新覆盖其九宫格的
32×32 区块，支持负坐标。不同图层的地形分别计算。精确放置的单砖始终保留原图。

将等距无间隔的 Texture2D 拖给 **Atlas**，设定 **Columns** 和 **Rows**。图号从左上角 0 开始，
逐行向右再向下。在 **Brushes** 中给每种地形设置唯一的正整数 **Id**、名称和起始图号
**First Tile**。调整笔刷顺序不会改变已有格子的 ID。修改 ID 前应先迁移旧格子。
像素画建议使用最近邻采样。旧场景和脚本生成的非空地图仍可使用内置的 8 列 18 行示例图集，三种地形分别从 0、47、94 开始。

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
