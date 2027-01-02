# 2D Sprite

2D Sprite is built in. Install **2D Feature** for the optional animation, Tilemap and import packages.

## Keep references when editing a sheet

Set **Texture Type** to **Sprite** and apply your slices in Sprite Editor. Each slice has an ID in the texture's `.meta` file. Commit that file alongside the artwork. Renaming a slice or changing its rectangle preserves its ID. Duplicate creates a new one. Using a retired name does not reconnect old references.

When slicing again, a unique match on both rectangles keeps the old identity, name, pivot and border. **Review mappings** lets you override that choice, keep an unmatched original, or explicitly retire it. Release an occupied rectangle before assigning it to another sprite. Check the affected files before removing a slice. The list covers saved direct references known to the asset database. Both thumbnails use the current image. Undo or cancel the draft before **Apply** to leave the file unchanged.

For an existing PSD, follow the [layer ID migration instructions](../../com.xengine.2d.psdimporter/Documentation~/index.md) before changing layer names or groups.

## Pack a folder

1. Select a folder, Sprite textures or individual Sprite sub-assets in Project. Choose **Assets → Create → 2D → Sprite Atlas**.
2. Drop more sources onto **Objects for Packing** or use the picker. Folders include subfolders. Overlapping selections are deduplicated by Sprite ID. PSD and Aseprite already pack their own layers or frames.
3. Set **Padding** for empty space between regions and **Extrude** for copies of edge pixels. **Trim** removes transparent margins and compensates the pivot. Sprites with a nine-slice border keep their full canvas. The page is RGBA8 without mipmaps. Group compatible filters and color spaces together.
4. Click **Apply & Preview**. Inspect page dimensions, area used by sprite rectangles and the base-level memory estimate. For sprites without auxiliary maps, the importer stores identical RGBA rectangles of the same dimensions once, even if the Sprite IDs and pivots differ. Click a rectangle to inspect a source. Click it again to cycle through Sprites sharing it. Source imports and folder membership changes refresh the page.
5. Leave **Include in Build** on for automatic binding in the editor and Player. Turn it off to keep a preview-only atlas. A Sprite in two active atlases uses the original until the conflict is resolved. Builds reject conflicts and failed active pages. Split a full page into separate atlases or raise **Max Size** within the target device limits.

## Keep builds small

Use **Dependencies Only** for a scene build. XEngine includes an automatic page when a collected Sprite needs it or when the page itself is requested. **All Assets** and explicit Resources roots still include the requested artwork. Page selection operates on whole textures. Pack art that loads together, such as one level or one character, into the same atlas.

The build keeps source GUIDs, sampling settings and original dimensions. It verifies each packed region against the imported RGBA bytes before replacing the corresponding source pixels with a reference to the page. A fully covered source can have an empty pixel payload. Partial sheets and trimmed sprites store a lossless remainder, including invisible RGB. The build keeps the original payload when it takes less space or the platform supplies a different variant. Check the **[Sprite Atlas]** build log for bytes saved before container compression.

For AssetBundles, select **Include Sub Assets** for the atlas and put it in the same bundle as its source textures. For example, assign the scene and atlas collectors to one **Pack By Group** group. Independently downloadable bundles keep their own pixels. A missing page in the selection falls back to the original texture.

Rendering a packed Sprite reads only the page. Explicitly loading the original Texture2D may require decoding the page again and uploading a separate texture. Keep the original Sprite reference and let the renderer use the page to avoid holding both textures. The editor keeps the source art and import cache intact.

## Rendering and streaming

Keep assigning the original Sprite to SpriteRenderer, Animator2D clips and Tiles. The renderer selects the page by source GUID. Original assets remain accessible to gameplay and fallback paths. Page textures load through the asset database. With explicit AssetBundle selection, include the page in the exported set to enable binding.

The automatic path covers simple quads, including animated frames. Custom materials, property overrides, sliced or tiled drawing, tight meshes and unsupported secondary slots keep source textures. Trimmed regions also keep their source for flips, custom sizes and fixed tile UVs. Tilemap's numbered cells and terrain rules always use their authored layout.

Use `SpriteAtlas.GetRenderSprite(sprite)` only for drawing a fixed-size quad. Its result is a transient render view. Store the original reference and refresh cached geometry when `SpriteAtlas.BindingVersion` changes. Imported atlases expose `Page.Regions`, `SpriteCount`, `PackedWidth`, `PackedHeight` and `AtlasTexture`. For procedural atlases, `Bake(sources, uploadTextures: false)` keeps the CPU pixels available as a span until rebake, clear or disposal.

In **Profiler → Rendering**, compare collected sprite batches with encoded instanced sprite draws and texture switches. A pass or winding change can produce more than one command per batch. Break reasons count the first incompatible state between adjacent sorted sprites. Resident page bytes estimate loaded automatic RGBA8 pages and exclude originals, CPU copies and driver overhead.

## Light a sprite

Use Renderer2D, add a Light 2D and leave the SpriteRenderer material unset for automatic Sprite Lit binding. On the source texture choose **Texture Type → Sprite** and assign the full sheet for each optional slot. Apply the import settings.

| Slot | Contents |
|---|---|
| `_NormalMap` | Linear tangent-space RGB. Flat is (128, 128, 255). Positive green follows the sprite's positive V direction. |
| `_EmissionMap` | RGB independent of the light buffer, multiplied by Emission Color and Emission Intensity. |
| `_MaskMap` | Linear RGBA. Red scales received light, green scales emission, blue scales normal XY strength, alpha scales opacity. White leaves all four unchanged. |

Each sheet must match the imported main texture size. Disable sRGB and hardware sRGB sampling for normals and masks. Use RGBA8 and matching color space and filters within each atlas slot. A mapped region has its own space even when its base pixels match another sprite. The importer copies each auxiliary image at the same trim offset and extrudes the same edges. Select the page slot under **Packed Page** to inspect the result. Export the auxiliary pages with the main page. Original source maps remain available for fallback.

## Animate effects

Set **Particle System → UV Animation → Mode** to **Sprites**, fill the ordered Sprite fields and set FPS. Zero FPS uses lifetime and cycles. Uncheck **Loop Frames** to hold the last frame. Empty frames draw nothing. Use equal-sized frames without trimmed margins for predictable alignment. Consecutive particles using the same texture share a batch up to the instancing limit.

Set **Emission Bone** to a Bone2D and **Bone Offset** to its local tip. In **World** simulation, emitted particles stay independent of later bone poses. Use **Circle → XY Plane**, then **Collision → World2D** to sweep against the scene's enabled 2D colliders. A positive radius sweeps a circle in world units. Zero sweeps a ray. Use **Collides With** and **Triggers** for filtering.

Add **2D → Effects → Effect Ribbon 2D** for a moving trail, a two-ended slash, a local-space path or a procedural lightning bolt. See the [working sample](../Samples~/Starter/README.md).
