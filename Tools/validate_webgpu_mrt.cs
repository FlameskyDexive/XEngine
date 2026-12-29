#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_webgpu_mrt.cs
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
Graphics.Initialize(debug: true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    VerifyMixedAttachments(gpu);
    VerifyCameraEffects(gpu);
    if (errors != 0) throw new InvalidOperationException($"WebGPU reported {errors} errors.");
    Console.WriteLine("PASS WebGPU MRT, GTAO and SSR history.");
}
finally
{
    RenderTexture.DisposeTemporaryPool();
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}

static byte[] Read(WebGPUGraphicsDevice gpu, Texture2D texture)
    => gpu.ReadTexture2D(gpu.Textures[texture.Handle.Handle], 0);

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
}

static void VerifyCameraEffects(WebGPUGraphicsDevice gpu)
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
    scene.Enable();

    // The first frame exercises SSR combine. The second consumes AO and reflection
    // history, including the separate GTAO temporal constant block.
    for (int frame = 0; frame < 2; frame++)
    {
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
}
