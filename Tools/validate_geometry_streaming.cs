#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_geometry_streaming.cs [-- WebGPU|Vulkan]
using System.Runtime.InteropServices;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Runtime.VirtualGeometry.Generation;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static ViewerData View(float distance)
{
    var v = new ViewerData(-Float3.UnitZ * distance, Float3.UnitZ, Float3.UnitX, Float3.UnitY)
        { PixelHeight = 2160, PixelWidth = 3840, ProjectionMatrix = Float4x4.Identity };
    v.ProjectionMatrix[3, 3] = 0f;
    return v;
}

static void CheckCoverage(VirtualGeometryData mesh, List<int> visible)
{
    var selected = new HashSet<int>(visible);
    for (int leaf = 0; leaf < mesh.Levels[0].ClusterCount; leaf++)
    {
        int covered = 0;
        for (int c = leaf; c >= 0; c = mesh.Hierarchy.Parent[c])
            if (selected.Contains(c)) covered++;
        Check(covered == 1, "Missing or overlapping detail during progressive refinement");
    }
}

static byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
{
    VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
    WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
    _ => throw new NotSupportedException()
};

using var mesh = Mesh.CreateSphere(1, 80, 120);
var options = VirtualGeometryBakeOptions.Default;
options.ClusterTriangles = 88;
using var full = VirtualGeometryBaker.Generate(mesh, options);
var original = BuildWorldPages.Write(Serializer.Serialize(full));
var layout = VirtualGeometrySystem.DescribeResources(full);
int stride = layout.Layout.Size;
var far = View(100000);
var near = View(3f);
const float threshold = .00001f;
var expected = new List<int>();
VirtualGeometrySelector.SelectVisible(full, Float4x4.Identity, 1, in near, threshold, expected);
int desktopPages = 0;
var temp = Directory.CreateTempSubdirectory("xe-geometry-");
bool gpu = args.Length > 0;
if (gpu)
{
    GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
    Graphics.Initialize(debug: true);
}
try
{
    foreach (bool handheld in new[] { false, true })
    {
        var bytes = BuildWorldPages.Transform(original, temp.FullName, handheld);
        Check(bytes.Length < original.Length / 2, $"Startup geometry not reduced ({bytes.Length}/{original.Length})");
        var id = Guid.NewGuid();
        File.WriteAllBytes(Path.Join(temp.FullName, id + ".asset"), bytes);
        File.WriteAllBytes(Path.Join(temp.FullName, "asset_manifest.bin"), BuildWorldPages.Write(EchoObject.NewCompound()));
        using var provider = new DirectoryAssetStreamProvider(temp.FullName);
        using var player = new PlayerAssetBackend(AssetPackagingMode.LooseFiles, provider);
        AssetDatabase.Current = player;
        using var paged = (VirtualGeometryData)player.Get(id)!;
        Check(paged.DetailPageCount > 0 && paged.Stream!.Archive.External, "No exported detail pages");
        if (!handheld) desktopPages = paged.DetailPageCount;
        else Check(paged.DetailPageCount > desktopPages, "Mobile did not use smaller IO units");
        var proxy = paged.RayProxy(0)!;
        Check(proxy.Vertices.AsSpan().SequenceEqual(full.RayProxy(0)!.Vertices) &&
            proxy.Indices.AsSpan().SequenceEqual(full.RayProxy(0)!.Indices), "GI proxy changed");

        var profile = new WorldDeviceProfile(handheld, false, true, true, 8192, 0, 0);
        var budget = WorldRenderBudget.Resolve(profile) with { ConcurrentReads = 2, UploadBytesPerFrame = 384 * 1024 };
        using var cache = new WorldPageCache(budget);
        var slots = new VirtualGeometryPageCache(paged, paged.Clusters.Length, stride);
        var visible = new List<int>();
        var staging = new uint[slots.IndexCapacity];
        var ranges = new VgSubMeshRange[1];
        int Select(ViewerData view, float error) => slots.Select(paged, Float4x4.Identity, 1, view, error, staging, visible, ranges, cache);
        int distant = Select(far, 1);
        Check(distant > 0 && cache.Stats.Queued == 0 && cache.Stats.TransferredBytes == 0, "Far view loaded detail");
        int fallback = Select(near, threshold);
        Check(fallback > 0 && cache.Stats.Queued > 0 && cache.Stats.TransferredBytes == 0, "No synchronous coarse cut");
        CheckCoverage(paged, visible);

        VirtualGeometryGpuResources? physical = null;
        void Upload()
        {
            if (!gpu) return;
            using var cmd = Graphics.GetCommandBuffer();
            slots.Upload(cmd, paged, physical!, cache);
            Graphics.SubmitAndWait(cmd);
        }
        if (gpu)
        {
            physical = VirtualGeometrySystem.DescribeResources(paged);
            physical.VertexBuffer = Graphics.CreateBuffer(BufferType.VertexBuffer, new byte[slots.VertexCapacity * stride], dynamic: true);
            // Start with a fresh set of slots so even the first fallback cut has an upload.
            slots = new VirtualGeometryPageCache(paged, paged.Clusters.Length, stride);
            Select(near, threshold);
            Upload();
        }
        int steps = 0;
        while (!CollectionsMarshal.AsSpan(visible).SequenceEqual(CollectionsMarshal.AsSpan(expected)) && ++steps < 500)
        {
            Thread.Sleep(2);
            cache.BeginFrame(budget);
            Select(near, threshold);
            CheckCoverage(paged, visible);
            Upload();
        }
        Check(steps < 500 && cache.Stats.Failures == 0, "Stationary view did not converge " + cache.LastError);
        Check(ranges[0].Count == full.Levels[0].TriangleCount * 3, "Finest triangle count mismatch");

        byte[]? vertexBuffer = gpu ? Read(physical!.VertexBuffer, slots.VertexCapacity * stride) : null;
        int cursor = 0;
        var scratch = new byte[3 * options.ClusterTriangles * stride];
        var resident = new byte[scratch.Length];
        int streamedVertices = 0, residentVertices = 0;
        foreach (int c in visible)
        {
            var cluster = full.Clusters[c];
            VirtualGeometrySystem.WriteVertexRange(full, layout, scratch, cluster.VertexStart, cluster.VertexCount);
            var encoded = scratch.AsSpan(0, stride * cluster.VertexCount);
            if (paged.Stream!.IsPaged(c))
            {
                var payload = paged.Stream.Bytes(c, cache);
                Check(encoded.SequenceEqual(payload[..encoded.Length]), "Streamed vertex attributes changed");
                streamedVertices += cluster.VertexCount;
            }
            else
            {
                // A locked region can be identical at several levels. The
                // selector can use the resident copy without reading a page.
                // Validate against the source leaf, including local topology.
                var local = paged.Clusters[c];
                VirtualGeometrySystem.WriteVertexRange(paged, layout, resident, local.VertexStart, local.VertexCount);
                Check(encoded.SequenceEqual(resident.AsSpan(0, local.VertexCount * stride)), "Resident vertex attributes changed");
                var leaf = cluster;
                while (leaf.ChildGroupsCount != 0)
                {
                    var group = full.Groups[leaf.ChildGroupsStart];
                    Check(leaf.ChildGroupsCount == 1 && group.ClusterCount == 1, "Non-leaf resident at maximum detail");
                    leaf = full.Clusters[group.ClusterStart];
                }
                Check(leaf.IndexCount == cluster.IndexCount && leaf.VertexCount == cluster.VertexCount, "Resident copy lost detail");
                VirtualGeometrySystem.WriteVertexRange(full, layout, resident, leaf.VertexStart, leaf.VertexCount);
                Check(encoded.SequenceEqual(resident.AsSpan(0, leaf.VertexCount * stride)), "Resident copy differs from source");
                for (int j = 0; j < leaf.IndexCount; j++)
                    Check(full.Indices[leaf.IndexStart+j] - leaf.VertexStart == full.Indices[cluster.IndexStart+j] - cluster.VertexStart,
                        "Resident copy changed index order");
                residentVertices += cluster.VertexCount;
            }
            int vertex = (int)staging[cursor] - ((int)full.Indices[cluster.IndexStart] - cluster.VertexStart);
            if (vertexBuffer != null)
                Check(vertexBuffer.AsSpan(vertex * stride, encoded.Length).SequenceEqual(encoded), "GPU vertex page mismatch");
            for (int j = 0; j < cluster.IndexCount; j++)
                Check(staging[cursor++] == vertex + (int)full.Indices[cluster.IndexStart + j] - cluster.VertexStart, "Index mismatch");
        }
        Check(streamedVertices > 0, "No streamed vertex attributes tested");
        Console.WriteLine($"Full detail vertices from pages {streamedVertices}, unchanged resident regions {residentVertices}.");
        physical?.VertexBuffer.Dispose();
        if (gpu)
        {
            using var obj = new GameObject("Ordinary imported geometry");
            var camera = obj.AddComponent<Camera>();
            camera.WorldBudget = new WorldRenderGovernor(profile);
            var instance = obj.AddComponent<VirtualGeometryRenderer>();
            instance.Geometry = new AssetRef<VirtualGeometryData>(id);
            using var material = new Material();
            instance.Materials.Add(new(material));
            var draws = new List<IRenderable>();
            for (int frame = 0; frame < 300; frame++)
            {
                camera.WorldBudget.BeginFrame(frame, 16.67, 1080);
                draws.Clear();
                instance.OnRenderCollect(camera, draws, []);
                Check(draws.Count == 1, "Imported geometry missing from the draw list");
                instance.EnsureSelection(near, threshold);
                using var cmd = Graphics.GetCommandBuffer();
                instance.UploadVisiblePages(cmd);
                Graphics.SubmitAndWait(cmd);
                if (instance.LastVisibleTriangles == full.Levels[0].TriangleCount) break;
                Thread.Sleep(2);
            }
            Check(instance.LastVisibleTriangles == full.Levels[0].TriangleCount && !instance.GpuCullingActive,
                "Renderer did not republish the final cut for a stationary view");
            instance.ReleaseGpuResources();
            Graphics.FlushDeferredDisposes();
        }
        Console.WriteLine($"PASS handheld={handheld} GPU={(gpu ? args[0] : "none")} mesh {original.Length} -> {bytes.Length} bytes resident, " +
            $"{paged.DetailPageCount} pages, {distant / 3}/{fallback / 3}/{cursor / 3} distant/fallback/near triangles, {steps} steps, {cache.Stats.TransferredBytes} bytes fetched");
        AssetDatabase.Current = null;
    }
}
finally
{
    AssetDatabase.Current = null;
    if (gpu) Graphics.Dispose();
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-geometry-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory");
    temp.Delete(recursive: true);
}