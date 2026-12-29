using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using Xunit;

namespace XEngine.Runtime.Test;

public sealed class GraphicsDisposalSafetyTests
{
    private sealed class ThrowingAfterShutdownDevice : IGraphicsDevice
    {
        public bool Initialized { get; set; } = true;
        public bool DeviceLost { get; set; }
        public bool ThrowOnExecute { get; set; }
        public int ExecuteCount { get; private set; }

        public GraphicsBackend Backend => GraphicsBackend.Null;
        public GraphicsDeviceCapabilities Capabilities { get; } = new();
        public bool IsInitialized => Initialized;
        public bool IsDeviceLost => DeviceLost;

        public void Initialize(IWindowSurface? surface) => Initialized = true;
        public void Shutdown() => Initialized = false;
        public void BeginFrame() { }
        public void EndFrame() { }
        public void Resize(int width, int height) { }
        public void Execute(CommandBuffer commandBuffer, bool wait)
        {
            ExecuteCount++;
            try
            {
                if (!Initialized || ThrowOnExecute)
                    throw new InvalidOperationException("Device has already been shut down.");
            }
            finally
            {
                CommandBufferPool.Return(commandBuffer);
            }
        }
        public void WaitIdle() { }
        public ulong GetFenceValue() => 0;
        public void WaitFence(ulong fenceValue) { }
        public void Dispose() => Shutdown();
    }

    private sealed class ActionDisposable(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [Fact]
    public void GraphicsBuffer_DisposeAfterOwnerShutdown_DoesNotThrowOrSubmit()
    {
        var device = new ThrowingAfterShutdownDevice();
        var buffer = new GraphicsBuffer(BufferType.VertexBuffer, 64, 16, device);
        buffer.Handle = 42;

        // Simulate Graphics.Dispose() shutting down the owner device and nulling Graphics.Device
        // before a finalized Mesh disposes its vertex/index buffers.
        device.Shutdown();
        Assert.False(device.IsInitialized);

        buffer.Dispose();
        Assert.True(buffer.IsDisposed);
        Assert.Equal(0, device.ExecuteCount);
    }

    [Fact]
    public void GraphicsBuffer_DisposeDuringConcurrentShutdownRace_SwallowsDeviceShutdownException()
    {
        var device = new ThrowingAfterShutdownDevice { Initialized = true, ThrowOnExecute = true };
        var buffer = new GraphicsBuffer(BufferType.VertexBuffer, 64, 16, device);
        buffer.Handle = 77;

        buffer.Dispose();
        Assert.True(buffer.IsDisposed);
        Assert.Equal(1, device.ExecuteCount);
    }

    [Fact]
    public void GraphicsAccelerationStructure_AndRayTracingPipeline_DisposeAfterShutdown_DoNotThrow()
    {
        var device = new ThrowingAfterShutdownDevice();
        var accel = new GraphicsAccelerationStructure(
            AccelerationStructureLevel.BottomLevel,
            AccelerationStructureBuildFlags.PreferFastTrace,
            submitCreate: false,
            ownerDevice: device);
        accel.Handle = 9;

        var rtDesc = new RayTracingPipelineDesc
        {
            Name = "rt_test",
            Format = ShaderBytecodeFormat.SpirV,
            LibraryBytecode = Array.Empty<byte>(),
            BindingLayout = new ShaderBindingLayout(),
            RayGenEntryPoint = "raygen",
            MissEntryPoints = Array.Empty<string>(),
            HitGroups = Array.Empty<RayTracingHitGroupDesc>(),
        };
        var pipeline = new GraphicsRayTracingPipeline(rtDesc, device);
        pipeline.Handle = 11;

        device.Shutdown();

        accel.Dispose();
        pipeline.Dispose();

        Assert.True(accel.IsDisposed);
        Assert.True(pipeline.IsDisposed);
        Assert.Equal(0, device.ExecuteCount);
    }

    [Fact]
    public void FlushDeferredDisposes_HandlesReentrancyAndIsolatesFailures()
    {
        var executed = new List<string>();
        XEngine.Runtime.Graphics.DeferDispose(new ActionDisposable(() =>
        {
            executed.Add("first");
            // Nested DeferDispose during drain must not deadlock and must run on the next flush.
            XEngine.Runtime.Graphics.DeferDispose(new ActionDisposable(() => executed.Add("nested")));
        }));
        XEngine.Runtime.Graphics.DeferDispose(new ActionDisposable(() =>
        {
            executed.Add("throwing");
            throw new InvalidOperationException("simulated resource teardown fault");
        }));
        XEngine.Runtime.Graphics.DeferDispose(new ActionDisposable(() => executed.Add("after-throw")));

        XEngine.Runtime.Graphics.FlushDeferredDisposes();
        Assert.Equal(["first", "throwing", "after-throw"], executed);

        XEngine.Runtime.Graphics.FlushDeferredDisposes();
        Assert.Equal(["first", "throwing", "after-throw", "nested"], executed);
    }

    [Fact]
    public void VulkanPipelineCacheHeaderValidation_AcceptsValidAndRejectsCorruptOrMismatchedBlobs()
    {
        byte[] uuid = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        const uint vendorAmd = 0x1002;
        const uint deviceRx6500Xt = 0x743F;

        byte[] valid = new byte[64];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(valid.AsSpan(0, 4), 32u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(valid.AsSpan(4, 4), 1u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(valid.AsSpan(8, 4), vendorAmd);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(valid.AsSpan(12, 4), deviceRx6500Xt);
        uuid.CopyTo(valid.AsSpan(16, 16));

        Assert.True(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            valid, vendorAmd, deviceRx6500Xt, uuid));

        // Truncated blob
        Assert.False(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            valid.AsSpan(0, 16), vendorAmd, deviceRx6500Xt, uuid));

        // Wrong header version
        byte[] badVersion = (byte[])valid.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badVersion.AsSpan(4, 4), 2u);
        Assert.False(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            badVersion, vendorAmd, deviceRx6500Xt, uuid));

        // Header size exceeds blob length (truncated file)
        byte[] badSize = (byte[])valid.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badSize.AsSpan(0, 4), 128u);
        Assert.False(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            badSize, vendorAmd, deviceRx6500Xt, uuid));

        // Mismatched vendor / device / driver UUID (e.g. after AMD driver upgrade)
        Assert.False(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            valid, 0x10DE, deviceRx6500Xt, uuid));
        byte[] otherUuid = (byte[])uuid.Clone();
        otherUuid[15] ^= 0xFF;
        Assert.False(XEngine.Runtime.Backends.Vulkan.VulkanGraphicsDevice.IsCompatiblePipelineCacheBlob(
            valid, vendorAmd, deviceRx6500Xt, otherUuid));
    }
}
