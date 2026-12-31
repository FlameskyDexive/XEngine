# Virtual geometry and Surface Cache GI

XEngine selects mesh clusters for rasterization and traces a separate, view-independent
mesh for indirect diffuse light. A building behind the camera can still occlude a ray.
The two paths share the same source asset and instance transforms.

## Import a static environment

1. Select the source model in the Project panel and enable **Virtual Geometry**
   in the model inspector. Start with 128 triangles per cluster. Apply and
   reimport. A generated static mesh with usable data gets a
   `VirtualGeometryRenderer` with the source materials. Skinned meshes keep
   their existing path. Inspect the generated prefab before placing it.
2. In the scene's **Environment** panel enable **Surface Cache** global
   illumination. Set the quality, cache size, and number of updates per frame.
   Use the indirect-light view to inspect the result. Save the scene to
   persist those settings. Light bounce is configured per scene.
3. Build for the intended device and deploy its whole content directory.
   Include `Content/WorldPages` in storage, in HTTP hosting and in any update
   manifests. Loading the entry scene only exercises the permanent detail
   level. Test near views, rapid travel and the return trip as well.

The built-in static model importer creates a hierarchy for each material.
It simplifies neighboring clusters together, keeping the region's outer
boundary fixed. Each parent covers the actual triangles of its children.
If a legal reduction would exceed the cluster capacity or alter a protected
edge, the baker retains the original detail there. The renderer can draw
those unchanged regions directly from resident data. Other detail can
arrive in pages as the projected geometric error increases.

Version 4 of the static importer keeps source vertices and their attributes
together when reducing a mesh with UVs, normals, tangents or vertex colors.
It checks each omitted vertex against the nearest surviving face around
the retained vertex. A UV residual is transformed through the local chart
to estimate distance on the model. A change in normals, tangents or tint
is weighted by the length of the collapsed edge. This can refine a painted
or glossy patch even on a plane with zero geometric fit error. The metric
uses vertex samples and cannot predict every procedural material. Position
only meshes can still use optimal quadric positions. Import caches are
invalidated. Rebuild players and their world pages together after updating
the engine.

## Configure a runtime mesh

Enable **Virtual Geometry** in the mesh importer and assign the mesh to
`VirtualGeometryRenderer`, or bake once while loading a procedural world.

```csharp
var rock = first.AddComponent<VirtualGeometryRenderer>();
rock.Materials.Add(material);
rock.SetRuntimeMesh(mesh, maxLodLevels: 6);
var hierarchy = rock.Data!;

var copy = second.AddComponent<VirtualGeometryRenderer>();
copy.Materials.Add(material);
copy.SetRuntimeData(hierarchy);
copy.PixelError = 1.5f;
copy.ResidentClusterLimit = 48;

scene.Gi.Enable = true;
scene.Gi.Method = GiMethod.SurfaceCache;
scene.Gi.TraceMode = GiTraceMode.Auto;
scene.Gi.CacheCapacity = 4096;
scene.Gi.CacheUpdatesPerFrame = 64;
scene.Gi.ScreenDetail = 0.4f;
scene.Gi.Radius = 4f;
```

Supply a material per submesh. Keep the baked data immutable. Runtime bindings are
transient. The caller owns the runtime hierarchy and disposes it once after all
instances have finished using it. Imported data follows the asset manager's lifetime.
Runtime baking is synchronous and can stall a frame on a large scan.

## Streaming and platform budgets

The player builder separates detail from serialized virtual geometry assets
at least 256 KiB on desktop or 128 KiB on handheld devices. A mesh needs finer
clusters beyond its root and ray proxy levels. Those two levels stay available
through camera cuts and failed reads. The builder groups finer clusters into
pages targeting 256 KiB and 96 KiB respectively. The streaming path selects
complete cuts on the CPU, reuses GPU slots and draws a resident ancestor while
a requested child is unavailable.

The same build checks for RGBA8 color or linear textures used exclusively by
eligible model materials. A raw texture of at least 512 KiB starts with a
preview up to 256 pixels on the longest side on desktop, or 128 on handheld
devices. A material requests detail based on projected coverage. Reads deliver
strips of an image and swaps happen at complete resolution levels. Compressed
and independently referenced textures keep their original loading path.
Individual UV tiles cannot be evicted independently.

For a custom instanced scene, `VirtualGeometryBatchData.FromAsset` and
`WorldTextureAtlas.FromAsset` accept a `TextAsset` containing an `XVBATCH1` or `XVBATCH2`
mesh batch or `XWATLAS1` atlas. A content compiler supplies those formats and
the application-specific placement metadata. Use `BeginSelection` and
`PublishSelection` to keep the current draw valid while selecting a replacement.
`RecordView` and `Prefetch` can prioritize an upcoming viewpoint. The editor
caches desktop and handheld artifacts separately. It reads their directory
and requests pages on demand while preserving the original text asset bytes.
Building reuses matching artifacts and exports separate binary pages.
Ordinary static models use the importer workflow above without a custom batch.

For handheld `XVBATCH2` builds the editor estimates the vertex slots and
packed index words the hierarchy will occupy after remapping. A vertex
crossing two groups has to be stored in both. Short groups improve eviction
granularity. If duplicates would overflow a storage binding, the builder
tries a group targeting seven eighths of one page, then seven eighths of two
pages. A wider grouping is accepted only when all addresses fit. Individual
transfers are still bounded to 128 KiB and the previous cut stays visible
until every page of a replacement is resident. This changes the packing,
never the vertices, the hierarchy or the screen error target. Devices with
smaller budgets can still stream a subset. The handheld cache key for this
layout is `world-regions-v3`. The desktop layout has not changed.

For atlases with different-sized regions, call `RequestRegion(set,
diameterPixels, regionFraction, viewWeight)` between selection and publication.
Use the projected diameter of the object in pixels and the smaller normalized
UV span of its region. A 1024 by 512 region on a square 2048 atlas has a span
of 0.25. The optional weight from `WorldTextureAtlas.ViewWeight` uses camera
space with positive forward depth, half-angle tangents and an optional focus
distance in scene units. Snapshot these values before scheduling selection.
A small region may need a high resolution to match the screen, but a tiny
swatch on a large mesh cannot supply as many useful texels as a full poster.
The atlas preserves this priority in predicted views. Weight changes the order
of work under contention without preventing a later upgrade when memory is
available. `FullDetailBytes` is the optional GPU cost of all sets including
their mip chains. The original `Request` takes a full-atlas pixel diameter.

Each camera exposes `WorldBudget`. Its governor uses available device limits,
reported memory and frame intervals. A zero memory reading means unknown.
Desktop browsers use the desktop quality target. On handheld devices pressure
can reduce the GI update quota, relax geometric error and reduce render scale.
The last handheld step requires a two-second mean above 33.33 ms with
more than one fifth of the frames above that interval, after the ordinary
steps and their hold periods. It can halve the native dimensions subject
to a 540-pixel short-side floor. The final step recovers after five stable
windows below 21.5 ms. Frame sampling stays off during deterministic capture.
Pressure clears gradually after frame times recover. Both device classes
respect actual storage and upload limits. Compare missing groups and sets
with `BudgetLimitedGroups` and `BudgetLimitedSets` when diagnosing a soft
image. Budget-limited resources can remain at preview quality even after all
pending reads have finished.

On compute-capable handhelds with float render targets, 8192-pixel textures,
at least 3 GiB of reported system memory and at least 1 GiB of local memory
when known, the governor shifts up to three quarters of the geometry read
cache into GPU batch buffers. `GeometryCacheBytes` retains at least one
maximum-size page when the original pool can hold one. The combined size
of that cache and `BatchGeometryBytes` stays at twice `GeometryBytes`.
Native devices in this tier can start up to six page reads concurrently.
Upload and staging limits still apply. The texture-backed fallback and
ordinary mesh buffers retain their original GPU limits.

To budget a packed primary hierarchy together with a material atlas, create
`new VirtualGeometryBatchStream(batch, camera.WorldBudget, atlas)` before
requesting high mips. When the compressed pages exceed `BatchGeometryBytes`
but fit alongside the entire atlas and existing claims, the stream borrows
only the difference from unused GPU texture capacity on these handhelds.
`MappedGeometryExtraBytes` and `TextureCapacityBytes` report this transfer.
Their sum stays equal to `Current.GpuTextureBytes`. A second reservation,
an oversized pool or an address limit leaves the ordinary streaming path
in use. Page reads still follow demand. Dispose the stream to release the
reservation. Changing frame pressure leaves live buffers intact.

### Optional handheld atlas compression

Point `XENGINE_WORLD_ETC2COMP` at the [etc2comp](https://github.com/google/etc2comp)
EtcTool executable before starting the editor or build. Handheld atlas builds
can then add ETC2 mip chains to the original image pages in `XWATLOD2`.
Detail images must have both dimensions divisible by four. The runtime
uses the variant supported by the adapter and requests only the selected
pages. Check package size as well as GPU memory, since both encodings ship.
Desktop archives keep their original detail. Without the encoder the builder
emits the original-only archive. If encoding fails for one image its original
pages remain usable and the partial build stays out of the persistent cache.

Standalone Android textures use the separate `XENGINE_ANDROID_ETC2COMP`
setting. A standalone ETC2 payload requires device support. Leave that setting
unset when targeting adapters without ETC2.

## Regional detail for instanced batches

Start with an XVBATCH1 file containing the source triangles for every
material range. The editor build API `BatchGeometryHierarchyBuilder.Build`
writes XVBATCH2. It shares the source vertices, builds connected refinement
groups across meshlets and protects borders at material splits. The optional
resident error controls the coarsest fallback in model space. Use the same
hierarchy for every device. Page sizes and working sets can vary independently.

For a reference view, set `allowedPixels` to exactly zero on each
`VirtualGeometryProjection` and use the same tolerance for footprint tests.
The cut requests every terminal cluster, including flat patches with no
measured displacement. The regular page, dependency and visibility checks
still apply. Verify full residency and no budget-limited groups before
comparing to a source image. Use separate history buffers for the reference
and production views so hysteresis remains independent. Positive tolerances
retain automatic refinement.

The host compiler checks the directed edge balance between the two patches
before accepting a simplification. It can constrain the affected vertices
and retry locally. If the patch still fails, its original clusters can join
a different neighbourhood on a later pass. Retired neighbours keep their
contacts pinned. A stalled pass narrows the partition and eventually keeps
the last valid representation. Material contacts are protected even on
split 16-bit ranges. The displayed depth counts actual refinements and
excludes repartition attempts. Rebuild the host tool and recook existing
XVBATCH2 files to obtain these protections. The on-disk format is unchanged.

The compiler also checks for new intersections between nearly opposite faces
of a thin shell within each trial group. A local sweep finds candidate pairs,
then intersects their intervals along the line shared by the two face planes.
If the intervals overlap and the corners indicate two sides of a thin surface,
the retry keeps the disappearing neighbours of the changed faces. This helps
when changing the depth by far less than a pixel could expose a large patch
of back-facing material. Coincident faces, inherited intersections and
parallel sheets are left alone. Intersections across groups or independent
material ranges can still require inspection.

After a legal simplification, the compiler also estimates motion of painted
features and changes to shading normals. It samples the centre and three
interior corners of each triangle against nearby faces with a common render
vertex and compatible orientation. The inverse UV map converts chart
displacement to distance on the surface. A change in normalized interpolated
normal contributes an additional error proportional to the size of the
coarse face, even on untextured surfaces. The largest sampled errors per
face contribute to two bounded, area-weighted RMS estimates. The stored
error covers texture displacement, the geometric and normal errors combined
in quadrature, and the error of each child. This only changes when a group
refines. The estimates can miss details on disconnected charts or thin
silhouettes. Check those against the source.
Run the compiler tests by configuring with `-DXENGINE_CLUSTER_TESTS=ON`,
building, then running `ctest --test-dir out/clusters -C Release`.

Build the offline helper once on a little-endian host with CMake and a C++17
compiler. CMake fetches the pinned meshoptimizer archive. For offline builds
pass `-DFETCHCONTENT_SOURCE_DIR_MESHOPTIMIZER=/absolute/path/to/meshoptimizer-1.3`.
The native helper and its dependencies are only used during cooking.

```sh
cmake -S Tools/VirtualGeometry -B out/clusters -DCMAKE_BUILD_TYPE=Release
cmake --build out/clusters --config Release
dotnet run --file Tools/bake_batch_hierarchy.cs -- source.bytes scene.bytes out/clusters/xengine-clusters
dotnet run --file Tools/validate_cluster_hierarchy.cs -- source.bytes scene.bytes
```

With Visual Studio generators use `out/clusters/Release/xengine-clusters.exe`.
The verifier compares source coverage and winding and exercises partial residency.
For each group it reconstructs the patch that all parents replace, welding
positions across material and UV splits. It subtracts the directed boundary
of this patch from that of the fine group. Any unmatched edge must stay on
the same pre-existing open contour. This tests each local replacement once
without enumerating every possible combination of adjacent cuts.
To run a self-contained test without an asset, replace the two verifier arguments
with `--synthetic out/clusters/xengine-clusters`. Append `WebGPU` or `Vulkan`
to read back every expanded index and compare all original vertex attributes
for both device tiers. The fixture has a material seam and two UV charts.
It tests unmatched and overlapping edges under partial residency.

A physical page group maps identical source vertex addresses once across
connected regions. Buffer-backed streamed hierarchies pack two logical 16-bit
indices into each storage word. The GPU expands these into the usual draw
indices. The selector continues to address individual indices, even on odd
boundaries. The texture-backed fallback expands on the CPU. All paths use
the same model data and the same refinement graph.

The GPU also needs working space for the expanded draw indices. Each
`VirtualGeometryBatch` retains up to `WorldRenderBudget.ExpansionBuffers`
buffers per view, growing each as needed up to 128 MiB. The default is based
on the smaller known GPU or system memory capacity, with at most eight slots
on desktop and three on handheld. With neither capacity available it uses
four on desktop or one on handheld. Remaining partitions reuse the last
slot and re-run the expansion kernel when another partition has overwritten
it. They retain their own section tables. Repeated passes can cost extra
dispatches. The texture-backed CPU path retains independent updates.

To check cache replacement, run
`dotnet run --file Tools/validate_expansion_budget.cs -- WebGPU` or replace
`WebGPU` with `Vulkan`. The test forces three partitions, changes the cache
size and compares expanded indices after out-of-order draws and growth.

Use `WorldRenderBudget.GeometryPixelError` for the main view. Desktop and
desktop browsers target 0.36 pixels even under sustained pressure. This favors
stable silhouettes and texture alignment at the cost of drawing more triangles.
The threshold controls geometry refinement, and does not bound shading error.
Handhelds use device and timing feedback to adjust the same hierarchy.

To reject subpixel instances, call `VirtualGeometryProjection.MayCoverPixels`
with a world-space radius, optical depth, squared distance from the eye, near
clip and world units per pixel times the allowed error at unit depth. Use
the reflected eye and forward direction for a mirror. Clip against each
view's depth planes separately so that visible corners survive.

For each visible instance construct a `VirtualGeometryProjection` using its
transform, world-space camera position, the near plane and the target pixel
error. For perspective views use `2 * tan(verticalFovRadians / 2) / renderHeight`
as the units per pixel at unit depth. Supply the normalized world-space
forward vector and both half-angle tangents on a perspective camera. The
selector accounts for the higher magnification near screen edges and bounds
over-refinement outside the field of view. Other projections can still use
the radial estimate. Keep one byte per group per instance
and view for hysteresis. Between selection and publication, construct a
`VirtualGeometryClusterCut` for each part with this history and the batch
stream. Consume `cut.Ranges()` before reusing the span. Pass `true` to
inspect individual clusters. The selector requests finer groups in parallel
and retains every coarser representation until all contributors are active
and its replacement is resident. A group can also contain terminal clusters.

For opaque geometry with no ordering dependencies across materials, enable
`VirtualGeometryBatch.Storage.GroupOpaqueByMaterial`. The batch fills physical
buffers from consecutive runs of the same material within a single instance
set. This avoids drawing a material again for every partition it touched in
submission order. The ranges inside each material retain their original
order. Keep the default for blending or passes that rely on the order of
different materials, including coplanar surfaces that depend on depth ties.

### Test opaque visibility against the current frame

Set `VirtualGeometryBatch.Storage.FilterVisibleSections` to
`VirtualGeometryBatch.SectionFilter.Automatic` to opt in. The
depth prepass draws the complete cut. A third attachment records the
winning section for each covered pixel. A compute pass marks the IDs.
Two prefix scans preserve the order of the selected ranges and produce one
indexed indirect draw per material and partition. This affects the opaque
color pass only. A camera never reuses the IDs of another frame. There is
no visibility readback or GPU wait in the player.

Use an opaque shader with exactly one matching `Prepass` and one matching
`Opaque` pass. Add a pass named `VisibleSections` with
`LightMode = VisibleSections`. It replaces the prepass for eligible batches.
Match the original positions, clipping, discard, depth state, normal and
motion outputs exactly. Reserve `t14` for
`StructuredBuffer<uint4> _VgPageHeader`. Carry this value without
interpolation from the vertex stage and output the three bytes to
`SV_Target2` (linear RGBA8):

```hlsl
uint id = (_VgPageHeader[0].w & 0xffff0000u) | (vertexId >> 16);
// In the fragment stage, with id as a nointerpolation input
float4 ids = float4(float3(id & 255u, (id >> 8) & 255u, id >> 16) / 255.0, 1.0);
```

The blue byte encodes partition 1 through 16. Zero means no hit. The
other two bytes identify the section within the partition. The shader
contract excludes transparency, order-dependent coverage and mismatched
depth ties. See [the test material](../Tools/VirtualGeometry/VisibleSections.shader).
Views with incompatible active batches, a missing variant, multiple roots,
MSAA, a shared color stack, or no motion prepass use regular draws. Only
Vulkan and WebGPU participate. Partitions sharing one scratch buffer use
regular draws. Dedicated partitions can keep their full indices in a spare
slot from the same view budget. As the cut grows, ordinary partitions
reclaim those slots. Without a spare slot, the next unfiltered pass
regenerates the original indices. Published ranges and streamed pages
remain unchanged.

For large scenes with compatible shaders, automatic mode reads the camera
budget's `PreferSectionFiltering`. Native desktop profiles with compute,
floating point targets and at least six expansion slots qualify. At three
selected triangles per target pixel the camera starts using coverage and
keeps it until the density falls below two. This compares the total cut
to the whole render target. On Android WebGPU adapter 5143:44050A31,
same-frame compaction lost color while preserving the prepass. Both main
and reflected passes retain the GPU-expanded indices on that adapter,
including for explicit requests. This workaround does not disable compute,
hierarchy selection or page streaming. Browsers and handheld profiles favor direct
indexed draws. To test all compatible views, use `SectionFilter.Enabled`.
The default is `SectionFilter.Disabled`. All three modes run the same
cluster selection, prefetch and residency policy.

To profile, switch `batch.SectionFilteringEnabled` between frames without
altering the cut. Compare frame times on the intended adapter. Tiny batches
and many short material ranges may cost more to compact than to shade.
`VisibleTriangles` and render counters report the submitted cut before
this GPU filter. The validation reads the actual indirect arguments and
checks the rendered pixels, including a masked foreground, resuming after a
bypass, packed and unpacked indices, and changing buffer pressure.

```sh
dotnet run --file Tools/validate_visible_sections.cs -- WebGPU
dotnet run --file Tools/validate_visible_sections.cs -- Vulkan --threaded
```

### Filtering horizontal reflections

A planar effect may only read a small part of its mirror image. Set
`Storage.FilterReflections` on a dedicated reflected batch using
`VirtualGeometryInstance.Pack`. Keep `FilterVisibleSections` disabled on
this batch. Select, stream and publish its cut independently. Bind the
mirror render target and call
`mirror.DrawPlanarReflection(cmd, passName, context.DepthNormals, view)`.
The named pass must mirror the unmodified world position about `view.Height`
and project it with the unjittered perspective camera. Use the same
viewport shape for both images and clamp reflection samplers at the edge.

Describe the real camera in `PlanarReflectionView`. Supply its eye,
orthonormal forward, right and up vectors, the tangents of both half
angles, near and far planes and the projection jitter divided by viewport
dimensions. The depth texture uses the standard non-reversed depth range.
`ReceiverHeights` encloses the full range of world-space Y values at
which the composite reads the mirror. Include every ripple, filter tap
and sampling footprint in the normalized UV extents of `SampleRadius`.
Optional `ReceiverFar` limits visible receiver depth along the optical axis.
`MinimumUp` sets a lower bound on absolute world normal Y for receivers.
Only set this when the composite uses the same decoded prepass normals.
Leave both at zero to include the full range.

The compute pass builds a 32 by 32 occupancy mask from current depth and
an inclusive area table for constant-time rectangle tests. Each section
uses the projected bounds of the entire mirrored instance. The ordered
expansion and indexed indirect draw reuse the main view's filtering
algorithm. The CPU never waits for visibility results. Shared spill
buffers, unsupported views and disabled filters use ordinary indexed
draws. Toggle `SectionFilteringEnabled` on the mirror to compare pixels,
draw arguments and frame time against the identical selection.
`WorldRenderBudget.PreferReflectionFiltering` is independent of the main
color pass. Desktop browsers with eight expansion slots can reuse depth
and normals without enabling the extra visibility attachment.

### Scheduling regional updates

A single-threaded client can spread visibility changes over several frames.
The standard budget allows up to six disjoint sets on a desktop browser
with eight expansion slots. Two slots remain available for overflow. On a
smaller pool the budget keeps one overflow slot per set. `GeometrySliceMilliseconds` is the CPU time to
spend selecting ranges in a frame. Recheck elapsed time between small chunks.
Load can reduce this time without changing the current set count or desktop
error target. Publish between slices so uploads have their own frame.
Use `WorldRenderBudget.GeometryUpdateSegments` as a starting point when the
geometry mapping will stay stable through the update. Call
`batch.Begin(n)` for a fixed number of disjoint sets, such as all
instances with the same `instanceId % n`. Record every material of each
instance in the same set. After each set except the last call
`batch.NextSegment(publish: true)` on the rendering thread. A true return
means the finished sets have replaced their counterparts. Other sets
continue to use their last complete selection. Finish with `batch.Publish()`.
Call `NextSegment()` without early publication for atomic changes such as
switching to a new inspection mode. A restart, the first view and a changed
set count also publish atomically.

For predictable motion use one `VirtualGeometryUpdateClock` per view. Call
`Predict(n)` at the beginning of a staged cut. Its lead and radius are in
seconds. Start a `VirtualGeometryViewPath` at the predicted pose and append
an equal number of earlier and later samples, in chronological order, at
uniform spacing out to the predicted radius. Skip the reference pose itself.
After the full publish report the elapsed camera time to `Observe`. Restart
the clock on a seek. The estimates depend on recent cost. An unpredictable
jump, a lens facing away from the reference half-space or a missed coverage
window requires a fresh view.

For staggered publication, subtract `ProjectionLag` from the predicted
time to sample each set's eye, forward axis and optical pixel scale for
`VirtualGeometryProjection`. Keep the reference basis for culling.
Use `SampleRange` with a zero-based set number to obtain its subinterval.
Set the instance and cluster planes from `ClipBounds(first, count, margin)`.
Use exactly the same slice of `Eyes` for swept occlusion, including reflected
occlusion. For mirrors updated only at final publication, choose the final
set. The full path is safe when no overlap is known. The path caches lens
slopes relative to the reference pose. Its optical extents describe the
largest actual lens and keep off-screen projection bounds independent of
how far the camera turns. A motion guard covers sampled visibility. It does
not guarantee the projected error at a different eye or a later time.

Do not advance the geometry allocator during this operation. Keep both
the current and incoming mappings valid until all views are complete.
Allow for the first and last presentation times in the visibility envelope.
Each set starts a new physical partition. More sets can increase the number
of draws and index re-expansions. Check both the update cadence and the
frame times. With a background worker or a tight cache, use the ordinary
`Begin()` and publish the whole selection.

The loader caches a conservative radius and maximum error for successive
blocks in child-first order. At runtime the selector skips a prefix only
when its entire bound fails the projected-error test with hysteresis.
This keeps the same requests and cut as testing each group, including
on a view with missing pages. The verifier checks both paths on every sweep.

To reject hidden geometry, reuse one `VirtualGeometryClusterFilter` per
worker and camera. Set the guarded frustum once, then set the transform for
each instance. Pass an optional `VirtualGeometryOcclusion` built with the same
viewpoint and solid occluders. `cut.Ranges(false, filter)` merges only adjacent
visible spans. Use `true` with the same filter to inspect individual clusters.
Depth visualization can use `cut.RangesByDepth(filter)` and
`part.ClusterDepth(range.Level, range.FirstCluster)`. This merges adjacent
visible clusters of equal depth while preserving the individual colors on
both sides of each depth transition.

The occlusion field stores 1024 azimuth columns of 256 elevation bins.
Each view needs about 1 MiB of reusable CPU scratch. A bin must be fully
covered before it can hide anything. To query a cluster, the field
projects its bounding sphere using the upper and lower tangent slopes,
rounds the projection outwards and checks the nearest face of the sphere
against all overlapping bins. A camera inside or too close to a bound
keeps the cluster. The four-lane and scalar paths use the same depth
comparisons. Validate both with `Tools/validate_world_rendering.cs`,
running the scalar case with `DOTNET_EnableHWIntrinsic=0`.

For large instances that pass the coarse visibility test, call
`occlusion.MayHideCenters(center, radius)` before enabling per-cluster
occlusion. Use the world position of `mesh.Low + mesh.Extent * 0.5f` and
`mesh.BoundsRadius` multiplied by the greatest absolute scale component.
This sphere encloses the cluster centers. A false result avoids all further
occlusion queries on that instance in this view. Continue clipping against
the frustum and any finite reflection window.

A selector running on a worker or across browser frames can lag a moving
camera. Use a `VirtualGeometryViewEnvelope` centered on the expected display
pose. Call `TryInclude` with camera samples throughout the interval where the
selection will be visible. Include zoom, translation and rotation. Rebuild
at the actual pose if a sample falls behind the reference camera. At each
coarse and fine frustum test use the envelope's half-angle tangents and
expand the sphere radius by `Translation`. For example, the horizontal
test is `abs(x) <= z * tanX + (r + Translation) * sqrt(1 + tanX * tanX)`.
Pass the same allowance as the world-space margin to `SetFrustum`. Keep the
raster camera and units per pixel tied to the lens. The envelope covers the
sampled views. Increase the sampling rate or reserve extra margin for motion
between samples and use conservative occlusion bounds.

For a tight fit on one-sided moves, call `envelope.ClipBounds(eyes, margin)`
after adding all poses. The reference position is implicit. Supply the other
world positions again to calculate independent support values for the five
planes. Pass signed right, up and forward coordinates to `Intersects` for
each sphere. A successful `Contains` lets you skip the per-cluster plane
test. Handle the far plane and any finite reflection window separately.
Call `SetClipBounds` after `SetFrustum` to reuse these planes on clusters.
When reflecting the axes and eye together, keep the original bounds.

Pass the same **world-space eye positions** to
`VirtualGeometryOcclusion.BuildSwept(eye, walls, eyes)`. A wall can cover
a window at one endpoint of a dolly shot and reveal it at the other.
The buffer intersects the wall's angular extents over the supplied eyes
before rasterizing it. A query then costs the same as a stationary one.
The covered positions include the convex hull of the samples. A curved
path can extend outside this hull. Include intermediate samples and allow
clearance for the unsampled motion. Walls crossed by the path do not cull.

For a large set of walls, call `VirtualGeometryOcclusion.Gather` into a
reusable array once per camera. The returned count is the active prefix
for the primary view and horizontal reflections. Supply the upright
camera forward vector, the swept width and height tangents, and a margin
covering translation and any finite receiver extending past the image.
A vertical view keeps all walls. Gathering only shortens the potential
blocker list. Each view still builds its own depth buffer.

To generate physical backing for opaque, non-enterable shells, use
`WorldOccluderBuilder.Fit` on the source positions and triangles. Cache
the local cores per mesh. Call `AppendPanels` for each transform. The
fit intersects horizontal sections of the surface, insets the resulting
footprint and fits upright rectangles. This estimates an interior and
can seal small openings. Only opt in assemblies intended to be closed.
Inspect the resulting panels and render those same rectangles in all
relevant depth, color and reflection passes as permanent two-sided,
opaque geometry. Discard panels that would obstruct an opening.

The batch equivalent runs before generating the cluster hierarchy.

```powershell
dotnet run --file Tools/bake_world_occluders.cs -- source.bytes shells.bin panels.bin
```

The input starts with `XVGOCIN1`, a little-endian int32 count and one
record per opaque placement. Each record contains a zero-based mesh
index (int32), translation (3 floats), unit rotation (4 floats in XYZW
order) and scale (3 floats). The output starts with `XVGOCPL1`, an int32
count and six floats per panel (start XZ, end XZ, bottom and top).
The minimum local span defaults to seven mesh units. The optional fourth
argument sets the span for meshes authored at another scale.

For a moving mirror view use
`BuildSweptReflection(eye, height, walls, eyes)` with the **unreflected**
camera and samples. It folds both parts of the ray about the specified
horizontal plane. An eye on or below that plane disables this optimization.

For a horizontal mirror viewed from above, call `BuildReflection` on a separate
occlusion buffer with the reflected eye and world-space plane height. Only use
solid opaque panels. The buffer tests both legs of the ray and preserves gaps
under raised walls. Its maximum distance limits the search for blockers.
Objects beyond the last blocker can still appear in reflections.

For rippled water, rough reflections or UV offsets, use
`BuildDistortedReflection(eye, height, walls, eyes, clipOffset: bias)`
with the real camera and the reflection shader's clipping bias in world
units. An offset sample can come from a ray whose original receiver
was hidden. Only the part of each wall above the reflected clip plane
occludes these samples. An empty path represents a fixed lens.

For a finite horizontal reflector, create a `PlanarReflectionWindow` with its
height and world X and Z limits. Optional `Through(eye, opening)` limits the
window to rays passing through a hole in an opaque horizontal deck above it.
Use the real camera to call `Visible` on this window and build a
`PlanarReflectionVolume` from the result. Skip the additional view if the
volume is invalid. Set the filter's frustum using the reflected camera,
then call `SetReflection(volume, margin)`. Use `Intersects` to discard entire
instances and request per-cluster clipping on partial intersections. The
volume is cleared by the next `SetFrustum`. Account for wave distortion and
camera motion in the aperture padding and the angular guard band. Test
visibility for each receiver independently and use separate selection
history for each view.

Use `window.EncloseMotion(eye, otherEyes)` on a finite mirror before building
the volume when delayed publication can move the reflected image across
its boundary. The inputs are real camera positions. The resulting bounds
are only for visibility. Keep the original receiver for shading. For a
moving opening or clipped window, first include the whole area visible
from all of the sampled cameras.

For predictable camera moves, record several `stream.RecordView()` plans.
`TryPrefetchSequence` combines their requests if the pool can retain them.
A failed admission leaves the current plan untouched. Use `Prefetch` with
a rolling pair of views on smaller devices. `PendingGroups` includes predicted
pages while `MissingGroups` counts only groups needed for the current view.
Call `ClearPrefetch` when the move ends.

This path uses CPU selection and GPU indexed draws. An error threshold and
hysteresis reduce visible changes. Missing pages, extreme magnification or
a tight memory budget can still expose a transition. For a legacy XVBATCH1
asset, `HasHierarchy` is false and a separate legacy selector is required.

### Verify a packaged hierarchy

Use the unpaged `XVBATCH2` asset and its adjacent `.meta` file as the reference.
Pass any number of player `Content` directories or Android APKs. The reference
and each player must use the same asset GUID.

```powershell
dotnet run --file Tools/validate_batch_delivery.cs -- path/to/scene.bytes path/to/Content path/to/player.apk
```

The check opens the bundle or packaged asset, then reads every external page
through the runtime archive, including the files embedded in an APK. It allows
different page sizes and vertex remaps. It checks each mesh's bounds, material
slots, cluster metadata, group links, errors, application payload and ordered
triangle corners. Positions, texture coordinates and normals must match the packed
reference bit for bit. The output distinguishes residency groups from IO pages.
The byte totals include the directory and encoded page data before any outer
container compression.

## Cost and limits

- For fully resident assets a zero cluster limit shares one full vertex buffer. With compute and indexed indirect
  drawing, Vulkan, D3D11, D3D12 and WebGPU can count visible clusters, calculate
  submesh offsets and write the selected indices on the GPU. Set `UseGpuCulling = false`
  for CPU selection. Metal and WebGL2 currently use the CPU selector.
- Positive limits use CPU selection with per-instance GPU pages. The selector reserves
  space for every root. When all leaves cannot fit, a priority queue spends the
  remaining slots on the largest projected errors. A parent stays visible until
  the entire visible replacement fits and its pages are available.
  Only changed vertex pages are uploaded. For unpaged assets the full baked
  hierarchy stays in CPU memory. All paths use hardware rasterization.
- Perspective selection includes off-axis magnification and keeps a refined
  region until the error falls below the entry threshold divided by 1.16.
  Orthographic shadows leave camera history intact. The indirect path uses
  one extra 32-bit word per cluster in each renderer. It reuses the decision
  from the counting pass when emitting indices. The stateless CPU helper
  `VirtualGeometrySelector.Select` evaluates one isolated view.
- Each material's GI proxy uses a complete LOD targeting 512 triangles. A stalled
  simplification can exceed this target. Moving instances reuse mesh acceleration
  structures. Each pending hardware build owns its transforms and mesh references.
  Auto tracing uses available hardware, compute or software support. GPU work is
  limited by both the scene update budget and the quality preset.
- `ScreenDetail` defaults to zero. Positive values add an eight-tap diffuse gather at
  one quarter of each image dimension and a depth-aware composite. Missing hits retain
  world-space light. The correction skips multisampled targets and GI debug views.
  Screen-space reflections remain a separate rendering feature.
- Inspect `RenderStats.Last` for `VgDrawCalls`, `VgResidentBytes`, `VgPageUploads`,
  `VgPageUploadBytes` and `SurfaceCachePasses`. Resident bytes cover managed VG
  geometry buffers and exclude per-draw scratch buffers and driver overhead.

## Capture a streamed editor view

For `--play-on-load --panel-screenshot` you can pass
`--screenshot-ready "[World] first view ready"` and emit an info or success
log with this prefix once the initial visible pages and draw lists are ready.
Matching is literal and case-sensitive. The editor arms the match just before
Play, so a previous import or old log file cannot satisfy it. The optional
`XENGINE_SCREENSHOT_DELAY` interval begins after that signal. A missing signal
exits with an error without writing the screenshot after 120 seconds by
default. Set `XENGINE_SCREENSHOT_TIMEOUT` to a positive integer number of
seconds to change this wait. Captures without the option keep their timer.

## Verify from the engine root

```powershell
dotnet run --file Tools/validate_world_render.cs
dotnet run --file Tools/validate_world_render.cs -- Vulkan
dotnet run --file Tools/validate_world_render.cs -- WebGPU
dotnet run --file Tools/validate_webgpu_compute.cs
dotnet run --file Tools/validate_world_rendering.cs
dotnet run --file Tools/validate_world_occluders.cs
dotnet run --file Tools/validate_world_import.cs
dotnet run --file Tools/validate_world_budget.cs
dotnet run --file Tools/validate_world_streaming.cs
dotnet run --file Tools/validate_geometry_streaming.cs
dotnet run --file Tools/validate_texture_streaming.cs
dotnet run --file Tools/validate_batch_streaming.cs
dotnet run --file Tools/validate_atlas_streaming.cs
dotnet run --file Tools/validate_world_preview.cs
```

The first command exercises CPU hierarchy traversal, page limits, GI ray hits,
camera travel and history. The GPU runs compare selected indices, read page vertices
and measure color bleeding beside a red wall. On inline ray tracing hardware the
test also records two pending top-level builds with different transforms. Optional
`.bytes` arguments after the backend exercise scan fixtures with a bounded
simplification time.

The desktop WebGPU test uses wgpu-native. Browser, Android and mini-game releases
need a separate run on their target host. Check shader compilation, frame output,
fallback selection and repeated scene switches with moving geometry.
