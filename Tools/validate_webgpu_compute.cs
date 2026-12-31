#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// From the engine root run dotnet run --file Tools/validate_webgpu_compute.cs.
// Requires a GPU and wgpu-native. Pixel and counter checks deliberately fail on a no-op backend.
using System.Runtime.InteropServices;
using XEngine.Vector;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using static XEngine.Runtime.VertexFormat;

int errors = 0;
Debug.OnLog += (message, _, severity) => {
    if (severity is LogSeverity.Error or LogSeverity.Exception)
    {
        Interlocked.Increment(ref errors);
        Console.Error.WriteLine(message);
    }
};
GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.Initialize(debug:true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    Console.WriteLine(gpu.Capabilities.BackendName);
    VerifyTextureUpload(gpu);
    VerifyVolumeUpload(gpu);
    VerifyMaterialSnapshots();
    VerifyLiveTextures();
    VerifyReflectedBindings();
    VerifyTextureOverlays(gpu);
    VerifyCulling(gpu);
    VerifyExpansion(gpu);
    VerifyPartitions(gpu);
    VerifyGi(gpu);
    VerifyBindGroups();
    long prior = gpu.BindGroupReuses;
    VerifyFilter(gpu);
    if (gpu.BindGroupReuses <= prior)
        throw new Exception("Repeated dispatch never reused a descriptor set.");
    VerifyScene(gpu);
    if (errors != 0 || gpu.ComputePipelineCount != 6)
        throw new Exception($"Validation errors={errors}, cached compute pipelines={gpu.ComputePipelineCount}.");
    Console.WriteLine("PASS: six WebGPU pipelines, direct + indirect dispatch, page expansion, indexed indirect drawing and GI.");
}
finally
{
    Graphics.Dispose();
}

static ShaderVariant Kernel(DefaultShader asset, string name)
{
    var shader = Shader.LoadDefault(asset);
    if (!shader.GetPass(name).TryGetVariant(null, out var variant) || variant == null || !variant.Bytecode!.HasCompute)
        throw new Exception($"Could not compile {asset}/{name}.");
    return variant;
}

static void VerifyMaterialSnapshots()
{
    var shader = Shader.LoadDefault(DefaultShader.Standard);
    using var material = new Material(shader);
    material.SetFloat("_SnapshotValue", 1f);
    RenderStats.AdvanceFrameIndex();
    var initial = material.GetOrRentRenderSnapshot(shader, out bool initialPooled);
    material.SetFloat("_SnapshotValue", 2f);
    var secondPass = material.GetOrRentRenderSnapshot(shader, out bool secondPooled);
    RenderStats.AdvanceFrameIndex();
    var nextPass = material.GetOrRentRenderSnapshot(shader, out bool nextPooled);
    material.SetFloat("_SnapshotValue", 3f);
    var lastPass = material.GetOrRentRenderSnapshot(shader, out bool lastPooled);
    if (initialPooled || !secondPooled || !nextPooled || !lastPooled ||
        initial.GetFloat("_SnapshotValue") != 1 || secondPass.GetFloat("_SnapshotValue") != 2 ||
        nextPass.GetFloat("_SnapshotValue") != 2 || lastPass.GetFloat("_SnapshotValue") != 3)
        throw new Exception("Material versions must not alias across queued draws.");
    PropertyStatePool.Return(secondPass);
    PropertyStatePool.Return(nextPass);
    PropertyStatePool.Return(lastPass);
    RenderStats.AdvanceFrameIndex();
    RenderStats.AdvanceFrameIndex();
    var stable = material.GetOrRentRenderSnapshot(shader, out bool stablePooled);
    if (stablePooled || stable.GetFloat("_SnapshotValue") != 3 ||
        !ReferenceEquals(stable, material.GetOrRentRenderSnapshot(shader, out _)))
        throw new Exception("Stable materials did not resume caching after a dynamic pass.");

    // The public property block can be replaced in one step. Two states can
    // have the same local version but completely different contents.
    using var replacement = new Material(shader);
    var oldProperties = replacement._properties = new PropertyState();
    oldProperties.SetFloat("_SnapshotValue", 7);
    var old = replacement.GetOrRentRenderSnapshot(shader, out _);
    ulong seven = replacement.GetStateHash();
    var newProperties = replacement._properties = new PropertyState();
    newProperties.SetFloat("_SnapshotValue", 11);
    var next = replacement.GetOrRentRenderSnapshot(shader, out var pooled);
    if (oldProperties.MutationVersion != newProperties.MutationVersion ||
        old.GetFloat("_SnapshotValue") != 7 || next.GetFloat("_SnapshotValue") != 11)
        throw new Exception("Equal version replacement reused the previous material snapshot.");
    if (pooled) PropertyStatePool.Return(next);
    ulong eleven = replacement.GetStateHash();
    newProperties.SetFloat("_SnapshotValue", 15);
    if (seven == eleven || replacement.GetStateHash() == eleven)
        throw new Exception("A property block retained its old batching key.");
    Console.WriteLine("PASS equal-version material block replacement, direct mutation and render keys.");
}

static void VerifyTextureOverlays(WebGPUGraphicsDevice gpu)
{
    using var tile = new Texture2D(4, 4, false, TextureImageFormat.Color4b);
    using var decal = new Texture2D(4, 4, false, TextureImageFormat.Color4b);
    using var global = new Texture2D(4, 4, false, TextureImageFormat.Color4b);
    var baseline = new PropertyState();
    var overlay = new PropertyState();
    baseline.SetTexture("_MainTex", tile);
    overlay.SetTexture("_MainTex", decal);
    overlay.SetTexture("_DecalTest", decal);
    var translator = new WebGPUCommandTranslator(gpu);
    try
    {
        for (int phase = 0; phase < 5; phase++)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.SetProperties(baseline);
            if (phase == 2) cmd.SetGlobalTexture("_MainTex", global);
            if (phase == 3) cmd.ClearGlobalTexture("_MainTex");
            if (phase > 0) cmd.SetInstanceProperties(overlay);
            if (phase > 1) cmd.ClearInstanceProperties();
            if (phase == 4) cmd.ClearProperties();
            translator.Translate(cmd);
            bool bound = LookupTexture(translator, "_MainTex", out var main, false);
            bool present = LookupTexture(translator, "_DecalTest", out var extra, false);
            if (bound != (phase < 4) || (bound && main != (phase == 1 ? decal.Handle : tile.Handle)) ||
                present != (phase == 1) || (present && extra != decal.Handle))
                throw new Exception($"WebGPU material and object texture overlay mismatch at phase {phase}.");
        }
    }
    finally
    {
        PropertyState.s_globalTextures.TryRemove("_MainTex", out _);
        translator.ReleaseGpu();
    }
    Console.WriteLine("Material, global and object texture overlay restoration passed.");
}

[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
    Name = "TryGetBoundTexture")]
static extern bool LookupTexture(WebGPUCommandTranslator translator, string name, out GraphicsTexture texture, bool fallback);

static void VerifyLiveTextures()
{
    using var first = new Texture2D(4, 4, false, TextureImageFormat.Color4b) { Srgb = true };
    using var second = new Texture2D(4, 4, false, TextureImageFormat.Color4b);
    using var volume = new Texture3D(2, 2, 2);
    var p = new PropertyState();
    p.SetTexture("_Ink", first);
    p.SetTexture3D("_Grid", volume);
    RenderStats.AdvanceFrameIndex();
    var saved = p.GetOrRentInstanceSnapshot(out bool pooled);
    if (pooled || !ReferenceEquals(saved, p.GetOrRentInstanceSnapshot(out _)) ||
        !saved.TryGetRecordedTextureHandle("_Grid", out var grid) || grid != volume.Handle ||
        saved.TryGetRecordedTextureHandle(TextureType.Texture2D, "_Grid", out _) ||
        !saved.TryGetRecordedTextureHandle("_Ink", out var ink) || ink != first.Handle)
        throw new Exception("Stable texture bindings changed.");
    first.Srgb = false;
    var linear = p.GetOrRentInstanceSnapshot(out _);
    if (ReferenceEquals(saved, linear) || !linear.TryGetTextureSrgbDecode("_Ink", out var decode) || decode != 0)
        throw new Exception("Same-frame decode-mode transition lost.");
    first.Dispose();
    if (linear.AreRecordedTexturesCurrent(p))
        throw new Exception("Snapshot still current after dispose.");
    p.SetTexture("_Ink", second);
    var swapped = p.GetOrRentInstanceSnapshot(out bool rented);
    if (!saved.TryGetRecordedTextureHandle("_Ink", out var queued) || queued != ink ||
        !swapped.TryGetRecordedTextureHandle("_Ink", out var live) || live != second.Handle)
        throw new Exception("Replacing a texture changed an earlier draw.");
    if (rented) PropertyStatePool.Return(swapped);
    Console.WriteLine("Direct 2D/3D snapshots, decode, disposal and replacement passed.");
}

static void VerifyReflectedBindings()
{
    using var white = new Texture2D(2, 2, false, TextureImageFormat.Color4b);
    using var surface = new Texture2D(4, 4, false, TextureImageFormat.Color4b);
    using var grid = new Texture3D(2, 2, 2);
    using var shader = new Shader("Tests/ReflectionSlots", [
        new(white) { Name = "_MainTex" },
        new(white) { Name = "_CameraDepthTexture" },
        new(white) { Name = "_Ink" }
    ], []);
    var material = new PropertyState();
    material.SetTexture("_Ink", surface);
    material.SetTexture("_Layer7", white);
    material.SetTexture3D("_Grid", grid);
    material.CaptureTextureHandles();
    var bindings = new Dictionary<string, GraphicsTexture>(StringComparer.Ordinal);
    ShaderBindingSlot[] slots = [
        new(ShaderBindingKind.Texture, 0, "_Ink"),
        new(ShaderBindingKind.Texture, 1, "_CameraDepthTexture"),
        new(ShaderBindingKind.Texture, 2, "_Grid"),
        new(ShaderBindingKind.Texture, 3, "_Lightmap"),
        new(ShaderBindingKind.Texture, 4, "_SceneColor")
    ];
    PropertyState.s_globalTextures["_CameraDepthTexture"] = surface;
    PropertyState.s_globalTextures["_SceneColor"] = surface;
    try
    {
        MaterialUniformPacking.ApplyReflectedTextureBindings(bindings, material, shader, slots);
        if (bindings.Count != 4 || bindings["_Ink"].Handle != surface.Handle.Handle ||
            bindings["_Grid"].Handle != grid.Handle.Handle ||
            bindings["_MainTex"].Handle != white.Handle.Handle ||
            bindings["_CameraDepthTexture"].Handle != surface.Handle.Handle)
            throw new Exception("Reflection slots lost an override, volume, depth or lightmap fallback.");
        MaterialUniformPacking.ApplyReflectedTextureBindings(bindings, null, shader, [slots[0]]);
        if (bindings.Count != 1 || bindings["_Ink"].Handle != white.Handle.Handle)
            throw new Exception("The previous draw leaked into a default binding.");
        MaterialUniformPacking.ApplyReflectedTextureBindings(bindings, material, shader, []);
        if (bindings.Count != 0) throw new Exception("Empty layouts must clear all textures.");
        MaterialUniformPacking.ApplyReflectedTextureBindings(bindings, material, shader, null);
        if (!bindings.ContainsKey("_Layer7")) throw new Exception("Layouts without reflection lost legacy slots.");
    }
    finally
    {
        PropertyState.s_globalTextures.TryRemove("_CameraDepthTexture", out _);
        PropertyState.s_globalTextures.TryRemove("_SceneColor", out _);
    }
    Console.WriteLine("Reflected material overrides, volumes, global inputs and resets passed.");
}

static void VerifyVolumeUpload(WebGPUGraphicsDevice gpu)
{
    // Neither the row nor the slice is 256-byte aligned. A two-slice patch starts
    // away from every origin so reversed axes or lost offsets change the payload.
    Graphics.BeginFrame();
    using var volume = new Texture3D(5, 3, 4);
    byte[] expected = new byte[5 * 3 * 4 * 4];
    for (int i = 0; i < expected.Length; i++)
        expected[i] = (byte)(i * 37 + 11);
    volume.SetData<byte>(expected);
    uint[] patch = [1, 2, 3, 4, 5, 6, 7, 8];
    volume.SetData<uint>(patch, 1, 1, 1, 2, 2, 2);
    for (int z = 0; z < 2; z++)
        for (int y = 0; y < 2; y++)
            MemoryMarshal.AsBytes(patch.AsSpan((z * 2 + y) * 2, 2))
                .CopyTo(expected.AsSpan((((z + 1) * 3 + y + 1) * 5 + 1) * 4));
    Graphics.EndFrameAndWait();
    var resource = gpu.Textures[volume.Handle.Handle];
    if (resource.Type != TextureType.Texture3D || resource.Depth != 4 || volume.GetSize() != expected.Length)
        throw new Exception("The volumetric image dimensions were lost.");
    byte[] readback = new byte[expected.Length];
    volume.GetData<byte>(readback);
    if (!readback.AsSpan().SequenceEqual(expected))
        throw new Exception("WebGPU 3D partial upload changed adjacent voxels or slices.");

    bool shortInput = false, shortOutput = false;
    try { volume.SetData<byte>(readback.AsMemory(1)); }
    catch (ArgumentException) { shortInput = true; }
    try { volume.GetData<byte>(readback.AsMemory(1)); }
    catch (ArgumentException) { shortOutput = true; }
    if (!shortInput || !shortOutput)
        throw new Exception("Volume access accepted an undersized byte buffer.");

    Graphics.BeginFrame();
    volume.RecreateImage(1, 3, 2);
    uint[] resized = [15, 3, 91, 49, 12, 33];
    volume.SetData<uint>(resized);
    Graphics.EndFrameAndWait();
    uint[] output = new uint[resized.Length];
    volume.GetData<uint>(output);
    if (!output.AsSpan().SequenceEqual(resized))
        throw new Exception("The recreated volume still uses the old dimensions.");
    Graphics.BeginFrame();
    using var field = new Texture3D(3, 2, 2, imageFormat: TextureImageFormat.R8Unorm);
    byte[] red = [0, 5, 10, 19, 111, 255, 246, 120, 90, 77, 30, 1];
    field.SetData<byte>(red);
    Graphics.EndFrameAndWait();
    byte[] values = new byte[red.Length];
    field.GetData<byte>(values);
    if (field.GetSize() != red.Length || !values.AsSpan().SequenceEqual(red))
        throw new Exception("R8Unorm volume samples must occupy exactly one byte per texel.");
    Console.WriteLine("PASS: non-aligned 3D upload, offset patch, resize, R8Unorm and RGBA readback.");
}

static void VerifyTextureUpload(WebGPUGraphicsDevice gpu)
{
    byte[] rows = [4,7,9,255, 12,14,29,64, 244,102,15,19, 20,21,23,71];
    byte[] png = XEngine.Runtime.Capture.PngEncoder.Encode(rows, 2, 2);
    using var input = new MemoryStream(png, writable: false);
    var image = Texture2D.DecodeForUpload(input);
    Graphics.BeginFrame();
    using var sampled = image.Upload(generateMipmaps: true);
    using var cached = image.Upload(retainSourcePixels: true);
    input.Position = 0;
    using var legacy = Texture2D.FromStream(input);
    sampled.SetTextureSamplerParameters(0, 4);
    Graphics.EndFrameAndWait();
    Texture2D.FlipRows(rows, 2, 2);
    if (sampled._importedPixels != null || cached._importedPixels == null ||
        !rows.AsSpan().SequenceEqual(cached._importedPixels) ||
        !rows.AsSpan().SequenceEqual(legacy._importedPixels))
        throw new Exception("Runtime and imported textures have inconsistent CPU pixel ownership.");
    var native = gpu.Textures[sampled.Handle.Handle];
    if (!rows.AsSpan().SequenceEqual(gpu.ReadTexture2D(native, 0)))
        throw new Exception("Decoded RGBA payload changed during texture upload.");
    if (native.AnisoLevel != 4 || native.EffectiveAnisotropy(QualitySettings.AnisotropicFilteringMode.Enable) != 4 ||
        native.EffectiveAnisotropy(QualitySettings.AnisotropicFilteringMode.Disable) != 1 ||
        native.EffectiveAnisotropy(QualitySettings.AnisotropicFilteringMode.ForceEnable) != 8)
        throw new Exception("WebGPU did not honor the texture sampler override or quality setting.");
    Graphics.BeginFrame();
    sampled.SetTextureFilters(TextureMin.LinearMipmapNearest, TextureMag.Linear);
    Graphics.EndFrameAndWait();
    if (native.EffectiveAnisotropy(QualitySettings.AnisotropicFilteringMode.ForceEnable) != 1)
        throw new Exception("Anisotropy requires a linear mipmap filter on WebGPU.");
    Console.WriteLine("Texture upload, cache retention, orientation and sampler quality passed.");
}

static void VerifyCulling(WebGPUGraphicsDevice gpu)
{
    var count = Kernel(DefaultShader.VirtualGeometryCull, "CullCount");
    var prefix = Kernel(DefaultShader.VirtualGeometryCull, "CullPrefix");
    var write = Kernel(DefaultShader.VirtualGeometryCull, "CullWrite");
    using var clusters = Graphics.CreateBuffer<float>(BufferType.StructuredBuffer, new float[]{
        0,0,3,1, 0,0,3,0, 0,0,0,0, 0,1,0,0,
        50,0,3,1, 0,3,3,0, 0,0,0,0, 0,1,0,0,
    });
    using var input = Graphics.CreateBuffer<uint>(BufferType.StructuredBuffer, new uint[]{0,1,2,2,2,2});
    float[] view = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0,0,0,1, 0,0,1,1, 1,0,0,1, 0,1,0,16, 1,2,1,0];
    using var parameters = Graphics.CreateBuffer(BufferType.StructuredBuffer,view);
    int counterWords = VirtualGeometryGpuCulling.CounterWords(subMeshCount: 1, clusterCount: 2);
    using var counters = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[counterWords]);
    using var indices = Graphics.CreateBuffer(BufferType.IndirectBuffer,new uint[6]);
    using var draw = Graphics.CreateBuffer(BufferType.IndirectBuffer,new uint[5]);
    using var dispatch = Graphics.CreateBuffer(BufferType.IndirectBuffer,new uint[]{0,1,1,1});
    using var vertices = Graphics.CreateBuffer(BufferType.VertexBuffer, new float[] {-1,-1, 3,-1, -1,3});
    using var vao = new GraphicsVertexArray(new VertexFormat([new Element(VertexSemantic.Position,VertexType.Float,2)]),vertices,indices);
    using var target = new GraphicsTexture(TextureType.Texture2D,TextureImageFormat.Color4b);
    using (var allocate = Graphics.GetCommandBuffer())
    {
        allocate.EncodeAllocateTexture2D(target,0,16,16,0,[]);
        Graphics.SubmitAndWait(allocate);
    }
    var fb = new GraphicsFrameBuffer([new GraphicsFrameBuffer.Attachment { Texture = target }],16,16);
    using var paint = new ShaderVariant(new CompiledShaderBytecode(ShaderLanguage.Hlsl, ShaderBytecodeFormat.Wgsl,
        "@vertex fn vs(@location(0) p: vec2f)->@builtin(position) vec4f {return vec4f(p,0,1);}"u8.ToArray(),
        "@fragment fn fs()->@location(0) vec4f {return vec4f(0,1,0,1);}"u8.ToArray()));
    for(int frame=0;frame<3;frame++)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetBuffer("_Clusters",clusters);
        cmd.SetBuffer("_Params",parameters);
        cmd.SetBuffer("_Counters",counters);
        cmd.SetBuffer("_Args",draw);
        cmd.SetBuffer("_Indices",input);
        cmd.SetBuffer("_OutIndices",indices);
        cmd.SetRenderTarget(fb);
        cmd.SetViewport(0,0,16,16);
        cmd.ClearRenderTarget(ClearFlags.Color,default);
        cmd.SetComputeShader(count);
        cmd.DispatchCompute(1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute,counters);
        cmd.SetComputeShader(prefix);
        cmd.DispatchIndirect(dispatch,4);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute,counters);
        cmd.SetComputeShader(write);
        cmd.DispatchCompute(1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToVertex,indices);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToIndirect,draw);
        cmd.SetShader(paint);
        cmd.SetRasterState(new RasterizerState{DepthTest=false,DepthWrite=false,CullFace=RasterizerState.PolyFace.None});
        cmd.DrawIndexedIndirect(vao,Topology.Triangles,draw,0,true);
        Graphics.SubmitAndWait(cmd);
        var state = MemoryMarshal.Cast<byte, uint>(gpu.ReadBuffer(gpu.Buffers[counters.Handle], 0, 20));
        // Only the first root is visible. Both saved selection words are consumed by CullWrite.
        if (state[3] != 4u || state[4] != 0u)
            throw new Exception($"GPU culling saved an unexpected cut: {state[3]}, {state[4]}.");
        var words = MemoryMarshal.Cast<byte,uint>(gpu.ReadBuffer(gpu.Buffers[draw.Handle],0,20));
        var output = MemoryMarshal.Cast<byte,uint>(gpu.ReadBuffer(gpu.Buffers[indices.Handle],0,12));
        byte[] pixels = gpu.ReadTexture2D(gpu.Textures[target.Handle],0);
        int center = (8*16+8)*4;
        Console.WriteLine($"Draw {frame}: {string.Join(',',words.ToArray())}, indices {string.Join(',',output.ToArray())}, green {pixels[center+1]}");
        if (!words.SequenceEqual(new uint[]{3,1,0,0,0}) || !output.SequenceEqual(new uint[]{0,1,2}) || pixels[center+1] != 255)
            throw new Exception("GPU cluster selection or indexed indirect render failed.");
    }
    fb.Dispose();
}

static void VerifyExpansion(WebGPUGraphicsDevice gpu)
{
    const int count = 65539; // Cross the WebGPU X limit and leave a partial last row.
    var (x, y) = VirtualGeometryBatch.ExpansionGrid(count);
    uint[] descriptors = new uint[(count + 1) * 4];
    uint[] source = new uint[VirtualGeometryBatch.ClusterTriangles * 3];
    for (int i = 0; i < source.Length; i++) source[i] = (uint)(65535 - i);
    uint[] expected = new uint[(count - 1) * 3 + source.Length];
    descriptors[0] = count;
    descriptors[1] = x;
    for (int i = 0; i < count; i++)
    {
        int offset = (i + 1) * 4;
        int n = i == count - 1 ? source.Length : 3;
        uint section = (uint)i % 65535u;
        descriptors[offset] = 0;
        descriptors[offset + 1] = (uint)(i * 3);
        descriptors[offset + 2] = (uint)n;
        descriptors[offset + 3] = section;
        VirtualGeometryBatch.ExpandCpu(source.AsSpan(0, n), expected.AsSpan(i * 3, n), section);
    }
    using var pages = Graphics.CreateBuffer(BufferType.StructuredBuffer, descriptors);
    using var indices = Graphics.CreateBuffer(BufferType.StructuredBuffer, source);
    using var expanded = Graphics.CreateBuffer(BufferType.IndirectBuffer, new uint[expected.Length]);
    using var cmd = Graphics.GetCommandBuffer();
    cmd.SetComputeShader(Kernel(DefaultShader.VirtualGeometryCull, "ExpandPages"));
    cmd.SetBuffer("_PageIndices", indices);
    cmd.SetBuffer("_ExpandedIndices", expanded);
    cmd.SetBuffer("_PageClusters", pages);
    cmd.DispatchCompute(x, y, 1);
    cmd.ResourceBarrier(GpuBarrierKind.ComputeToVertex, expanded);
    Graphics.SubmitAndWait(cmd);
    var result = MemoryMarshal.Cast<byte, uint>(gpu.ReadBuffer(gpu.Buffers[expanded.Handle], 0, expected.Length * 4));
    if (!result.SequenceEqual(expected)) throw new Exception("Expanded page indices differ from the CPU cut.");
    Console.WriteLine($"Pages {count}: {x} x {y} grid, {expected.Length} indices matched.");
}

static void VerifyPartitions(WebGPUGraphicsDevice gpu)
{
    using var scene = new Scene();
    var owner = new GameObject("Partitions");
    scene.Add(owner);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    using var input = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 2, 0, 1 });
    using var dummy = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[32]);
    var storage = new VirtualGeometryBatch.Storage(dummy, input, dummy, dummy, 3);
    using var batch = new VirtualGeometryBatch(owner, default, storage, [material], []);
    var visible = new List<IRenderable>();
    foreach (int sections in new[] { 1, 65535, 65536, 0, 65539, 7 })
    {
        batch.Begin();
        for (int i = 0; i < sections; i++) batch.Select(0, 0, 3, 0, 0, 0);
        batch.Publish();
        visible.Clear();
        batch.Collect(visible);
        if (visible.Count != (sections + 65534) / 65535 || batch.VisibleTriangles != sections ||
            batch.VisibleClusters != sections)
            throw new Exception($"Partitioning failed for {sections} sections.");
        int triangles = 0;
        foreach (VirtualGeometryBatch.BatchDraw draw in visible)
        {
            using var cmd = Graphics.GetCommandBuffer();
            draw.Batch.Expand(cmd);
            Graphics.SubmitAndWait(cmd);
            var element = gpu.Buffers[draw.VertexArray.Indices!.Handle];
            var output = MemoryMarshal.Cast<byte, uint>(gpu.ReadBuffer(element, 0, draw.Count * sizeof(uint)));
            for (int i = 0; i < draw.Count; i += 3)
            {
                uint start = (uint)(i / 3) << 16;
                if (output[i] != start + 2 || output[i + 1] != start || output[i + 2] != start + 1)
                    throw new Exception($"Lost or reordered section at {i / 3}.");
            }
            triangles += draw.Count / 3;
        }
        if (triangles != sections) throw new Exception("Visible count differed from actual draw ranges.");
    }
    Console.WriteLine("Pages partition rollover, shrink, empty and reuse passed.");
}

static void VerifyBindGroups()
{
    var released = new HashSet<nint>();
    var cache = new WebGPUBindGroupCache(group =>
    {
        if (!released.Add(group)) throw new Exception("WebGPU binding released twice.");
    });
    WGPUBindGroupEntry[] bindings =
    [
        new() { binding = 0, buffer = 7, offset = 256, size = 32 },
        new() { binding = 1, textureView = 8 },
        new() { binding = 2, sampler = 9 },
    ];
    void Add(int id)
    {
        if (cache.Lookup(1, bindings, out int slot, out uint sig) != 0) throw new Exception("False hit.");
        cache.Store(slot, sig, 1, bindings, id);
        if (cache.Lookup(1, bindings, out _, out _) != id) throw new Exception("Lost group.");
    }
    Add(1);
    bindings[0].offset += 1ul << 32; // same low bits and signature
    Add(2);
    bindings[0].size += 1ul << 32;
    Add(3);
    bindings[1].binding = 5;
    Add(4);
    if (cache.Lookup(2, bindings, out _, out _) != 0) throw new Exception("Aliased layouts.");
    cache.Invalidate(8);
    if (cache.Count != 0 || released.Count != 4) throw new Exception("Retired view still bound.");
    Add(5);
    cache.Invalidate(9);
    Add(6);
    cache.Invalidate(7);
    for (int id = 7; id <= 4096; id++)
    {
        bindings[0].buffer = id;
        Add(id);
    }
    if (cache.Count > WebGPUBindGroupCache.Capacity) throw new Exception("Binding cache exceeded budget.");
    cache.Clear();
    cache.Clear();
    if (released.Count != 4096) throw new Exception("Leaked bind group.");
    Console.WriteLine("Bind groups: exact ranges, slot collisions, eviction and recycled handles passed.");
}

static void VerifyFilter(WebGPUGraphicsDevice gpu)
{
    var variant = Kernel(DefaultShader.SurfaceCacheCompute, "PatchUpdate");
    foreach (int count in new[] { 1, 31, 63, 64, 65, 129, 1024 })
    {
        float[] source = new float[count * 12];
        for (int i = 0; i < count; i++)
        {
            source[i * 12] = i * 0.019f;
            source[i * 12 + 5] = 1;
            source[i * 12 + 8] = (i % 7) * 0.3f;
            source[i * 12 + 11] = 0.5f;
        }
        using var buffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, source, dynamic: true);
        byte[]? previous = null;
        for (int frame = 0; frame < 3; frame++)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.UpdateBuffer<float>(buffer, source);
            cmd.SetComputeShader(variant);
            cmd.SetInt("_PatchCount", count);
            cmd.SetBuffer("_Patches", buffer);
            cmd.DispatchCompute(1, 1, 1);
            Graphics.SubmitAndWait(cmd);
            byte[] bytes = gpu.ReadBuffer(gpu.Buffers[buffer.Handle], 0, source.Length * 4);
            if (previous != null && !bytes.AsSpan().SequenceEqual(previous))
                throw new Exception($"Filter output changed at count={count}.");
            previous = bytes;
            var filtered = MemoryMarshal.Cast<byte, float>(bytes);
            for (int i = 0; i < count; i++)
            {
                float energy = source[i * 12 + 8], weight = 1f;
                for (int j = 0; j < count; j += Math.Max(1, count / 32))
                {
                    float d = source[j * 12] - source[i * 12];
                    if (i == j || d * d >= 9f) continue;
                    float w = 0.075f * MathF.Exp(-0.5f * d * d);
                    weight += w;
                    energy += source[j * 12 + 8] * w;
                }
                float value = filtered[i * 12 + 8];
                if (!float.IsFinite(value) || MathF.Abs(value - energy / weight) > 0.00005f || filtered[i * 12 + 11] != 0.5f)
                    throw new Exception($"Filter mismatch at {i}/{count}: {value} vs {energy / weight}.");
            }
        }
    }
    Console.WriteLine("SurfaceCache: deterministic filtering matched the reference up to 1024 patches.");
}

static void VerifyGi(WebGPUGraphicsDevice gpu)
{
    var estimate = Kernel(DefaultShader.SurfaceCacheCompute, "EstimateCompute");
    var patch = Kernel(DefaultShader.SurfaceCacheCompute, "PatchUpdate");
    using var input = Graphics.CreateBuffer(BufferType.StructuredBuffer,new float[]{1,0.5f,0.1f,1, 1,0,0,0, 0,1,0,0});
    using var dummy = Graphics.CreateBuffer(BufferType.StructuredBuffer,new float[64]);
    using var patches = Graphics.CreateBuffer(BufferType.StructuredBuffer,new float[]{0,0,0,1, 0,1,0,0, 0,0,0,0});
    using var cmd = Graphics.GetCommandBuffer();
    cmd.SetComputeShader(estimate);
    cmd.SetBuffer("_Params",input);
    foreach(string name in new[]{"_TlasNodes","_Instances","_BlasNodes","_Triangles","_Lights"})
        cmd.SetBuffer(name,dummy);
    cmd.SetBuffer("_Patches",patches);
    cmd.DispatchCompute(1);
    cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute,patches);
    cmd.SetComputeShader(patch);
    cmd.SetInt("_PatchCount",1);
    cmd.DispatchCompute(1);
    Graphics.SubmitAndWait(cmd);
    var output = MemoryMarshal.Cast<byte,float>(gpu.ReadBuffer(gpu.Buffers[patches.Handle],32,16));
    Console.WriteLine($"SurfaceCache: {string.Join(',',output.ToArray())}");
    if (!(output[0]>output[1] && output[1]>output[2] && output[2]>0 && output[3]==0.25f))
        throw new Exception("Unexpected irradiance readback.");
}

static void VerifyScene(WebGPUGraphicsDevice gpu)
{
    using var scene = new Scene();
    using var mesh = Mesh.CreateCube(Float3.One);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    var box = new GameObject("Box");
    scene.Add(box);
    var renderer = box.AddComponent<MeshRenderer>();
    renderer.Mesh = new AssetRef<Mesh>(mesh);
    renderer.Material = new AssetRef<Material>(material);
    var light = new GameObject("Sun");
    scene.Add(light);
    light.AddComponent<DirectionalLight>();
    var go = new GameObject("Camera");
    scene.Add(go);
    var camera = go.AddComponent<Camera>();
    go.Transform.Position = -go.Transform.Forward * 3;
    camera.ClearFlags = CameraClearFlags.SolidColor;
    using var target = new RenderTexture(128,128,true,[TextureImageFormat.Color4b]);
    camera.Target = target;
    QualitySettings.HeavyImageEffectsEnabled = true;
    scene.Gi.Enable = true;
    scene.Gi.Method = GiMethod.SurfaceCache;
    scene.Enable();
    for(int frame=0;frame<2;frame++)
    {
        Graphics.BeginFrame();
        camera.Render();
        Graphics.EndFrameAndWait();
        var image = gpu.ReadTexture2D(gpu.Textures[target.MainTexture.Handle.Handle],0);
        Console.WriteLine($"Cube {frame}: {Convert.ToHexString(image.AsSpan((64*128+64)*4,4))} VS {Convert.ToHexString(image.AsSpan(0,4))}.");
        if (image.AsSpan((64*128+64)*4,3).SequenceEqual(image.AsSpan(0,3)))
            throw new Exception("The Standard material cube did not draw over the clear color.");
    }
}
