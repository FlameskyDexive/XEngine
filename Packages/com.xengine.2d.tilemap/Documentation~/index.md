# Tilemap

## 安装与升级

在 Package Manager 里安装 **Tilemap**（`com.xengine.2d.tilemap`），即可使用绘制、地形、渲染和 2D 碰撞。
也可以安装 **2D Feature**，一次装好 Tilemap、2D Navigation 和其他 2D 工具。`Grid` 始终内置。

- **程序集**　游戏脚本引用 `XEngine.2D.Tilemap.Runtime`，编辑器扩展可另行引用 `XEngine.2D.Tilemap.Editor`。
  图层、渲染器、碰撞器和 Tile 资源使用 `XEngine.Runtime` 命名空间。TileSet、地形和规则数据使用 `XEngine.Tilemaps`。
- **升级场景**　使用配套的新版编辑器。原先使用内置 Tilemap 的项目也需要安装本包。
  如果项目清单固定了旧版本，请在包管理器中更新到 Tilemap 0.2.1 或 2D Feature 0.2.8。对工程内嵌的旧包，
  请关闭编辑器，将旧目录备份到工程外，再放入整个新版目录。不要叠加两套源码。
  旧场景和资源按保存的类型名加载，原有地形 ID、格值、排序和引用保留。旧版内置图层运行时生成的未保存格子需要由原脚本重新生成。
- **升级脚本**　把 `TerrainTilemap`、`TerrainTilemapRenderer`、`TerrainTilemapCollider2D` 分别改成
  `Tilemap`、`TilemapRenderer`、`TilemapCollider2D`。`TerrainTile`、`AnimatedTerrainTile`、`PrefabTile`
  分别改为 `Tile`、`AnimatedTile`、`GameObjectTile`。原来使用 `NavMeshAgent2D` 或 `CalculatePath` 的项目还需安装 2D Navigation。
  引入 `using XEngine.Runtime;` 后，原有的 `map.CalculatePath(...)` 调用仍然有效。

## 画第一张地图

1. 选择 **GameObject → 2D → Tilemap**。菜单会复用或创建父级 Grid，并在子物体上添加
   **Tilemap** 和 **Tilemap Renderer**。也可以手动给空物体添加这两个组件。
   每个物体是一层。使用 XY 平面，局部 +Y 朝上，默认每格 1×1。可在本物体或父物体添加
   `Grid` 来设置格子尺寸。用多层的 Sorting Layer 和 Sorting Order 控制前后关系。
2. 选中图层，在 Inspector 点击 **Open Tile Palette**，或从 **Window → 2D → Tile Palette** 打开。
   **Layer** 菜单切换绘制目标，**+ Layer** 在同一父物体下新建一层，沿用当前层的局部变换、
   网格尺寸、共享 TileSet、渲染模式和 Sorting Layer，Sorting Order 加 1。未绑定 TileSet 的自定义图集会复制切片和地形设置。
   浏览 Project 里的素材时，画板保持上一次的目标。
3. 新图层会显示空白选图区。点击 **选择图集… / Choose atlas...**，或把 Project 中的 PNG 原图拖到
   图层栏下方的大框里。已有图集时，拖动纹理也会显示这个框。请选原图，展开后的小图是单个 Sprite。
4. 在 **图块 / Atlas** 检查列数和行数。以已按 24 像素切好的 `Starter24.png` 为例，
   应显示 **8 × 18**。如果只显示一格，点 **切成 8 × 18 / Slice 8 × 18**，
   或点 **切片… / Slice... → 24 px**。点一块图，在下方方格或 Scene 里拖动即可绘制。
5. 对于符合示例布局的图集，点 **自动地形 / Terrains**，再选草地 Meadow、沙地 Sand 或水面 Water。
   选 **画笔 + 自由** 用草地画一个圈，按 **G** 点击圈内填满，再按 **P** 回到自由绘制，按住 **Shift** 挖一格，
   即可看到凹角随之出现。补回这一格，凹角自动消失。其他布局需先配置下方的地形规则。
6. 保存场景即可保存地形、规则和格子。游戏相机要对准图层，建议使用正交相机。
   [示例地图](../Samples~/Starter/README.md) 提供两层可编辑的小岛。

## 在 Tile Palette 里管理网格

也可以直接打开 **Window → 2D → Tile Palette**。没有选中图层时，拖入纹理、TileSet、Tile、Sprite 或 Prefab 即可新建首层。
先选中一个已有的 Grid，就会在它下面创建 Tilemap。已有内容时，拖入另一个 TileSet 可选择新建图层或替换本层的引用。

- **Grid** 按钮编辑当前层使用的网格。**Cell Size** 的 X 和 Y 是世界单位下的局部格宽和格高，必须大于零。
  **Cell Layout** 可选 Rectangle、Isometric 或 Hexagon。旧图层没有 Grid 时，可以在本层添加。
- 地面和墙可以使用不同的 TileSet，同时挂到同一个 Grid 下。改一次 Grid，两个图层在 Scene 的格子位置就会一起更新。
  请将两层的局部变换保持一致。Tile Palette 下方的方格画板按逻辑格子显示，实际布局到 Scene 中查看。
- **Slice** 调整图片中一格占多少像素。改格子在场景中的尺寸只用调整 Grid。

## 更换图集、重新切片和恢复引用

1. 已有地图可以在 **Tile Palette** 拖入新 PNG，选择替换当前图集。使用共享 TileSet 时，在图层或 TileSet 的 Inspector 中更换 **Atlas**。核对新图的 **Columns** 和 **Rows**。
2. 新图集首次绑定时会记录每个图块的像素指纹。旧工程准备覆盖同名 PNG 时，先在 Inspector 点 **记录当前图块位置** 并保存。直接换到另一张 PNG 时，旧图仍可读取就能自动比较。重新导入同一资源后，打开图层、Tile Palette 或 TileSet 会检查变化，取消后可点 **检查重导入的图块** 再次打开。
3. 匹配时优先保留像素相同的原位置，再寻找唯一相同的图块。对于重复、修改或缺失的图块，点选新图上的位置，会自动跳到下一处。也可以指定编号、让某个 ID 留空，或者让未匹配项沿用原位置。不能整格切分、缺少旧指纹和没有 RGBA8 缓存时需要手动确认。
4. 确认后点 **应用图块映射**。共用该 TileSet 的图层会一起生效，支持撤销和重做。希望所有格子直接使用新顺序时，选 **改为全部按位置替换** 并确认。撤销可以恢复映射和资源引用，外部覆盖掉的 PNG 像素需要自行保留备份。

画板按逻辑 ID 排列，新图块追加在末尾。格子、16 / 47 格模板、手绘接边、碰撞与 Move Cost 继续使用原 ID。
脚本用 `map.ResolveAtlasIndex(id)` 查实际贴图位置，返回 -1 表示该 ID 未分配。按图片实际行数取 UV 时使用
`map.TextureRows`。直接绑定的 Sprite 和独立动画里的 Sprite 仍沿用自己的资源引用。

## 多个图层共用 TileSet

1. 在已配置好图集和笔刷的 Tilemap 上点 **另存为 TileSet**。项目会新增一个独立的 `.asset` 并关联到当前图层。
   也可以用 **Assets → Create → 2D → TileSet** 新建。在其他图层将资源拖到 **TileSet** 字段。
2. 通过 **编辑共享 TileSet** 打开资源。修改后点击 **Save Asset**。清空图层的 TileSet 引用可恢复该层原来的图集和笔刷。
   已经画好的格子保留原编号，替换资源时应保持地形 ID 和图块编号一致。
3. **Tiles** 里的 **Index** 对应从 0 开始的逻辑图块 ID。可绑定一个 `Tile` 资源来覆盖外观，
   也可以只填 **Tag**、**Footstep**、**Move Cost** 和 **Damage**。游戏脚本通过 `map.GetTileData(x, y)` 读取，
   脚步声播放和伤害由游戏决定。同一索引以第一条配置为准。
4. **Collision Rules** 定义多个图层共享的默认碰撞。图层保留自己的过滤列表和碰撞规则。
   来源和 ID 相同时图层规则优先。用脚本批量修改 TileSet 后调用一次 `set.Refresh()`。

## 批量设置图块属性

切换到 **图块 / Atlas**，可先框选多格，再点属性按钮和 **应用选区 / Apply Selection**。
也可以先点属性按钮，在图集里直接点选或按住左键拖刷，右键取样。松开鼠标提交一次，Esc 可取消当前拖刷。
再点一次属性按钮退出，或点 **图块 / Atlas** 返回选图。修改图集索引会影响已放置的相同图块。

- **碰撞 / Collider Type** 操作当前层的 Tilemap Collider 2D。缺少组件时先点添加，默认实心。
  可选无碰撞、整格、左上或右上斜坡。自定义多边形在 Inspector 编辑。图集角标依次使用 `-`、`#`、左右斜线和 `P`。
  本层的图块规则优先于 TileSet 的同编号规则，地形的整类通行设置仍然有效。
- **通行代价 / Move Cost** 改动共享 TileSet，松手后自动保存，可撤销和重做。还未绑定时点 **从本层创建 TileSet**。
  **禁行** 写入 0，显示 X。**普通** 写入 1，也可填其他正数。碰撞和寻路可以独立设置。

## 直接在图集上画接边

图块可以放在图集中的任意位置。以一条路为例，孤立路块在第 6 号、横向路段在第 2 号、朝上和向右的弯道在第 9 号。

1. 打开 **Tile Palette → 地形规则 / Terrain → 画接边 / Paint Rules**，也可以右键图块选 **画接边**。
   在下拉菜单选择 **+ 新地形** 或已有地形。新地形会在第一次落笔时创建，第一块图是缺少匹配规则时使用的默认图。
2. 选 **四边 / Sides**。点击第 6 号图块中心，表示四边都不连。给第 2 号图块涂上左、右两侧，
   涂亮第 9 号图块的上边和右边。蓝色表示该方向必须连接同一种地形，灰色表示该方向不能是同一种地形。
   **四角 / Corners** 只检查对角，**八向 / All 8** 同时检查四边和四角。未参与匹配的方向不影响选图。
   方向选项只作用于接下来涂改的图块。八向会检查全部对角，包括两条相邻直边没连上的对角。
3. 点 **绘制地图 / Paint Map**，在画板或 Scene 里画路。移动或擦掉邻格，路面会重新接边。
   需要继续编辑时，先在 **自动地形** 选中这支画笔，再打开 **画接边**。

左键可连续涂画。右键点边角擦掉连接，右键点中心删除该图块的规则。按住 Shift 或选 **擦除** 可连续擦边。
松手提交一次，Esc 取消当前拖动。金色中心标明默认图。相同条件下最后修改的图块优先，橙色中心提示被遮住的重复规则。
没有绑定 TileSet 时修改当前层，绑定后修改会自动保存到共享 TileSet，可撤销和重做。

### 多地形过渡

例如一块长草的河岸图，右侧接水，右上角接沙，左侧必须没有图块。

1. 在 **画接边** 的 **中心 / Center** 选择草地 Meadow。已有的地形可以直接加过渡。
   如果要从零开始，先用 **+ 新地形** 点一块普通草地作为默认图，再改旁边的河岸图。
2. 在 **接边 / Edges** 一行点 Water，再点河岸图的右边。点 Sand，再点同一张图的右上角。
   点 **空格** 再点左边。无须移动图集中的任何图片。切换接边颜色不会改变中心地形。
3. 点 **绘制地图**。在地图上画草地，右侧画水，右上角画沙并保持左侧为空。满足这三个条件时，
   中间的草地自动显示这张河岸图。移走右上角的沙，会重新匹配其他河岸规则或使用原来的地形模板。

| 接边画笔 | 匹配条件 |
| --- | --- |
| 地形名称 | 相邻格必须是指定地形。图块上用颜色和地形编号标记。更多地形可以从 **更多…** 选取 |
| 同类 | 相邻格与中心地形相同 |
| 不同 | 相邻格与中心地形不同，空格也满足 |
| 空格 | 相邻格没有放置任何图块。标记为 0，手动放置的 0 号图块不算空格 |
| 任意 | 对这个方向没有要求 |

在未标记的图块上先画指定地形或空格，其他方向默认是 **任意**。先用 **同类** 或 **不同** 则沿用原来的接边画法，
其他方向默认是 **不同**。默认选取指定地形时会开启八向，手动选过四边或四角后会保留你的选择。
在已有过渡图块上更换方向模式，只改变接下来能涂的方向，其他已经画好的接边保留。
按住 **Alt**（Mac 上的 **Option**）点击边角可以取样。右键或 Shift 拖刷可把过渡条件清成任意，
清掉最后一个条件会删除该过渡规则。原有同类画笔的擦除仍会把相连改为断开。

画接边时，指定地形或空格的方向越多，规则越靠前。数量相同时，检查方向更多的优先，再按最近一次编辑排序。
完全相同的条件会显示橙色提示。原有 Inspector 的 Compare To 和多变体规则仍可用。
未匹配任何规则时，已有地形继续使用原来的 16 格、47 格模板或单格默认图。

### 已按顺序排列的图集

**地形规则 / Terrain** 里仍可选连续图块的起点，或按行框选一块区域，点 **创建地形**。
四边或四角使用 16 格，边角使用 47 格，也支持框选 48 格并跳过最后一格。顺序见下方的邻接规则。
模板预览的白点表示当前格，蓝点表示相连的邻格。只有这些模板要求素材按邻接掩码顺序排列。

## 画动画和预制体

打开 **Window → 2D → Tile Palette**，选好目标 Tilemap。把 Project 中的一个 Tile 资源拖到调色板上，
再到 Scene 里绘制。可以直接往空图层画，也可以先把资源填入 **TileSet → Tiles → Tile**。
后一种方式会沿用已有的 Index、碰撞和通行代价。图集画笔和自动地形解析到同一索引时也会使用该资源。

### 水面

1. 在图集中框选至少两格，点 **动画砖 / Animated Tile**，预览并调整 FPS，再点 **创建动画砖**。
   播放顺序从左到右、从上到下。也可在选区内右键快速创建。新资源会在 Project 中保存并自动选为画笔。
   可整除切片的 Project 纹理会保存为独立的 Sprite 帧，换一张图集仍能使用。内置图集和无法均分的图集记录格子编号，需使用相同布局。
   需要自定义帧顺序时，用 **Assets → Create → 2D → Animated Tile** 新建资源，依次将切好的 Sprite 填进 **Animated Sprites**。
2. **Frames Per Second** 是基础帧率。把 **Minimum Speed** 和 **Maximum Speed** 都设为 1，所有格子同步。
   两者不同时，每格会根据坐标得到固定的播放速度。**Start Frame** 从 0 开始，**Start Time** 是秒偏移。
3. **Loop Once** 在最后一帧停止。**Pause Animation** 显示起始姿势。图层的 **Animation Frame Rate** 是整体倍率，0 暂停。
   动画使用图层时钟，同层新画的水面会和原有水面同步。换帧保留碰撞和格值。
4. 用 `map.GetAnimationFrameCount(x, y)`、`map.GetAnimationFrame(x, y)` 和 `map.GetSprite(x, y)` 查询。
   旧脚本的 `Frames` 和 `GetFrame(seconds)` 仍可用。填写 **Animated Sprites** 后优先使用它，空帧会隐藏图像。

### 宝箱

- 直接拖一个 Prefab 或 Sprite 到 Tile Palette，会创建 GameObject Tile 或 Tile 并切回场景绘制目标。
  同目录、同名且引用同一源资源的图块会复用。删除图层或撤销绘制会保留 Project 中的资源。
- **Assets → Create → 2D → Tile** 的 **Game Object** 字段可以绑定 Prefab。给 Tile 设置 **Sprite** 后，
  它会和实例一起显示。也可以创建 **2D → GameObject Tile**，将宝箱拖到 **Prefab**，
  给 **Sprite** 设置仅在编辑时显示的预览图。直接绘制且没有预览图时，编辑器显示琥珀色方块。
  绑定 TileSet 时可以用对应的图集格作为底图。
- 进入 Play 后，每格会在 Tilemap 下生成一个实例，位置对齐格子中心，保留预制体中的脚本、旋转、缩放和子物体。
  预制体的脚本在编辑绘制时不会运行。重复绘制同一格不会重置宝箱状态。擦除、清空或禁用图层会销毁实例。
- 通过 `var chest = map.GetInstantiatedObject(x, y);` 获取实例。要移除格子和物体，调用 `map.SetTile(x, y, null);`。
  在脚本中修改 Tile 的资源引用后调用 `map.RefreshAllTiles()`。

## 让角色在地图上寻路

安装 **2D Navigation** 或 **2D Feature**。手动管理程序集引用时添加 `XEngine.2D.Navigation.Runtime`。
只需要绘图和碰撞时，单独安装 Tilemap 即可。

在可行走的地面 Tilemap 上配置 **TileSet → Tiles → Move Cost**。普通地面默认为 1，水面可以填 5，
墙填 0。空格、非正值和非有限值不可通行。在地面图层的 **寻路障碍层 / Obstacle Tilemap** 拖入对齐的墙层。墙层启用时，任何有砖的格子都会阻挡通行，清掉门格即可开门。
两个图层应共用 Grid 和格子坐标。移动物体可加 **NavMesh Obstacle 2D** 并将 **Grid** 指向地面。
可以用 `map.IsWalkable(x, y)` 检查某格是否可通行。

1. 给角色添加 **AI → NavMesh Agent 2D**。在 **Grid** 字段拖入地面图层。把角色放到可走的格子上。
2. 用 **Speed** 设置每秒世界单位数。默认沿四个方向移动。打开 **Allow Diagonal** 后允许走斜线，
   斜步的代价为目标格代价的 √2 倍，两侧都能通行才允许斜走。
3. 用下面的代码走到格子 (4, 2)。`NavMeshAgent2D` 位于 `XEngine.Runtime`，
   默认在 XY 平面移动并保留 Z，有 CharacterController2D 时在物理步中移动。开启 **Avoidance Enabled** 可在同层角色之间避让。
   详见 [2D Navigation](../../com.xengine.2d.navigation/Documentation~/index.md)。

```csharp
var agent = GetComponent<NavMeshAgent2D>()!;
var map = agent.Grid!;
var target = map.GetCellCenterWorld(4, 2);
if (agent.SetDestination(target))
    agent.IsStopped = false;
```

- `SetDestination` 同步返回能否到达。移动中可读 `HasPath`、`RemainingDistance` 和 `Velocity`。
  设置 `IsStopped = true` 暂停，用 `ResetPath()` 取消。**Auto Repath** 默认开启。路上关门会重新计算路径，
  暂时无路时角色停下，开门后会再试。关闭自动重新寻路时，影响路线的地图改动会取消当前路线。
  修改格子直接生效，批量修改 TileSet 后调用 `set.Refresh()`。
- 只需要路线时，可复用 `List<Int2>`，调用 `map.CalculatePath(map.WorldToCell(start), map.WorldToCell(target), path, allowDiagonal: true)`。
  路径包括起点和终点。失败时返回 false 并清空列表。格子坐标类型 `Int2` 来自 `XEngine.Vector`。

## 检查接缝

按 **I** 取样出错的格子。底栏显示坐标、地形、命中的首条规则及被遮蔽的规则数，未命中时显示默认布局。还会显示图块编号、绘制模式、格底起算的 Y 排序点和启用的相机。悬停可读完整提示。脚本用 `TerrainBrush.GetMatchingRules(map, x, y, span)` 查询，返回全部匹配数，按优先级写入缓冲区，索引从 0 开始。

六边形网格支持六邻接寻路。自动地形仍使用四边四角规则，包括 16、47 和手绘规则。

## 角色走到树前和树后

- 地面保持 **Tilemap Renderer → Render Mode → Chunk**。树木、墙面等需要与角色交错的物体放到另一层。
- 在 **Tile Palette** 选树木层，点 **Y Sort**。当前层切到 **Individual**，相机的 **Transparency Sort** 设为
  **Custom Axis**，轴为 `(0, 1, 0)`。切换共享排序轴之前会列出相机及场景其他层。可以只切换本层为 Individual。相机设置影响它渲染的所有透明物体。
  仅关闭本层 Y 排序会将本层切回 Chunk，保留相机的设置。
- 角色的 Sprite Renderer 和树木层应使用相同的 **Sorting Layer** 和 **Sorting Order**，
  角色原点放在脚底。世界 Y 越小越靠前。不同 Sorting Order 仍有优先权。
- 排序点从格子底边开始，叠加渲染器和 TileSet 中该图块的 **Y Sort Origin**，单位是格高。
  一棵占三格高的树可在该图块填写 **Extra Height = 2**，保持 **Y Sort Origin = 0**。
  树冠向上延伸，物理轮廓仍在原格。矩形网格上同纹理、同排序高度的格子会合批。

原来没有渲染器的图层仍能显示。点 **Add Tilemap Renderer** 会复制旧图层的排序设置。

## 从 Unity Tile Palette 上手

Scene 工具栏的画笔图标进入绘制模式，调色板图标打开 Tile Palette。将鼠标放在 Scene、
画板或选砖区再按快捷键。画笔、选择的图块和图层由 Scene 与面板共用。Play 时暂停编辑。

**第一组选画笔 B 或橡皮 D，第二组选自由 P、框选 U 或填充 G。** 两组各亮一个按钮。
先选哪一组都可以。例如先按 D 再按 U 即可框擦，接着按 G 就能连通擦除。按 B 则保留填充，改成画笔填充。

| 绘制方式 | 画笔 B | 橡皮 D |
| --- | --- | --- |
| 自由 P | 沿拖动路径连续铺砖 | 擦除沿途图块。在上方图集中拖选可改变橡皮尺寸 |
| 框选 U | 拖框铺满地形或重复图案 | 拖出红框，松开时擦掉框内的图块 |
| 填充 G | 单击替换相连的同类图块，也可填满封闭空白。多砖图案从点击处开始重复 | 单击擦除相连的同类图块。点击空白不会擦除 |

填充只在当前图层沿上下左右查找。地形按地形 ID 匹配，即使边角外观不同也算同类。图集固定砖按图块编号匹配。
对角相邻的图块不连通。橡皮填充时，红色预览指示将要擦掉的区域。

- **I 取样** 或按住 **Ctrl / Cmd** 单击取一格，拖框取一组。完成后恢复之前的工具和方式，空白取样保留原笔刷。
  取样只更新画笔图案，不改变橡皮大小。选中橡皮后在图集中拖选只改变橡皮大小，按 B 仍能用之前的画笔图案。
- **Shift** 配合画笔临时擦除。框选时以松开鼠标那一刻为准。使用橡皮和自由模式时，按住 Shift 拖动可临时框擦。
- **中键拖动** 临时平移 Scene、画板或图集，保留工具、笔刷和图层。
- **Esc** 取消框选或取样。空闲时按 Esc 退出 Scene 绘制，恢复变换工具。

画板还支持右键单击擦除、滚轮缩放、**1:1** 回到原点。没有中键时可选 **平移 / Pan** 再用左键拖动画板。
在框填、框擦或取样途中按下中键会取消未提交的框选。已画出或擦掉的部分仍能一步撤销。
拖框时移出画板松开会取消本次框选。先确认面板顶部的目标图层，擦除不会删除图层本身。

### 撤销和重做

用画板右上角的 **撤销 / Undo** 和 **重做 / Redo**。鼠标悬停可查看下一步操作和编辑器快捷键。
按钮与 **编辑 / Edit** 菜单共用整个编辑器的历史，其他对象上的操作也会按时间顺序撤销。

- Mac 默认用 **⌘Z** 撤销、**⌘Y** 重做。指针在已配置图集的画板网格、选砖区或 Scene 视图上时，
  也可按 **⇧⌘Z** 重做。自定义的重做快捷键及已有键位绑定优先。
- 其他桌面平台默认用 **Ctrl+Z** 和 **Ctrl+Y**。
- 松开鼠标后，整笔拖绘或擦除占一步。每次框选绘制或擦除、连通填充或擦除、在画板里换图或切片也各占一步。
  选砖、取样、平移、缩放和无变化的笔画不会产生记录。撤销后进行新编辑会清空重做记录。
- 切换场景或重载脚本会清空历史。

悬浮时预览落笔后的瓦片及相邻地形变化，红框表示擦除。预览不会写入场景。超过 256 格的选区
或连通块仅提示范围或光标，框选与填充单次最多 65,536 格。

## 导入图集和组合画笔

1. 将 PNG 导入工程，从 **Project** 拖到 **Tile Palette** 的图层栏下方，在高亮框内松手。
   空层会直接生成选砖面板。在已有格子的图层换图时，可选新建图层或替换当前图集。
   同一层只绑定一张图集，替换时保留图号和规则。
2. 已有规则网格的 Multiple Sprite 图集优先沿用切片。未切片时尝试能整除宽高的常用方格，
   先试 32 像素。检查 **Atlas** 显示的列数和行数，可用 **Slice** 切换尺寸，
   也可以在 Inspector 改 **Columns** 和 **Rows**。这个操作只配置图层，不改原图和导入设置。
3. 在 **Atlas** 中点击单砖，或按住左键拖选矩形。滚轮上下翻动，Shift + 滚轮横移，
   **Expand** 展开图集，**Board** 恢复画板。组合笔刷最多 4,096 格，左上角对准落笔格。
   拖绘按整组间距平铺，框填裁掉越界的部分。吸取地图上的图案时跳过空位，地形会按新邻居重新衔接。
4. **Atlas** 选的是固定图块。要自动接边，可以直接在图集画接边，也可在 **Brushes** 配好地形后选 **Terrains**。
   可复用 Unity 工程里的规则网格 PNG。Unity 的 Tile、Rule Tile 资产和场景需要在 XEngine 重新配置。

## 地形规则和自定义图集

**Tilemap** 保存格子和笔刷，**Tilemap Renderer** 控制材质、排序和渲染模式。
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

脚本可以在同一个 `TerrainRule.Terrains` 上分别填写 `East = 3` 和 `NorthEast = 2` 等八个方向。
正数为地形 ID，`TerrainNeighbours.Empty` 匹配空格，`TerrainNeighbours.Any` 表示接边画笔忽略该方向。
零值沿用原有掩码。直接写脚本时，请把指定地形的方向从 Required 和 Forbidden 中移除，列表仍按第一条匹配生效。

图集操作参考 [Godot 地形连接](https://docs.godotengine.org/en/stable/tutorials/2d/using_tilesets.html#creating-terrain-sets-autotiling)。
这里按方格地图的八个相邻格实际地形选图，每格仍只保存一个中心地形。修改过渡规则不会改写邻格的地形。
规则优先级和三态邻居参考 [Unity 2D Tilemap Extras 的 Rule Tile](https://docs.unity3d.com/Packages/com.unity.2d.tilemap.extras@4.0/manual/RuleTile.html)。
需要的边缘、凹角、过渡画面应由图集提供。

## 地形碰撞

选中需要阻挡角色的图层，在 Inspector 点击 **添加地形碰撞体 2D**。这会给当前物体添加
`TilemapCollider2D`。静态地面可以直接使用，组件会创建自己的静态物理体并合并格子。
请保持 **Used By Composite** 关闭。现在每个区块的合并矩形和多边形都归当前图层管理，
无需为每格创建 BoxCollider2D。旧代码的 `GetChunkHost` 将返回图层物体，`GetChunkBoxCount` 返回合并后的矩形数。

- 默认所有非空格都会阻挡物体。在 **参与碰撞的地形** 下取消勾选可穿过的地形，例如草地。
  手动放置的砖按图集序号过滤，在 **Passable Tiles** 中填入从 0 开始的序号。
- 未配置碰撞规则时，换边缘贴图或随机变体不会改变碰撞。缺图或缺少画笔的非空格也会碰撞。
  透明装饰可放在没有碰撞体的图层上。勾选 **Is Trigger** 后整层只触发事件，单向阻挡随之失效。
- 在 Scene 中选中图层可查看轮廓。单向形状显示为黄色。Play 时 Inspector 显示区块数和实际 Box2D 形状数。

### 给当前地形或图块设置碰撞

在 Tile Palette 切到画笔，选中一种地形或单个图块。回到碰撞体的 Inspector，点击 **+ 碰撞规则**。
也可以在 **Rules** 列表里直接编辑编号、顶点和顺序。

| 设置 | 用法 |
| --- | --- |
| FullCell / Empty | 整格实心或留空 |
| SlopeUpRight / SlopeUpLeft | 分别向右、向左升高的三角斜坡，实心部分在斜线下方 |
| Polygon | 在同一图块上绘制多个实心区域和洞，可逐条编辑轮廓 |
| One Way | 从下方跳起可以穿过，越过表面后落下会停住。按图层局部 +Y 判断上方。射线和重叠查询仍能命中 |
| Material | 指定 `PhysicsMaterial2D` 资源覆盖摩擦和弹性。留空时继承图层的 Shared Material |

可穿过列表优先。其余格子先匹配 **AtlasTile**，再匹配 **Terrain**，同一种来源按列表第一条匹配。
Terrain 使用正地形 ID。AtlasTile 使用从 0 开始的图集序号，同时匹配手动砖和自动拼接后的图块。
若只想让某几种边缘砖形成斜坡，给对应图集序号添加规则即可。

### 多轮廓与挖洞

选择 **Polygon** 后，主轮廓默认占满一格。地形画笔使用第一张砖作底图。

1. 要画两根分开的柱子，先用 **重画** 框出左柱，再选 **+ 轮廓**，在右侧空白处拖框画出右柱。
2. 要做空心框，保留实心主轮廓，选 **+ 挖洞** 在内部拖框。洞用红色显示。可继续挖多个洞，也可在洞中用 **+ 轮廓** 添加实心岛。
3. 在下拉框切换轮廓。**顶点** 模式下拖动顶点，单击边加点，右键点击顶点删点。松手后提交，可撤销和重做。附加轮廓可以单独删除，主轮廓可以重置为方形。

边界不能相交、相切或重合，洞必须完整位于实心区域内。
如果删除了某个洞的外框，也要移动或删除关联的洞。任意轮廓自交、越界、退化或嵌套错误时，整条规则暂停碰撞，修正后恢复。

### 每条轮廓的物理设置

在 **Polygon** 的下拉框中选中要改的轮廓。材质和平台方向分别设置，改一项不会改变另一项。

- 在 **轮廓材质** 或 **洞壁材质** 中指定 `PhysicsMaterial2D`，控制摩擦和弹性。清空材质恢复继承。
- 选 **双向** 可以在单向图块上做实心挡板。选 **单向** 可以在实心图块上做能从下方跳上的平台。选 **继承** 恢复默认方向。
- 主轮廓、其他实心轮廓和洞内的实心岛都继承图块规则。洞壁继承直接包围它的实心轮廓。洞内仍然留空。开启 **Is Trigger** 时所有轮廓都只报告重叠。

脚本中的 `Points` 仍是第一条实心轮廓，旧场景可以直接使用。新增轮廓写入 `AdditionalContours`。
坐标从左下角 (0,0) 到右上角 (1,1)，每条轮廓都可以顺时针或逆时针排列，不要重复首点。
下面的图块包含一个双向空心框和一块独立的单向平台。洞壁和平台使用同一个物理材质 `ice`，外框使用图块的默认材质。

```csharp
collider.Rules.Add(new TileCollisionRule {
    Source = TileCollisionSource.AtlasTile, Id = 8, Shape = TileCollisionShape.Polygon,
    Points = [new(0, 0), new(.7f, 0), new(.7f, 1), new(0, 1)],
    PrimaryPhysics = new() { Platform = TilePlatformMode.TwoWay },
    AdditionalContours = [
        new() { IsHole = true, Physics = new() { Material = ice },
            Points = [new(.1f, .2f), new(.6f, .2f), new(.6f, .8f), new(.1f, .8f)] },
        new() { Physics = new() { Material = ice, Platform = TilePlatformMode.OneWay },
            Points = [new(.8f, 0), new(1, 0), new(1, .3f), new(.8f, .3f)] }
    ]
});
collider.Refresh();
map.SetTile(0, 0, 8);
collider.ProcessTilemapChanges();
```

`rule.GetContourPhysics(0)` 返回 `PrimaryPhysics`。从 1 开始依次返回 `AdditionalContours` 各项的 `Physics`。
脚本批量修改完成后调用一次 `collider.Refresh()`。

### 更新与性能

每个 32×32 区块独立合并相邻且材质、单向设置相同的整格，保留空洞。对齐区块的 64×64 满铺地面只需 4 个形状。
相同规则的格子共用凸分解结果和每个凸片的物理设置。
Box2D 的每个形状只能使用一种材质和接触规则。只有同一凸片接触了设置不同的边界时才需要再切分。
例如，单个矩形框内外壁使用相同设置时通常需要 4 个形状，分别设置不同的材质或方向时通常需要 8 个。

对于铺满一格的双向矩形外框，如果有一个沿格子轴线绘制的矩形洞，且洞壁物理设置与外框不同，
同一区块同一行中连续使用同一条规则的图块会共用外框的上下边和相邻分隔墙。每个洞仍保留自己的 4 个内壁形状。
连续 N 格需要 `5 × N + 3` 个形状。例如整块 32×32 密铺需要 5216 个形状，逐格生成时需要 8192 个。

复杂多边形和多洞图块同样可以共用边。编译规则时，引擎会沿顶点高度分带，尝试把相接的双向凸片合成梯形、三角形或矩形。
只有接缝两端都吻合、物理材质相同的区域才能合并。单向凸片保留原有支撑面，触发器跳过这项优化。
共用边限于同一区块同一行的相同规则。孤立图块和短行分别比较形状数量，合并成本更高时沿用逐格分解。
部分无法共用边的斜边轮廓还会尝试另一种凸分解。额外计算只在编译规则时执行，超过 128 个凸片的规则跳过这一步和分带。

下表为碰撞基准中同一规则密铺整个 32×32 区块时的 Box2D 形状数量。实际结果取决于轮廓和材质分布。

| 图块 | 原逐格分解 | 合并后 |
| --- | ---: | ---: |
| 2×2 排列的四个矩形洞 | 7168 | 4256 |
| 两个并排的八边形洞 | 18432 | 8384 |
| 上边有两个 V 形凹口 | 4096 | 2112 |

编辑时只更新改变的图块和受影响的共用边。单独补上两段长外框之间的一格时，该格可以暂时独立，避免重建两侧已有接触。
下次 `collider.Refresh()` 后会重新合并。逐格修改不同位置并立即同步会反复拆分长边。连续画笔操作建议在整批结束后同步一次。
修改规则、格子尺寸或缩放会重新生成受影响的几何体。存在 AtlasTile 规则时，改变地形还会重新计算周围八格的图号，包含相邻区块。

合并出的矩形和多边形使用同一物理体，移动或旋转图层时一起同步。首次使用单向平台时，包会复用当前物理世界的
接触过滤回调，保留原有平台效果器。最后一个使用该回调的碰撞体卸载后，恢复原来的回调。

运行时画笔、填充、擦除等操作合并到 `LateUpdate`。脚本直接修改规则、过滤列表或物理材质参数后，
调用一次 `collider.Refresh()`。如果要立即发射射线或查重叠，在整批改动结束后同步一次。

```csharp
var map = GetComponent<Tilemap>()!;
var collider = GetComponent<TilemapCollider2D>()!;
collider.PassableTerrainIds.Add(3);
collider.Rules.Add(new TileCollisionRule { Id = 2, OneWay = true });
collider.Rules.Add(new TileCollisionRule {
    Source = TileCollisionSource.AtlasTile, Id = 7, Shape = TileCollisionShape.SlopeUpRight
});
collider.Refresh();
map.FillRect(0, 0, 63, 63, 1);
map.SetCell(12, 12, 0);
map.FillRect(8, 68, 16, 68, 2);
map.SetTile(7, 64, 7);
collider.ProcessTilemapChanges();      // 同帧查询前同步
```

## 脚本

```csharp
using XEngine.Runtime;
using XEngine.Tilemaps;

[RequireComponent(typeof(Tilemap))]
public sealed class PaintExample : MonoBehaviour
{
    public override void Start()
    {
        var map = GetComponent<Tilemap>()!;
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
`GetCell` 返回当前图层使用的格子值，0 为空，正数为地形 ID，负数表示固定砖或资源引用。
用 `SetCell` 在原图层恢复该值。跨图层复制资源时使用 `target.SetTile(x, y, source.GetTile(x, y))`。
`GetTileIndex` 返回解析后的图号，没有对应图号时返回 −1。用 `SetTile(x, y, null)` 擦除单格。

## 验证与性能测试

完整测试需要仓库中同级的 `com.xengine.2d.navigation` 包。
在包目录执行 `python3 Tests~/validate.py --graphics metal` 或
`python3 Tests~/validate.py --graphics vulkan` 可通过已安装的 xengine CLI 验证临时工程。
加上 `--upgrade-from /path/to/old/com.xengine.2d.tilemap` 会改为验证旧包保存场景、原地升级、重启和逐格比对。

碰撞基准只需要 .NET 11 SDK 和已有编辑器的程序集。在包目录执行下方命令，设置 `XEngineEditorDir`
为包含 `XEngine.Runtime.dll` 和 `Box2D.NET.dll` 的目录。测试比较局部更新、整层重建与空闲同步。
MixedEdit 在带有单向平台和不同材质的 256×256 地图里，将同一格在斜坡和凹多边形之间切换。
VaryAndStep64 在 32×32 四洞地图上依次擦除再填回 256 个不同位置，每次编辑后同步碰撞并执行一次物理步。
World64 只让相同的 64 个刚体保持活动并执行物理步。CSV 包含预热后各轮的耗时和托管分配，所有测量均不含渲染。

```sh
dotnet run -c Release --project Tests~/TilemapCollisionProbe.csproj -p:XEngineEditorDir="/path/to/editor" -- tilemap-collision.csv
```

Runtime/External/LibTessDotNet 包含多轮廓剖分所需的源码和许可证。升级引擎时，建议复测材质属性、默认精灵材质和同纹理 UV 更新。它们在 `Runtime/TileRendering.cs` 中使用了 0.1 版引擎的内部接口。

## 让墙挡光

1. 把当前 Standard 管线引用的 Renderer 资源的 **Kind** 改为 **Renderer2D**。在场景加一个低强度的
   **Global Light 2D** 作环境光，再放一个 **Point** 或 **Spot** 灯，勾选 **Cast Shadows**。
   Tilemap Renderer 使用默认精灵材质即可；自定义 Unlit 材质不读取光照纹理。
2. 在 Tile Palette 中选 **遮挡 / Occlusion**。若图层还没有 TileSet，先保存一份。
   选模式后左键刷、右键取样，也可以对上次选区应用。首次刷入非空遮挡时自动给当前图层添加
   **Tilemap Shadow Caster 2D**。其他复用同一 TileSet 的图层可点 **+ Caster** 单独启用。
3. 选择图层看橙色轮廓。灯的 **Shadow Layers** 和投影组件的同名掩码须相交；
   **Rendering Layers** 单独控制灯照亮哪些 Sprite Renderer / Tilemap Renderer。

| 模式 | 图集标记 | 效果 |
| --- | --- | --- |
| None | `-` | 默认不投影。玻璃墙仍可保留碰撞。 |
| Full Cell | `#` | 整格遮挡。相邻完整边消除，连续共线边在块内合并。 |
| From Collision | `C` | 使用本层及共享碰撞规则，含空格、斜坡、多边形和孔洞。没有规则时按普通实心格。 |
| Custom Polygon | `P` | 在 TileSet → Tiles → Occlusion Points 编辑独立轮廓。左下角 `(0,0)`，右上角 `(1,1)`，至少三个顶点，首尾不用重复。 |

笔刷修改的是共享图块属性，**不是某一个格子**。只想开一扇门，运行时改那一个格子即可：

```csharp
int closed = map.GetCell(x, y);
map.SetCell(x, y, 0);       // 开门
map.SetCell(x, y, closed);  // 关门，恢复原地形或固定图块
```

用脚本直接修改 `TileData` / 共享规则后调用 `set.Refresh()`，修改本层碰撞规则后调用 `collider.Refresh()`。
普通 `SetCell` 不需要全图刷新。`TilemapShadowCaster2D.RebuiltChunks` 与 `EdgeCount` 是最近一次收集的统计。

### 运行光影示例

把 `Samples~/Starter/Lighting2DExamples.cs` 复制进游戏脚本目录，在空场景的主相机挂 **Lighting 2D Examples**。
选择 **Dungeon**（WASD 移动，空格开关原点的门）或 **Cavern**（A/D 移动，W/S 转动手电筒）。
两者都由脚本生成，不需要额外素材。切换示例后重新进入播放模式。
