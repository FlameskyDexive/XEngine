# 双图层小岛

1. 在游戏工程安装 `com.xengine.2d.tilemap`，把此目录下的两个 C# 文件复制到 Assets。
2. 创建两个空物体，分别添加 TerrainSea 和 TerrainIsland。每个组件会自动添加 Tilemap 和 TilemapRenderer，并仅在空层上铺设示例。海面排序为 −1，陆地为 0。
3. 将相机置于 (0, 0, −10)，旋转清零，设为 Orthographic，Orthographic Size 设为 17。
4. 移除两个示例辅助组件，保留物体上的 Tilemap 和 TilemapRenderer，保存场景。选择陆地，打开 Tile Palette，试着挖洞、补洞或替换地形。

也可在已安装本包、已复制示例脚本、包含 Main Camera 的空白工程中执行以下命令。

```sh
xengine open --headless
xengine component set "Main Camera" Camera ProjectionMode=Orthographic OrthographicSize=17
xengine object move "Main Camera" 0,0,-10
xengine object create Sea --components Tilemap,TilemapRenderer
xengine component add Sea TerrainSea
xengine component remove Sea TerrainSea
xengine object create Island --components Tilemap,TilemapRenderer
xengine component add Island TerrainIsland
xengine component remove Island TerrainIsland
xengine scene save-as Scenes/Islands.scene
xengine play
xengine screenshot
xengine stop
xengine close
```
