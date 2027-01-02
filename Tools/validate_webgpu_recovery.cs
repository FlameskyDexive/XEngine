#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

// Native wgpu validation can return non-null error handles. An invalid bind
// group must not reach a dispatch, nor an invalid command buffer the queue.
// Run in a separate test process. Every expected error is followed by readback.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

var diagnostics = new List<string>();
Debug.OnLog += (message, _, severity) =>
{
    if (severity is LogSeverity.Error or LogSeverity.Exception)
        diagnostics.Add(message);
};
GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.Initialize(debug: true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    var shader = Shader.LoadDefault(DefaultShader.VirtualGeometryCull);
    if (!shader.GetPass("ExpandPages").TryGetVariant(null, out var kernel) || kernel == null)
        throw new Exception("Missing ExpandPages kernel.");

    using var pages = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 1,1,0,0, 0,0,3,0 });
    using var indices = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 2,0,1 });
    using var wrongUsage = Graphics.CreateBuffer(BufferType.VertexBuffer, new uint[] { 2,0,1 });
    using var output = Graphics.CreateBuffer(BufferType.IndirectBuffer, new uint[3]);

    void Dispatch(GraphicsBuffer input)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetComputeShader(kernel);
        cmd.SetBuffer("_PageIndices", input);
        cmd.SetBuffer("_ExpandedIndices", output);
        cmd.SetBuffer("_PageClusters", pages);
        cmd.DispatchCompute(1, 1, 1);
        Graphics.SubmitAndWait(cmd);
    }

    void Read(uint x, uint y, uint z)
    {
        var bytes = gpu.ReadBuffer(gpu.Buffers[output.Handle], 0, 12);
        var result = MemoryMarshal.Cast<byte, uint>(bytes);
        if (result[0] != x || result[1] != y || result[2] != z)
            throw new Exception("Unexpected output after a rejected command.");
    }

    if (gpu.MaxStorageBindingSize == 0 || gpu.MaxUniformBindingSize == 0)
        throw new Exception("Missing WebGPU binding limits.");
    int initial = gpu.ValidationVersion;
    // Exercise the full-span limit without allocating hundreds of MB on CI.
    var resource = gpu.Buffers[indices.Handle];
    ulong size = resource.Size;
    try
    {
        resource.Size = checked(gpu.MaxStorageBindingSize + 4);
        Dispatch(indices);
    }
    finally { resource.Size = size; }
    if (gpu.ValidationVersion != initial || diagnostics.Count != 1 || !diagnostics[0].Contains("_PageIndices"))
        throw new Exception("An oversized range should be rejected before native validation.");
    Read(0, 0, 0);

    Dispatch(wrongUsage);
    if (gpu.ValidationVersion == initial || diagnostics.Count != 2)
        throw new Exception("Expected one native bind-group diagnostic.");
    Read(0, 0, 0);

    int beforeCopy = gpu.ValidationVersion;
    unsafe
    {
        nint encoder = WebGPUNative.wgpuDeviceCreateCommandEncoder(gpu.NativeDevice, null);
        // Both handles are live. Three bytes deliberately violates copy alignment.
        WebGPUNative.wgpuCommandEncoderCopyBufferToBuffer(
            encoder, resource.Buffer, 0, gpu.Buffers[output.Handle].Buffer, 0, 3);
        if (gpu.SubmitEncoder(ref encoder, wait: true) || encoder != 0 || gpu.ValidationVersion == beforeCopy)
            throw new Exception("Invalid encoder was not rejected and released.");
    }
    Read(0, 0, 0);
    Dispatch(indices);
    Read(2, 0, 1);
    if (diagnostics.Count != 3 || gpu.IsDeviceLost)
        throw new Exception("Device did not recover after native validation.");
    // Provoke the same non-null error handles as a rejected allocation using
    // tiny descriptors. This must not depend on exhausting the physical GPU.
    void RejectAllocation(string kind, Func<nint> create)
    {
        int before = gpu.ValidationVersion, count = diagnostics.Count;
        try
        {
            create();
            throw new Exception($"Unexpectedly accepted invalid {kind}.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains($"rejected {kind} allocation")) { }
        if (gpu.ValidationVersion == before || diagnostics.Count != count + 1 || gpu.IsDeviceLost)
            throw new Exception($"Unexpected diagnostics for invalid {kind}.");
        Dispatch(indices);
        Read(2, 0, 1);
        if (diagnostics.Count != count + 1) throw new Exception($"Cascaded error after {kind} rejection.");
    }
    RejectAllocation("buffer", () => gpu.CreateGpuBuffer(16, WGPUBufferUsage.None, false));
    RejectAllocation("texture", () => gpu.CreateGpuTexture(1, 1, 2,
        TextureImageFormat.Color4b, WGPUTextureFormat.RGBA8Unorm));
    Console.WriteLine("PASS range guard, rejected bind group, encoder, buffer and texture, subsequent dispatch and readback.");
}
finally
{
    Graphics.Dispose();
}

// Inject the same ABI callback as a driver reset on a healthy, isolated
// native device. Do not trigger a system reset or destroy a user's context.
unsafe
{
    using var isolated = new WebGPUGraphicsDevice(new GraphicsDeviceOptions());
    isolated.Initialize(null);
    isolated.BeginFrame();
    nint encoder = WebGPUNative.wgpuDeviceCreateCommandEncoder(isolated.NativeDevice, null);
    if (encoder == 0 || !isolated.SubmitEncoder(ref encoder, false) || encoder != 0 || isolated.PendingCommands != 1)
        throw new Exception("Failed to set up a pending command.");

    var retired = new WebGPUCallbackToken(isolated);
    void* stale = retired.Userdata;
    retired.Dispose();
    var live = GetCallback(isolated);
    LoseDevice(isolated, null, WGPUDeviceLostReason.Destroyed, default, stale, null);
    if (isolated.IsDeviceLost || WebGPUCallbackToken.Resolve(stale) != null)
        throw new Exception("Late callback was delivered to an active device.");
    long submitted = isolated.SubmissionCount;
    int version = isolated.ValidationVersion;
    // v29 reports Destroyed even for DeviceError::Lost from a live driver.
    Task.Run(() => LoseDevice(isolated, null, WGPUDeviceLostReason.Destroyed, default, live.Userdata, null))
        .GetAwaiter().GetResult();
    if (!isolated.IsDeviceLost || isolated.ValidationVersion == version)
        throw new Exception("Destroyed callback on a live device was ignored.");

    void Refused(Action action)
    {
        try { action(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("WebGPU device lost") &&
                                                  ex.Message.Contains("Destroyed")) { return; }
        throw new Exception("Expected a managed device-loss error.");
    }
    Refused(() => isolated.QueueForWrite());
    Refused(() => _ = isolated.NativeQueue);
    Refused(() => isolated.PumpUntil(() => false));
    Refused(isolated.EndFrame);
    Refused(isolated.WaitIdle);
    if (isolated.PendingCommands != 0 || isolated.SubmissionCount != submitted)
        throw new Exception("Stale work was submitted or retained after device loss.");
    isolated.Dispose();
    if (WebGPUCallbackToken.Resolve(live.Userdata) != null)
        throw new Exception("Device callback still registered after shutdown.");
    LoseDevice(isolated, null, WGPUDeviceLostReason.Unknown, default, live.Userdata, null);
    using var replacement = new WebGPUGraphicsDevice(new GraphicsDeviceOptions());
    replacement.Initialize(null);
    LoseDevice(isolated, null, WGPUDeviceLostReason.Destroyed, default, live.Userdata, null);
    replacement.BeginFrame();
    nint next = WebGPUNative.wgpuDeviceCreateCommandEncoder(replacement.NativeDevice, null);
    if (!replacement.SubmitEncoder(ref next, true) || replacement.IsDeviceLost)
        throw new Exception("The replacement device inherited a stale callback.");
    replacement.EndFrame();
    Console.WriteLine("PASS live Destroyed callback, queue abandonment, late callback isolation and new device submission.");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_selfHandle")]
static extern ref WebGPUCallbackToken GetCallback(WebGPUGraphicsDevice device);

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "OnDeviceLost")]
static extern unsafe void LoseDevice(WebGPUGraphicsDevice owner, nint* device, WGPUDeviceLostReason reason,
    WGPUStringView message, void* userdata1, void* userdata2);
