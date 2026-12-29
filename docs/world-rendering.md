# Virtual geometry and Surface Cache GI

XEngine selects mesh clusters for rasterization and traces a separate, view-independent
mesh for indirect diffuse light. A building behind the camera can still occlude a ray.
The two paths share the same source asset and instance transforms.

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

## Cost and limits

- A zero cluster limit shares one full vertex buffer. With compute and indexed indirect
  drawing, Vulkan, D3D11, D3D12 and WebGPU can count visible clusters, calculate
  submesh offsets and write the selected indices on the GPU. Set `UseGpuCulling = false`
  for CPU selection. Metal and WebGL2 currently use the CPU selector.
- Positive limits use CPU selection with per-instance GPU pages. The selector reserves
  space for every root and relaxes the pixel threshold until a complete cut fits.
  Only changed vertex pages are uploaded. The full baked asset stays in CPU memory.
  This covers GPU residency, with no disk or network streaming or software rasterizer.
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

## Verify from the engine root

```powershell
dotnet run --file Tools/validate_world_render.cs
dotnet run --file Tools/validate_world_render.cs -- Vulkan
dotnet run --file Tools/validate_world_render.cs -- WebGPU
dotnet run --file Tools/validate_webgpu_compute.cs
```

The first command exercises CPU hierarchy traversal, page limits, GI ray hits,
camera travel and history. The GPU runs compare selected indices, read page vertices
and measure color bleeding beside a red wall. On inline ray tracing hardware the
test also records two pending top-level builds with different transforms. Optional
`.bytes` arguments after the backend exercise ET.Game scan fixtures such as
`Stone0.bytes` and `Crag0.bytes` with a bounded simplification time.

The desktop WebGPU test uses wgpu-native. Browser, Android and mini-game releases
need a separate run on their target host. Check shader compilation, frame output,
fallback selection and repeated scene switches with moving geometry.
