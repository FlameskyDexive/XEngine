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
}
