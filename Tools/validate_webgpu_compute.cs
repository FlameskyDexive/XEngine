#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// From the engine root run dotnet run --file Tools/validate_webgpu_compute.cs.
// Requires a GPU and wgpu-native. Pixel and counter checks deliberately fail on a no-op backend.
using System.Runtime.InteropServices;
using XEngine.Vector;
using XEngine.Runtime.Rendering;
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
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
    VerifyCulling(gpu);
    VerifyGi(gpu);
    VerifyScene(gpu);
    if (errors != 0 || gpu.ComputePipelineCount != 5)
        throw new Exception($"Validation errors={errors}, cached compute pipelines={gpu.ComputePipelineCount}.");
    Console.WriteLine("PASS: five WebGPU pipelines, direct + indirect dispatch, readback, indexed indirect drawing and GI.");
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
    using var counters = Graphics.CreateBuffer(BufferType.StructuredBuffer,new uint[3]);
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
