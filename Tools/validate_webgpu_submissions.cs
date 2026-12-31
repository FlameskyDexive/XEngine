#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_webgpu_submissions.cs
// On Windows also run with -- --threaded to test pipelined presentation.
// Requires a real native WebGPU device. Use immediate commands as a reference.
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;
using Kind = XEngine.Runtime.Rendering.GenericMaterialUniformPacking.GenericUniformOpKind;
using Op = XEngine.Runtime.Rendering.GenericMaterialUniformPacking.GenericUniformOp;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static void CheckUniformTemplates()
{
    var cache = new MaterialUniformSnapshotCache();
    var values = new PropertyState();
    Op[] plan = [
        new("_R", 0, Kind.Float, default, default),
        new("_B", 4, Kind.Int, default, default),
        new("_D", 8, Kind.Vec2, default, default),
        new("_E", 16, Kind.Vec3, default, default),
        new("_A", 32, Kind.Vec4, default, default),
        new("_LiveTemplate", 48, Kind.Vec4, new Float4(13, 12, 11, 10), default),
        new("_M", 64, Kind.Matrix44, default, default)
    ];
    values.SetFloat("_R", 21f);
    values.SetInt("_B", 17);
    values.SetVector("_D", new Float2(2, 3));
    values.SetVector("_E", new Float3(4, 5, 6));
    values.SetColor("_A", new Color(.2f, .4f, .6f, 1f));
    values.SetMatrix("_M", Float4x4.Identity);
    var stored = new byte[144];
    var reference = new byte[144];
    Check(!cache.TryPack(plan, values, null, stored), "Cached mutable material");
    values.AssignSnapshotId();
    try
    {
        for (int i = 0; i < 12; ++i)
        {
            PropertyState.SetGlobalVector4Internal("_LiveTemplate", new Float4(i, i+1, i+2, 1));
            if (i == 3) values.SetVector("_A", new Float4(-3, 2, -1, 0));
            if (i == 5) values.SetFloat("_R", 4);
            if (i == 8) PropertyState.s_globalVectors4.TryRemove("_LiveTemplate", out _);
            stored.AsSpan().Fill(255);
            GenericMaterialUniformPacking.Pack(plan, values, null, reference);
            Check(cache.TryPack(plan, values, null, stored) && stored.AsSpan().SequenceEqual(reference),
                "Template changed local overrides, live globals or padding");
        }
        long memory = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; ++i)
            Check(cache.TryPack(plan, values, null, stored), "Lost immutable template");
        Check(memory == GC.GetAllocatedBytesForCurrentThread(), "Template allocated on a hit");
        Check(!cache.TryPack([..plan, new("_Bad", 64, Kind.Int, default, default)], values, null, stored)
           && !cache.TryPack([..plan, new("_Array", 128, Kind.FloatArray, default, default)], values, null, stored),
            "Overlapping or mutable field cached");
    }
    finally { PropertyState.s_globalVectors4.TryRemove("_LiveTemplate", out _); }
    Console.WriteLine("PASS immutable uniform bytes, globals, padding, overrides and zero allocation on hits");
}

static void CheckUniformLayout()
{
    var system = new (string Name, WebGPUBuiltins Flag)[]
    {
        ("GlobalUniforms", WebGPUBuiltins.Global),
        ("ObjectUniforms", WebGPUBuiltins.Object),
        ("StandardLighting", WebGPUBuiltins.Lighting),
        ("StandardShadows", WebGPUBuiltins.Shadows),
        ("StandardReflectionProbes", WebGPUBuiltins.ReflectionProbes),
        ("StandardLightCookies", WebGPUBuiltins.LightCookies),
        ("UIVS", WebGPUBuiltins.UIVertex),
        ("UIPS", WebGPUBuiltins.UIFragment),
    };
    Check(GenericMaterialUniformPacking.EngineManagedUniformBuffers.SetEquals(system.Select(x => x.Name)),
        "The dedicated uniform list changed");
    var slots = new List<ShaderBindingSlot>();
    WebGPUBuiltins expected = WebGPUBuiltins.None;
    foreach (var (name, flag) in system)
    {
        var dedicated = new ShaderBindingSlot(ShaderBindingKind.Buffer, slots.Count, name);
        var single = new WebGPUShaderLayoutResource([dedicated]);
        Check(single.MaterialBuffers.Length == 0 && single.Builtins == flag, name);
        slots.Add(dedicated);
        expected |= flag;
    }
    slots.Add(new(ShaderBindingKind.StructuredBuffer, 20, "ReadOnlyTable"));
    slots.Add(new(ShaderBindingKind.Buffer, 21, "BlitMaterial"));
    slots.Add(new(ShaderBindingKind.StorageBuffer, 22, "WriteTable"));
    slots.Add(new(ShaderBindingKind.Buffer, 23, "XEnginePerFrame"));
    slots.Add(new(ShaderBindingKind.Buffer, 24, "Custom", byteSize: 64));
    var combined = new WebGPUShaderLayoutResource(slots.ToArray());
    Check(combined.Builtins == (expected | WebGPUBuiltins.PerFrame), "Missing engine uniforms");
    Check(combined.MaterialBuffers.Select(s => s.Name).SequenceEqual(["BlitMaterial", "XEnginePerFrame", "Custom"]) &&
        combined.MaterialBuffers[2].ByteSize == 64, "Material order or metadata changed");
    var empty = new WebGPUShaderLayoutResource([]);
    Check(empty.Builtins == WebGPUBuiltins.None && empty.MaterialBuffers.Length == 0, "Leaked flags");
    Console.WriteLine("PASS WebGPU engine, material, storage and empty buffer layouts");
}

CheckUniformLayout();
CheckUniformTemplates();

static void CheckObjectTemplates()
{
    var cache = new ObjectUniformSnapshotCache();
    var stable = new PropertyState();
    stable.SetInt("_ObjectID", 55);
    stable.SetInt("_GIMode", 2);
    stable.SetInt("_RenderingLayerMask", 8);
    stable.SetInt("_LightmapUV", 1);
    stable.SetInt("_BakedLightingFlags", 7);
    stable.SetFloat("_ReceiveShadows", 0f);
    stable.SetFloat("_LodFade", -0.75f);
    stable.SetMatrix("xengine_PrevObjectToWorld", default);
    stable.SetVector("_LightmapScaleOffset", new Float4(1,2,3,4));
    stable.SetVector("xengine_SHC", new Float4(5,6,7,8));
    stable.AssignSnapshotId();
    cache.Resolve(stable, out var draw, out bool material);
    Check(!material && draw._ObjectID == 55 && draw._GIMode == 2 && draw._LightmapUV == 1
        && draw._RenderingLayerMask == 8 && draw._ReceiveShadows == 0 && draw._LodFade == -0.75f
        && draw._BakedLightingFlags == 7 && draw._LightmapScaleOffset.Equals(new Float4(1,2,3,4))
        && draw.xengine_SHC.Equals(new Float4(5,6,7,8))
        && draw.xengine_PrevObjectToWorld.Equals(default(Float4x4)), "Object packing");
    draw.xengine_ObjectToWorld = default;
    draw._ObjectID = 99;
    cache.Resolve(stable, out draw, out material);
    Check(!material && draw._ObjectID == 55 && draw.xengine_ObjectToWorld.Equals(Float4x4.Identity),
        "Per-draw commands mutated the immutable instance");
    var mutable = new PropertyState();
    mutable.SetInt("_ObjectID", 3);
    cache.Resolve(mutable, out draw, out material);
    Check(!material && draw._ObjectID == 3 && draw._ReceiveShadows == 1 && draw._GIMode == 0, "New draw inherited GI");
    mutable.SetFloat("_Metallic", .75f);
    mutable.SetInt("_ObjectID", 4);
    cache.Resolve(mutable, out draw, out material);
    Check(material && draw._ObjectID == 4, "Pooled instance reused cached values");
    mutable.AssignSnapshotId();
    cache.Resolve(mutable, out draw, out material);
    cache.Resolve(mutable, out draw, out material);
    Check(material && draw._ObjectID == 4, "Material override lost on hit");
    cache.Resolve(null, out draw, out material);
    Check(!material && draw._ObjectID == 0 && draw._ReceiveShadows == 1, "Null state retained instance");
    cache.Resolve(stable, out draw, out material);
    long start = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 8192; i++) cache.Resolve(stable, out draw, out material);
    Check(GC.GetAllocatedBytesForCurrentThread() == start && !material && draw._ObjectID == 55,
        "Unstable or allocating object snapshot hit");
    Console.WriteLine("PASS instance packing, transforms, baked GI, material overrides, pooled draws and allocation-free hits");
}

CheckObjectTemplates();
if (args.Contains("--uniforms-only")) return;

var sampledLayout = new ShaderBindingLayout {
    Textures = [
        new(ShaderBindingKind.Texture, 0, "_Tint"),
        new(ShaderBindingKind.Texture, 1, "_Other"),
        new(ShaderBindingKind.Texture, 2, "_Third"),
    ],
    Samplers = [
        new(ShaderBindingKind.Sampler, 0, "_TintSampler"),
        new(ShaderBindingKind.Sampler, 1, "_Tint_Sampler"),
        new(ShaderBindingKind.Sampler, 2, "_Other_saMplEr"),
        new(ShaderBindingKind.Sampler, 3, "_CameraDepthSampler"),
        new(ShaderBindingKind.Sampler, 4, "Linear"),
    ],
};
var groups = ShaderDescriptorLayoutPlan.Create(sampledLayout).BindGroups;
var lookup = WebGPUSamplerSource.Build(sampledLayout.Textures, groups);
Check(groups.Length == 1 && lookup.Length == 1 && lookup[0].Length == 8, "Bad sampler group");
int inspected = 0;
for (int i = 0; i < groups[0].Bindings.Length; ++i)
{
    var slot = groups[0].Bindings[i].Slot;
    if (slot.Kind != ShaderBindingKind.Sampler) continue;
    var source = lookup[0][i];
    Check(slot.Slot switch {
        0 => source.Direct == "_Tint" && source.BySlot == null,
        1 => source.Direct == "_Tint_" && source.Underscore == "_Tint" && source.BySlot == "_Other",
        2 => source.Direct == null && source.Underscore == "_Other" && source.BySlot == "_Third",
        3 => source.Point,
        4 => !source.Point && source.Direct == null && source.Underscore == null && source.BySlot == null,
        _ => false,
    }, slot.Name);
    inspected++;
}
Check(inspected == sampledLayout.Samplers.Length, "Missing reflected sampler");
static void CheckThreadedSubmission(WebGPUGraphicsDevice device)
{
    Check(Graphics.HasDedicatedRenderThread, "No render worker");
    Check(!Graphics.SupportsPresentationSurfaces && !Graphics.TryGetPrimaryPresentationSurface(out _),
        "Wrapping the single-surface backend advertised multi-window support");
    using var target = new RenderTexture(8, 8, true, [TextureImageFormat.Color4b]);
    var texture = target.InternalTextures[0];
    var worker = (RenderThreadGraphicsDevice)Graphics.Device!;
    byte[] expected = new byte[8 * 8 * 4];
    for (int i = 0; i < expected.Length; i += 4)
    {
        expected[i] = (byte)i;
        expected[i + 3] = 255;
    }

    const string binding = "_QueuedPrepass";
    using (var handle = new RTHandle("Threaded test prepass"))
    {
        var prepass = handle.Alloc(8, 8, true, [TextureImageFormat.Color4b]);
        var input = prepass.InternalTextures[0];
        using var bind = Graphics.GetCommandBuffer();
        bind.SetGlobalTexture(binding, input);
        Graphics.Submit(bind);
        handle.Release();
        Check(!input.IsDisposed, "Released an attachment before the retirement point");
        Graphics.FlushDeferredDisposes();
        Check(input.IsDisposed && PropertyState.s_globalTextures.TryGetValue(binding, out var bound)
            && ReferenceEquals(input, bound), "Queued binding was not translated before retirement");

        // Recording a binding does not give the owner an indefinite lease.
        // If already disposed at playback it must clear the previous binding.
        using var late = Graphics.GetCommandBuffer();
        late.SetGlobalTexture(binding, texture);
        late.SetGlobalTexture(binding, input);
        Graphics.SubmitAndWait(late);
        Check(!PropertyState.s_globalTextures.ContainsKey(binding), "Expired global texture was retained");
        Console.WriteLine("PASS queued prepass retirement and stale binding removal");
    }

    for (int pass = 0; pass <= 1; ++pass)
    {
        Graphics.MaxQueuedFrames = pass;
        for (int frame = 0; frame < 24; ++frame)
        {
            Graphics.BeginFrame();
            using var cmd = Graphics.GetCommandBuffer("Test threaded WebGPU clear");
            cmd.SetRenderTarget(target.frameBuffer);
            cmd.SetViewport(0, 0, 8, 8);
            cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth,
                (frame & 1) == 0 ? new Color(0, 1f, 0, 1) : new Color(0, 0, 1f, 1));
            Graphics.Submit(cmd);
            if (frame == 0)
            {
                ulong before = device.GetFenceValue();
                var alias = Graphics.CreateFramebuffer([new() { Texture = texture.Handle }], 8, 8);
                Check(alias.Handle != 0 && device.PendingCommands == 1, "Out-of-order framebuffer creation");
                alias.Dispose();
                bool failed = false;
                try { Graphics.CreateFramebuffer([], 8, 8); }
                catch (NotSupportedException) { failed = true; }
                Check(failed, "Validation error did not return to the calling thread");
                texture.SetData<byte>(expected.AsMemory(), 0, 0, 8, 8);
                Check(device.GetFenceValue() == before, "Resource creation drained the GPU queue");
                Check(device.PendingCommands == 0, "Texture write jumped ahead of a pending pass");
                Check(expected.AsSpan().SequenceEqual(device.ReadTexture2D(device.Textures[texture.Handle.Handle], 0)),
                    "Threaded upload or validation recovery failed");
            }
            Graphics.EndFrameAndWait();
            Check(worker.HasQueuedFrame == (pass == 1), "Wrong frame queue depth");
        }
        worker.WaitIdle();
        byte[] pixels = device.ReadTexture2D(device.Textures[texture.Handle.Handle], 0);
        Check(pixels.Length == expected.Length, "Missing render target data");
        for (int i = 0; i < pixels.Length; i += 4)
            Check(pixels[i] == 0 && pixels[i+1] == 0 && pixels[i+2] == 255 && pixels[i+3] == 255,
                $"Frame order changed at byte {i}: {Convert.ToHexString(pixels.AsSpan(i, 4))}");
        Console.WriteLine($"PASS threaded WebGPU with {pass} queued frames, validation, texture order and final pixels");
    }
}

GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.UseDedicatedRenderThread = args.Contains("--threaded");
Graphics.Initialize(debug: true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    int version = gpu.ValidationVersion;
    if (Graphics.UseDedicatedRenderThread)
    {
        CheckThreadedSubmission(gpu);
        Check(version == gpu.ValidationVersion, "Threaded WebGPU validation error");
        return;
    }
    using (var a = new Texture2D(2, 2, false, TextureImageFormat.Color4b))
    using (var b = new Texture2D(2, 2, false, TextureImageFormat.Color4b))
    {
        var cache = new WebGPUTextureSnapshotCache();
        var slots = new[] { new ShaderBindingSlot(ShaderBindingKind.Texture, 0, "_A"),
                            new ShaderBindingSlot(ShaderBindingKind.Texture, 1, "_B") };
        var state = new PropertyState();
        state.SetTexture("_A", a);
        state.SetTexture("_B", b);
        state.CaptureTextureHandles();
        Check(cache.Resolve(state, slots) == null, "Mutable binding data cached");
        state.AssignSnapshotId();
        Check(state.DirectTexturesReady, "Ready runtime texture bindings were missed");
        a.AssetID = Guid.NewGuid();
        Check(!state.DirectTexturesReady && !state.AreRecordedTexturesCurrent(state),
            "A new asset ID bypassed streaming");
        a.AssetID = Guid.Empty;
        Check(cache.Resolve(state, [slots[1], new(ShaderBindingKind.Texture, 2, "_Lightmap")]) == null,
            "Implicit lightmap fallback cached");
        Check(cache.Resolve(state, [slots[0], new(ShaderBindingKind.Texture, 2, "_Global")]) == null,
            "Late-bound name in snapshot");
        var table = cache.Resolve(state, slots);
        Check(table != null && ReferenceEquals(table["_A"], a.Handle) && ReferenceEquals(table["_B"], b.Handle),
            "Recorded handles missing");
        long memory = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; ++i)
            Check(ReferenceEquals(table, cache.Resolve(state, slots)), "Lost snapshot hit");
        Check(memory == GC.GetAllocatedBytesForCurrentThread(), "Allocating on a cache hit");
        state.SetTexture("_A", b);
        Check(!state.DirectTexturesReady, "Stale readiness after rebinding");
        state.CaptureTextureHandles();
        Check(ReferenceEquals(cache.Resolve(state, slots)?["_A"], b.Handle), "Stale handle");
        for (int i = 0; i < 129; ++i)
        {
            var next = new PropertyState();
            next.SetTexture("_A", a);
            next.SetTexture("_B", a);
            next.CaptureTextureHandles();
            next.AssignSnapshotId();
            Check(ReferenceEquals(cache.Resolve(next, slots)?["_B"], a.Handle), "Entry collision");
        }
        Check(ReferenceEquals(cache.Resolve(state, slots)?["_B"], b.Handle), "Snapshot collided with a newer entry");
        Console.WriteLine("PASS immutable texture bindings, globals, changed handles, cache replacement and allocation-free hits");
    }
    int views = 19;
    int bytes = 32 * 12 * sizeof(float);
    var patches = new GraphicsBuffer[views];
    var expected = new byte[views][];
    if (!Shader.LoadDefault(DefaultShader.SurfaceCacheCompute).GetPass("PatchUpdate").TryGetVariant(null, out var kernel)
        || kernel == null) throw new InvalidOperationException("No patch shader");

    float[] input = new float[bytes / sizeof(float)];
    for (int i = 0; i < 32; i++)
    {
        input[i * 12] = .02f * i;
        input[i * 12 + 5] = 1;
        input[i * 12 + 8] = i;
    }
    void Dispatch(GraphicsBuffer b, int count)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetComputeShader(kernel);
        cmd.SetInt("_PatchCount", count);
        cmd.SetBuffer("_Patches", b);
        cmd.DispatchCompute(1);
        Graphics.Submit(cmd);
    }
    byte[] Read(GraphicsBuffer b) => gpu.ReadBuffer(gpu.Buffers[b.Handle], 0, bytes);
    void Write(GraphicsBuffer b, float[] floats)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.UpdateBuffer<float>(b, floats);
        Graphics.Submit(cmd);
    }

    using var reference = Graphics.CreateBuffer(BufferType.StructuredBuffer, input, dynamic:true);
    for (int i = 0; i < views; ++i)
    {
        patches[i] = Graphics.CreateBuffer(BufferType.StructuredBuffer, input, dynamic:true);
        Write(reference, input);
        Dispatch(reference, i + 2);
        Check(gpu.PendingCommands == 0, "An out-of-frame submission was delayed");
        expected[i] = Read(reference);
        if (i != 0) Check(!expected[i].AsSpan().SequenceEqual(expected[i - 1]), "Identical probe results");
    }

    for (int frame = 0; frame < 3; ++frame)
    {
        foreach (var b in patches) Write(b, input);
        Graphics.BeginFrame();
        long before = gpu.SubmissionCount;
        for (int i = 0; i < views; ++i)
            Dispatch(patches[i], i + 2);
        Check(gpu.PendingCommands > 0, "No command buffering");
        Graphics.EndFrameAndWait();
        Check(gpu.PendingCommands == 0, "EndFrame did not submit the last commands");
        long submits = gpu.SubmissionCount - before;
        Check(submits > 0 && submits < views, "No reduction in submissions");
        for (int i = 0; i < views; ++i)
            Check(Read(patches[i]).AsSpan().SequenceEqual(expected[i]), $"Shared uniforms at frame {frame}, view {i}");
        Console.WriteLine($"PASS {views} dispatches in {submits} queue submissions with independent parameters");
    }

    using var rt = new RenderTexture(8, 8, true, [TextureImageFormat.Color4b]);
    void Clear(Color color)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetRenderTarget(rt.frameBuffer);
        cmd.SetViewport(0, 0, 8, 8);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, color);
        Graphics.Submit(cmd);
    }
    Graphics.BeginFrame();
    Write(reference, input);
    Dispatch(reference, 7);
    Check(Read(reference).AsSpan().SequenceEqual(expected[5]), "Readback missed a buffered dispatch");
    Check(gpu.PendingCommands == 0, "Readback left work pending");
    Write(reference, input);
    Dispatch(reference, 7);
    Write(reference, input);
    Check(System.Runtime.InteropServices.MemoryMarshal.AsBytes(input.AsSpan()).SequenceEqual(Read(reference)),
        "A later queue write overtook earlier shader work");
    var texture = rt.InternalTextures[0];
    byte[] Pixels() => gpu.ReadTexture2D(gpu.Textures[texture.Handle.Handle], 0);
    Clear(new Color(1f, 0, 0, 1));
    byte[] pixels = Pixels();
    for (int i = 0; i < pixels.Length; i += 4)
        Check(pixels[i] == 255 && pixels[i+1] == 0 && pixels[i+2] == 0 && pixels[i+3] == 255, "Wrong cleared pixel");
    Clear(new Color(0, 0, 1f, 1));
    ulong beforeResources = gpu.GetFenceValue();
    var alias = Graphics.CreateFramebuffer([new() { Texture = texture.Handle }], 8, 8);
    Check(alias.Handle != 0 && gpu.PendingCommands == 1, "Creating a framebuffer flushed existing draws");
    alias.Dispose();
    bool invalid = false;
    try { Graphics.CreateFramebuffer([], 8, 8); }
    catch (NotSupportedException) { invalid = true; }
    Check(invalid, "Invalid attachments must fail synchronously");
    texture.SetData<byte>(pixels.AsMemory(), 0, 0, 8, 8);
    Check(beforeResources == gpu.GetFenceValue(), "Resource commands waited for GPU completion");
    Check(gpu.PendingCommands == 0, "The texture write overtook an earlier clear");
    Check(Pixels().AsSpan().SequenceEqual(pixels), "Texture update overtook a queued pass");
    using (var cmd = Graphics.GetCommandBuffer())
    {
        cmd.SetRenderTarget(rt.frameBuffer);
        cmd.SetViewport(0, 0, 8, 8);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0, 0, 1, 1));
        cmd.EncodeUpdateTexture2D(texture.Handle, 0, 0, 0, 8, 8, pixels);
        Graphics.Submit(cmd);
    }
    Check(Pixels().AsSpan().SequenceEqual(pixels), "An upload overtook a clear in the same command stream");
    Clear(new Color(0, 1f, 0, 1));
    gpu.WaitIdle();
    Check(gpu.PendingCommands == 0, "Idle wait left queued work");
    Graphics.EndFrameAndWait();
    foreach (var b in patches) b.Dispose();
    Check(version == gpu.ValidationVersion, "WebGPU validation error");
    Console.WriteLine("PASS mid-frame readback, buffer and texture overwrites, pixels, idle and frame ordering");
}
finally
{
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}
