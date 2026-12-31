#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_webgpu_mrt.cs [-- --threaded]
// Requires a native WebGPU device. Exercise mixed render targets and both temporal passes.
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;
using static XEngine.Runtime.VertexFormat;

int errors = 0;
Debug.OnLog += (message, _, severity) =>
{
    if (severity is LogSeverity.Error or LogSeverity.Exception)
    {
        Interlocked.Increment(ref errors);
        Console.Error.WriteLine(message);
    }
};
GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.UseDedicatedRenderThread = args.Contains("--threaded");
Graphics.Initialize(debug: true);
try
{
    if (Graphics.UseDedicatedRenderThread != Graphics.HasDedicatedRenderThread)
        throw new InvalidOperationException("Requested WebGPU submit mode is unavailable.");
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    VerifyFlatVaryings(gpu);
    VerifyMixedAttachments(gpu);
    int limit = Graphics.MaxFramebufferColorAttachments;
    var mrt = VerifyCameraEffects(gpu);
    if (WebGPUGraphicsDevice.ColorAttachmentLimit(8, null) != 8 ||
        WebGPUGraphicsDevice.ColorAttachmentLimit(8, "WeChat") != 1)
        throw new InvalidOperationException("Incorrect host attachment limit.");
    try
    {
        Graphics.MaxFramebufferColorAttachments = WebGPUGraphicsDevice.ColorAttachmentLimit(8, "WeChat");
        var single = VerifyCameraEffects(gpu);
        for (int i = 0; i < mrt.Length; i++)
            if (!float.IsFinite(single[i]) || !float.IsFinite(mrt[i]) || MathF.Abs(mrt[i] - single[i]) > .001f)
                throw new InvalidOperationException($"Reprojection differs at {i}: {single[i]} vs {mrt[i]}.");
        if (MathF.Abs(single[0]) < .005f || MathF.Abs(single[1]) < .005f)
            throw new InvalidOperationException("Lost camera motion after a translation.");
    }
    finally { Graphics.MaxFramebufferColorAttachments = limit; }
    if (errors != 0) throw new InvalidOperationException($"WebGPU reported {errors} errors.");
    Console.WriteLine("PASS WebGPU MRT, single-target camera motion, GTAO and SSR history.");
}
finally
{
    RenderTexture.DisposeTemporaryPool();
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}

static byte[] Read(WebGPUGraphicsDevice gpu, Texture2D texture)
{
    // Diagnostics below read the native resource table directly.
    if (Graphics.Device is RenderThreadGraphicsDevice worker) worker.DrainSubmittedCommands();
    return gpu.ReadTexture2D(gpu.Textures[texture.Handle.Handle], 0);
}

static void VerifyFlatVaryings(WebGPUGraphicsDevice gpu)
{
    // Passing the complete input to a helper causes Slang to materialize
    // a second, internal structure in addition to the raster interface.
    const string varyings = """
        struct Payload
        {
            float4 position : SV_Position;
            float2 texcoord : TEXCOORD0;
            nointerpolation uint3 id : TEXCOORD1;
        };

        """;
    var result = new RuntimeSlangShaderCompiler().Compile(new ShaderCompileRequest
    {
        TargetBackend = GraphicsBackend.WebGPU,
        Language = ShaderLanguage.Hlsl,
        ShaderName = "FlatVaryings",
        PassName = "Draw",
        VertexSource = varyings + """
            Payload main(float2 p : POSITION)
            {
                Payload o;
                precise float4 clip = float4(p, 0, 1);
                o.position = clip;
                o.texcoord = p + 4;
                o.id = uint3(19, 123, 251);
                return o;
            }
            """,
        FragmentSource = varyings + """
            float3 channels(Payload p)
            {
                if (p.texcoord.x < 0) discard;
                return float3(p.id) * (1.0 / 255.0);
            }
            float4 main(Payload p) : SV_Target
            {
                return float4(channels(p), 1);
            }
            """
    });
    if (!result.Success) throw new InvalidOperationException(result.ErrorMessage);
    string vertex = System.Text.Encoding.UTF8.GetString(result.VertexBytecode!);
    string pixel = System.Text.Encoding.UTF8.GetString(result.FragmentBytecode!);
    if (!vertex.Contains("@invariant @builtin(position)") || vertex.Contains("precise var ") ||
        pixel.Contains("@invariant") ||
        !ReferenceEquals(result.VertexBytecode,
            RuntimeSlangShaderCompiler.NormalizeWgslVertexPosition(result.VertexBytecode!)))
        throw new InvalidOperationException("Inconsistent WebGPU position qualifiers.");
    const string plain = "struct Data { @interpolate(flat) a : u32, @interpolate(linear, centroid) b : f32, };";
    const string io = "struct In { @interpolate(flat) @location(1) a : u32, @location(2) @interpolate(flat) b : u32, };";
    byte[] probe = System.Text.Encoding.UTF8.GetBytes(plain + io);
    RuntimeSlangShaderCompiler.NormalizeWgslInterpolation(probe);
    string cleaned = System.Text.Encoding.UTF8.GetString(probe);
    if (cleaned[..plain.Length].Contains("@interpolate") || cleaned[plain.Length..] != io)
        throw new InvalidOperationException("Unexpected changes to raster interpolation.");
    const int size = 16;
    using var target = new RenderTexture(size, size, true, [TextureImageFormat.Color4b]);
    using var vertices = Graphics.CreateBuffer(BufferType.VertexBuffer, new float[] { -1, -1, 3, -1, -1, 3 });
    using var vao = new GraphicsVertexArray(new VertexFormat([new Element(VertexSemantic.Position, VertexType.Float, 2)]),
        vertices, null);
    using var shader = new ShaderVariant(new CompiledShaderBytecode(ShaderLanguage.Hlsl, ShaderBytecodeFormat.Wgsl,
        result.VertexBytecode!, result.FragmentBytecode!));
    using var cmd = Graphics.GetCommandBuffer("Flat varying readback");
    cmd.SetRenderTarget(target.frameBuffer);
    cmd.SetViewport(0, 0, size, size);
    cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, default);
    cmd.SetShader(shader);
    cmd.SetRasterState(new RasterizerState { DepthTest = false, DepthWrite = false, CullFace = RasterizerState.PolyFace.None });
    cmd.DrawArrays(vao, Topology.Triangles, 0, 3);
    Graphics.SubmitAndWait(cmd);
    var bytes = Read(gpu, target.InternalTextures[0]);
    for (int i = 0; i < size * size * 4; i += 4)
        if (bytes[i] != 19 || bytes[i+1] != 123 || bytes[i+2] != 251 || bytes[i+3] != 255)
            throw new InvalidOperationException($"Flat varying mismatch at pixel {i / 4}.");
    Console.WriteLine("Flat raster attributes and helper payload passed full-image readback.");
}

static void VerifyMixedAttachments(WebGPUGraphicsDevice gpu)
{
    // Match the camera's normal + motion-vector pair, with distinguishable values
    // in each slot so dropping or swapping the second output fails on readback.
    const int size = 16;
    using var target = new RenderTexture(size, size, true, [TextureImageFormat.Color4b, TextureImageFormat.Short4]);
    using var vertices = Graphics.CreateBuffer(BufferType.VertexBuffer, new float[] { -1, -1, 3, -1, -1, 3 });
    using var vao = new GraphicsVertexArray(new VertexFormat([new Element(VertexSemantic.Position, VertexType.Float, 2)]),
        vertices, null);
    using var paint = new ShaderVariant(new CompiledShaderBytecode(ShaderLanguage.Hlsl, ShaderBytecodeFormat.Wgsl,
        "@vertex fn vs(@location(0) p: vec2f) -> @builtin(position) vec4f { return vec4f(p, 0, 1); }"u8.ToArray(),
        """
        struct Outputs {
            @location(0) normal: vec4f,
            @location(1) velocity: vec4f,
        }
        @fragment fn fs() -> Outputs {
            return Outputs(vec4f(0, 1, 0, 1), vec4f(-0.25, 0.5, 2, 1));
        }
        """u8.ToArray()));
    using var cmd = Graphics.GetCommandBuffer("MRT");
    cmd.SetRenderTarget(target.frameBuffer);
    cmd.SetViewport(0, 0, size, size);
    cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, default);
    cmd.SetShader(paint);
    cmd.SetRasterState(new RasterizerState { DepthTest = false, DepthWrite = false, CullFace = RasterizerState.PolyFace.None });
    cmd.DrawArrays(vao, Topology.Triangles, 0, 3);
    Graphics.SubmitAndWait(cmd);
    var normal = Read(gpu, target.InternalTextures[0]);
    var motion = MemoryMarshal.Cast<byte, Half>(Read(gpu, target.InternalTextures[1]));
    for (int i = 0; i < size * size * 4; i += 4)
    {
        if (normal[i] != 0 || normal[i + 1] != 255 || normal[i + 2] != 0 || normal[i + 3] != 255 ||
            (float)motion[i] != -0.25f || (float)motion[i + 1] != 0.5f || (float)motion[i + 2] != 2f || (float)motion[i + 3] != 1f)
            throw new InvalidOperationException($"Incorrect RGBA8/RGBA16F output at pixel {i / 4}.");
    }
    Console.WriteLine("Both color attachments passed full-image readback.");
    // Exercise the same null result as AssetRef after an idle eviction.
    // Neither overload may expose stale or cleared pixels during the miss.
    using var pending = new Material(Shader.LoadDefault(DefaultShader.Blit));
    pending.RestoreShaderReference(default);
    using var viaTarget = new RenderTexture(size, size, false, [TextureImageFormat.Color4b]);
    using var viaTexture = new RenderTexture(size, size, false, [TextureImageFormat.Color4b]);
    using var chain = Graphics.GetCommandBuffer("Pending image effect");
    chain.Blit(target, viaTarget, pending);
    chain.Blit(target.MainTexture, viaTexture, pending);
    Graphics.SubmitAndWait(chain);
    if (!Read(gpu, viaTarget.MainTexture).AsSpan().SequenceEqual(normal) ||
        !Read(gpu, viaTexture.MainTexture).AsSpan().SequenceEqual(normal))
        throw new InvalidOperationException("An unavailable image effect did not preserve input color.");
    Console.WriteLine("Both blit overloads preserved the source with an unresolved shader.");
}

static float[] VerifyCameraEffects(WebGPUGraphicsDevice gpu)
{
    using var mesh = Mesh.CreateCube(Float3.One);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    using var target = new RenderTexture(128, 128, true, [TextureImageFormat.Color4b]);
    using var scene = new Scene();
    var box = new GameObject("Receiver");
    scene.Add(box);
    var renderer = box.AddComponent<MeshRenderer>();
    renderer.Mesh = mesh;
    renderer.Material = material;
    var sun = new GameObject("Sun");
    scene.Add(sun);
    sun.AddComponent<DirectionalLight>();
    var eye = new GameObject("Camera");
    scene.Add(eye);
    var camera = eye.AddComponent<Camera>();
    eye.Transform.Position = -eye.Transform.Forward * 3;
    camera.ClearFlags = CameraClearFlags.SolidColor;
    camera.Target = target;
    QualitySettings.HeavyImageEffectsEnabled = true;
    StandardAdditionalCameraData.GetOrAdd(camera).RenderPostProcessing = true;
    camera.Effects.Add(new GTAOEffect { UseTemporal = true });
    camera.Effects.Add(new ScreenSpaceReflectionEffect { UseTemporal = true, RayDistance = 48 });
    var probe = new MotionProbe();
    camera.Effects.Add(probe);
    camera.Effects.Add(new TAAEffect());
    scene.Enable();

    // The first frame exercises SSR combine. The second consumes AO and reflection
    // history, including the separate GTAO temporal constant block.
    for (int frame = 0; frame < 2; frame++)
    {
        if (frame == 1) eye.Transform.Position += new Float3(.12f, .06f, .15f);
        RenderStats.BeginFrame();
        Graphics.BeginFrame();
        camera.Render();
        Graphics.EndFrameAndWait();
        RenderStats.EndFrame();
        var stats = RenderStats.Last;
        byte[] pixels = Read(gpu, target.MainTexture);
        var center = pixels.AsSpan((64 * 128 + 64) * 4, 4);
        Console.WriteLine($"Frame {frame} prepasses={stats.PrepassSubmissions} postFx={stats.PostFxSubmissions} center={Convert.ToHexString(center)}");
        if (stats.PrepassSubmissions == 0 || stats.PostFxSubmissions < 2 || center[..3].SequenceEqual(pixels.AsSpan(0, 3)))
            throw new InvalidOperationException("Missing prepass, camera effects or visible receiver.");
    }
    if (probe.Texture is null || probe.Attachments != Math.Min(2, Graphics.MaxFramebufferColorAttachments))
        throw new InvalidOperationException("Motion buffer or expected prepass attachment count missing.");
    var raw = MemoryMarshal.Cast<byte, Half>(Read(gpu, probe.Texture));
    int[] samples = [64 * 128 + 64, 59 * 128 + 60, 67 * 128 + 71];
    var motion = new float[samples.Length * 2];
    for (int i = 0; i < samples.Length; i++)
    {
        motion[i * 2] = (float)raw[samples[i] * 4];
        motion[i * 2 + 1] = (float)raw[samples[i] * 4 + 1];
    }
    Console.WriteLine($"Color slots={probe.Attachments}, motion={string.Join(", ", motion)}");
    return motion;
}

sealed class MotionProbe : ImageEffect
{
    public Texture2D? Texture;
    public int Attachments;
    public override RenderFeatureRequirements Requirements => RenderFeatureRequirements.Depth | RenderFeatureRequirements.MotionVectors;
    public override void OnRenderEffect(RenderContext context)
    {
        Texture = context.MotionVectors;
        Attachments = context.DepthNormals.InternalTextures.Length;
    }
}
