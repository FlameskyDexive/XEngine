// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Backends.WebGPU;

internal sealed unsafe partial class WebGPUCommandTranslator
{
    private const int MaxColorAttachments = 4;
    private nint _depthPointSampler;
    private readonly System.Collections.Generic.Dictionary<(nint, ShaderResourceShape, WGPUTextureUsage), nint> _bindingViews = new();

    internal void ReleaseGpu()
    {
        AbandonEncoder();
        _groupCache?.Clear();
        ReleaseUniformPages();
        ReleaseScratch();
        if (_depthPointSampler != 0)
        {
            WebGPUNative.wgpuSamplerRelease(_depthPointSampler);
            _depthPointSampler = 0;
        }
    }

    private void ResetPendingLoadOps()
    {
        _colorLoadClear = false;
        _depthLoadClear = false;
        _stencilLoadClear = false;
        _colorClear = default;
        _depthClear = 1f;
        _stencilClear = 0;
    }

    private bool HasPendingLoadOps => _colorLoadClear || _depthLoadClear || _stencilLoadClear;

    /// <summary>
    /// Rebinding the same framebuffer must keep pending load-ops. Universal Pipeline does
    /// <c>SetRenderTarget</c> → <c>Clear</c> → <c>SetRenderTarget</c> (same RT) before any draw;
    /// dropping the clear would leave the camera color black and the final blit copies zeros.
    /// Switching targets flushes a clear-only pass first so the previous RT still receives it.
    /// </summary>
    private void BindPendingRenderTarget(GraphicsFrameBuffer? framebuffer)
    {
        bool same = ReferenceEquals(framebuffer, _pendingRenderTarget);
        if (same && _pass == 0)
            return;

        if (!same && _pass == 0 && HasPendingLoadOps)
            BeginPassIfNeeded();

        EndPass();
        if (!same)
        {
            _pendingRenderTarget = framebuffer;
            ResetPendingLoadOps();
        }
    }

    private void RecordClear(ClearFlags flags, float r, float g, float b, float a, float depth, int stencil)
    {
        if (_pass != 0)
            EndPass();

        if ((flags & ClearFlags.Color) != 0)
        {
            _colorLoadClear = true;
            _colorClear = new WGPUColor { r = r, g = g, b = b, a = a };
        }

        if ((flags & ClearFlags.Depth) != 0)
        {
            _depthLoadClear = true;
            _depthClear = depth;
        }

        if ((flags & ClearFlags.Stencil) != 0)
        {
            _stencilLoadClear = true;
            _stencilClear = (uint)stencil;
        }
    }

    private void BeginPassIfNeeded()
    {
        if (_pass != 0)
            return;

        // Match the full color layout used to create the pipeline. In particular
        // the camera prepass can write normals and motion vectors in one draw.
        Span<nint> colorViews = stackalloc nint[MaxColorAttachments];
        int colorCount = ResolveAttachments(
            colorViews,
            out uint width,
            out uint height,
            out nint depthView,
            out WGPUTextureFormat depthFormat);

        nint encoder = GetEncoder();
        WGPURenderPassColorAttachment* colors = stackalloc WGPURenderPassColorAttachment[colorCount];
        for (int i = 0; i < colorCount; i++)
        {
            colors[i] = new WGPURenderPassColorAttachment
            {
                view = colorViews[i],
                depthSlice = WebGPUNative.DepthSliceUndefined,
                loadOp = _colorLoadClear ? WGPULoadOp.Clear : WGPULoadOp.Load,
                storeOp = WGPUStoreOp.Store,
                clearValue = _colorClear,
            };
        }
        WGPURenderPassDepthStencilAttachment depth = default;
        bool hasDepth = depthView != 0;
        if (hasDepth)
        {
            bool stencil = WebGPUFormats.HasStencil(depthFormat);
            depth = new WGPURenderPassDepthStencilAttachment
            {
                view = depthView,
                depthLoadOp = _depthLoadClear ? WGPULoadOp.Clear : WGPULoadOp.Load,
                depthStoreOp = WGPUStoreOp.Store,
                depthClearValue = _depthClear,
                stencilLoadOp = stencil
                    ? (_stencilLoadClear ? WGPULoadOp.Clear : WGPULoadOp.Load)
                    : WGPULoadOp.Undefined,
                stencilStoreOp = stencil ? WGPUStoreOp.Store : WGPUStoreOp.Undefined,
                stencilClearValue = _stencilClear,
                stencilReadOnly = stencil ? 0u : 1u,
            };
        }

        WGPURenderPassDescriptor descriptor = new()
        {
            colorAttachmentCount = (nuint)colorCount,
            colorAttachments = colorCount == 0 ? null : colors,
            depthStencilAttachment = hasDepth ? &depth : null,
        };
        _pass = WebGPUNative.wgpuCommandEncoderBeginRenderPass(encoder, &descriptor);
        if (_pass == 0)
            throw new InvalidOperationException("wgpuCommandEncoderBeginRenderPass returned null.");

        _passWidth = width;
        _passHeight = height;
        if (!_viewportSet)
        {
            _viewportX = 0;
            _viewportY = 0;
            _viewportWidth = width;
            _viewportHeight = height;
        }

        ApplyViewport();
        ApplyScissor();
        ResetPendingLoadOps();
    }

    private void EndPass()
    {
        if (_pass == 0)
            return;
        WebGPUNative.wgpuRenderPassEncoderEnd(_pass);
        WebGPUNative.wgpuRenderPassEncoderRelease(_pass);
        _pass = 0;
    }

    private void ApplyViewport()
    {
        if (_pass == 0)
            return;
        float width = Math.Max(1u, _viewportWidth);
        float height = Math.Max(1u, _viewportHeight);
        WebGPUNative.wgpuRenderPassEncoderSetViewport(
            _pass,
            _viewportX,
            _viewportY,
            width,
            height,
            0f,
            1f);
    }

    private void ApplyScissor()
    {
        if (_pass == 0)
            return;
        uint x;
        uint y;
        uint width;
        uint height;
        if (_scissorSet)
        {
            x = (uint)Math.Max(0, _scissorX);
            y = (uint)Math.Max(0, _scissorY);
            width = Math.Max(1u, _scissorWidth);
            height = Math.Max(1u, _scissorHeight);
        }
        else
        {
            x = 0;
            y = 0;
            width = Math.Max(1u, _passWidth);
            height = Math.Max(1u, _passHeight);
        }

        WebGPUNative.wgpuRenderPassEncoderSetScissorRect(_pass, x, y, width, height);
    }

    private void CreateVertexArray(GraphicsVertexArray vao)
    {
        uint handle = _device.AllocateHandle();
        vao.Handle = handle;
        uint[] vertexBuffers = new uint[vao.VertexBuffers.Length];
        for (int i = 0; i < vertexBuffers.Length; i++)
            vertexBuffers[i] = vao.VertexBuffers[i].Handle;
        _device.VertexArrays[handle] = new WebGPUVertexArrayResource
        {
            VertexBuffer = vertexBuffers[0],
            VertexBuffers = vertexBuffers,
            IndexBuffer = vao.Indices?.Handle ?? 0,
            InstanceBuffer = vao.InstanceBuffer?.Handle ?? 0,
            Format = vao.Format,
            InstanceFormat = vao.InstanceFormat,
        };
    }

    private void CreateFramebuffer(GraphicsFrameBuffer framebuffer)
    {
        GraphicsFrameBuffer.Attachment[] attachments = framebuffer.Attachments;
        if (attachments.Length == 0)
            throw new NotSupportedException("WebGPU framebuffers require at least one attachment.");

        int colorCount = 0;
        int depthCount = 0;
        for (int i = 0; i < attachments.Length; i++)
        {
            GraphicsFrameBuffer.Attachment attachment = attachments[i];
            if (attachment.IsCubeFace)
                throw new NotSupportedException("WebGPU cubemap framebuffer attachments are not supported yet.");
            if (attachment.IsDepth)
                depthCount++;
            else
                colorCount++;
        }

        if (colorCount > MaxColorAttachments || depthCount > 1)
            throw new NotSupportedException("WebGPU framebuffers support up to four color attachments and at most one depth attachment.");

        var colorHandles = new uint[colorCount];
        var colorMips = new int[colorCount];
        var colorViews = new nint[colorCount];
        var colorFormats = new WGPUTextureFormat[colorCount];
        uint depthHandle = 0;
        int depthMip = 0;
        nint depthView = 0;
        WGPUTextureFormat depthFormat = WGPUTextureFormat.Undefined;
        int colorIndex = 0;
        try
        {
            for (int i = 0; i < attachments.Length; i++)
            {
                GraphicsFrameBuffer.Attachment attachment = attachments[i];
                GraphicsTexture texture = attachment.Texture;
                if (texture.Handle == 0 || !_device.Textures.TryGetValue(texture.Handle, out WebGPUTextureResource? resource) || resource.Texture == 0)
                    throw new InvalidOperationException("WebGPU framebuffer attachment is not ready.");
                if (resource.Type != TextureType.Texture2D)
                    throw new NotSupportedException("WebGPU framebuffer attachments must be Texture2D resources.");
                if (attachment.IsDepth != WebGPUFormats.IsDepth(resource.EngineFormat))
                    throw new ArgumentException("WebGPU framebuffer attachment depth flag must match the texture format.");
                if (attachment.MipLevel < 0 || (uint)attachment.MipLevel >= resource.MipLevels)
                    throw new ArgumentOutOfRangeException(nameof(attachment.MipLevel));

                uint expectedWidth = Math.Max(1u, resource.Width >> attachment.MipLevel);
                uint expectedHeight = Math.Max(1u, resource.Height >> attachment.MipLevel);
                if (framebuffer.Width != expectedWidth || framebuffer.Height != expectedHeight)
                    throw new ArgumentException($"WebGPU framebuffer extent must match attachment mip extent {expectedWidth}x{expectedHeight}.");

                nint view = CreateTextureView(
                    resource.Texture,
                    resource.Format,
                    (uint)attachment.MipLevel,
                    WGPUTextureUsage.RenderAttachment);
                if (attachment.IsDepth)
                {
                    depthHandle = texture.Handle;
                    depthMip = attachment.MipLevel;
                    depthView = view;
                    depthFormat = resource.Format;
                }
                else
                {
                    colorHandles[colorIndex] = texture.Handle;
                    colorMips[colorIndex] = attachment.MipLevel;
                    colorViews[colorIndex] = view;
                    colorFormats[colorIndex] = resource.Format;
                    colorIndex++;
                }
            }
        }
        catch
        {
            for (int i = 0; i < colorViews.Length; i++)
            {
                if (colorViews[i] != 0)
                    WebGPUNative.wgpuTextureViewRelease(colorViews[i]);
            }
            if (depthView != 0)
                WebGPUNative.wgpuTextureViewRelease(depthView);
            throw;
        }

        uint handle = _device.AllocateHandle();
        framebuffer.Handle = handle;
        _device.Framebuffers[handle] = new WebGPUFramebufferResource
        {
            ColorHandles = colorHandles,
            ColorMips = colorMips,
            ColorViews = colorViews,
            ColorFormats = colorFormats,
            DepthHandle = depthHandle,
            DepthMip = depthMip,
            DepthView = depthView,
            DepthFormat = depthFormat,
            Width = framebuffer.Width,
            Height = framebuffer.Height,
        };
    }

    private void Draw(
        GraphicsVertexArray? vao,
        Topology topology,
        bool indexed,
        bool index32Bit,
        uint count,
        uint instanceCount,
        uint firstIndex,
        int baseVertex,
        int firstVertex,
        uint firstInstance = 0,
        bool isInstanced = false,
        nint indirectBuffer = 0,
        uint indirectOffset = 0)
    {
        ShaderVariant? shader = _currentShader;
        if (shader?.Bytecode?.Format != ShaderBytecodeFormat.Wgsl)
            return;

        uint vaoHandle = vao?.Handle ?? 0;
        WebGPUVertexArrayResource? vertexArray = null;
        if (vaoHandle != 0)
            _device.VertexArrays.TryGetValue(vaoHandle, out vertexArray);

        if (indexed)
        {
            if (vertexArray == null || vertexArray.IndexBuffer == 0)
                return;
            if (isInstanced && vertexArray.InstanceFormat == null)
                return;
            if (!isInstanced && vertexArray.InstanceFormat != null)
                throw new NotSupportedException("WebGPU DrawIndexed does not consume an instance stream; use DrawIndexedInstanced.");
        }
        else if (vertexArray is { InstanceFormat: not null })
        {
            throw new NotSupportedException("WebGPU DrawArrays does not consume an instance stream; use an instanced draw opcode.");
        }

        BeginPassIfNeeded();
        var key = new GraphicsPipelineKey(shader, vaoHandle, topology, in _currentRaster, index32Bit, vao?.Format, vao?.InstanceFormat);
        nint pipeline = _device.GetOrCreateGraphicsPipeline_NoLock(key, shader, GetCurrentTargetFormats());
        WebGPUShaderLayoutResource layout = _device.GetOrCreateShaderLayout_NoLock(shader);
        EnsurePackedUniforms(shader, layout);
        WebGPUNative.wgpuRenderPassEncoderSetPipeline(_pass, pipeline);
        if (!TryBindGroups(layout))
            return;

        if (vertexArray != null && shader.Bytecode.VertexInputLayout is not { Inputs.Length: 0 })
        {
            int bindingCount = vertexArray.VertexBuffers.Length + (vertexArray.InstanceFormat == null ? 0 : 1);
            if (vertexArray.VertexBuffers.Length == 0 || bindingCount > 8)
            {
                LogMissingVertexStreamOnce("unsupported vertex stream count");
                return;
            }
            for (int i = 0; i < vertexArray.VertexBuffers.Length; i++)
            {
                if (!_device.Buffers.TryGetValue(vertexArray.VertexBuffers[i], out WebGPUBufferResource? vertexBuffer) ||
                    vertexBuffer.Buffer == 0)
                {
                    LogMissingVertexStreamOnce("missing per-vertex stream buffer");
                    return;
                }
                WebGPUNative.wgpuRenderPassEncoderSetVertexBuffer(_pass, (uint)i, vertexBuffer.Buffer, 0, WebGPUNative.WholeSize);
            }
            if (vertexArray.InstanceFormat is { Streams.Length: 1 } instanceFormat &&
                _device.Buffers.TryGetValue(vertexArray.InstanceBuffer, out WebGPUBufferResource? instanceBuffer) &&
                instanceBuffer.Buffer != 0)
            {
                WebGPUNative.wgpuRenderPassEncoderSetVertexBuffer(_pass, (uint)vertexArray.VertexBuffers.Length, instanceBuffer.Buffer, 0, WebGPUNative.WholeSize);
            }
            else if (vertexArray.InstanceFormat != null)
            {
                LogMissingVertexStreamOnce("missing or invalid instance stream buffer");
                return;
            }
        }

        if (indexed)
        {
            if (!_device.Buffers.TryGetValue(vertexArray!.IndexBuffer, out WebGPUBufferResource? indexBuffer) || indexBuffer.Buffer == 0)
                return;
            WebGPUNative.wgpuRenderPassEncoderSetIndexBuffer(
                _pass,
                indexBuffer.Buffer,
                index32Bit ? WGPUIndexFormat.Uint32 : WGPUIndexFormat.Uint16,
                0,
                WebGPUNative.WholeSize);
            if (indirectBuffer != 0)
            {
                WebGPUNative.wgpuRenderPassEncoderDrawIndexedIndirect(_pass, indirectBuffer, indirectOffset);
                return;
            }
            WebGPUNative.wgpuRenderPassEncoderDrawIndexed(
                _pass,
                count,
                Math.Max(1u, instanceCount),
                firstIndex,
                baseVertex,
                firstInstance);
            return;
        }

        WebGPUNative.wgpuRenderPassEncoderDraw(_pass, count, Math.Max(1u, instanceCount), checked((uint)Math.Max(0, firstVertex)), 0);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_missingVertexStreams = new();

    private static void LogMissingVertexStreamOnce(string reason)
    {
        if (s_missingVertexStreams.TryAdd(reason, 0))
            Debug.LogError($"[WebGPU] Draw skipped: {reason}.");
    }

    private bool TryBindGroups(WebGPUShaderLayoutResource layout, nint computePass = 0)
    {
        ShaderDescriptorLayoutPlan plan = layout.Plan;
        for (int groupIndex = 0; groupIndex < plan.BindGroups.Length; groupIndex++)
        {
            ShaderBindGroupPlan group = plan.BindGroups[groupIndex];
            nint bindGroup = CreateBindGroup(layout.BindGroupLayouts[groupIndex], group);
            if (bindGroup == 0)
                return false;
            if (computePass != 0)
                WebGPUNative.wgpuComputePassEncoderSetBindGroup(computePass, (uint)group.Group, bindGroup, 0, null);
            else
                WebGPUNative.wgpuRenderPassEncoderSetBindGroup(_pass, (uint)group.Group, bindGroup, 0, null);
        }
        return true;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_oversizedBindings = new();

    private static nint RejectOversizedBinding(string name, ulong size, ulong limit)
    {
        if (s_oversizedBindings.TryAdd(name, 0))
            Debug.LogError($"[WebGPU] Skipping draw or dispatch: buffer '{name}' needs {size} bytes, device binding limit is {limit}.");
        return 0;
    }

    private nint CreateBindGroup(nint groupLayout, ShaderBindGroupPlan group)
    {
        ShaderDescriptorBinding[] bindings = group.Bindings;
        var cache = _groupCache;
        uint epoch = cache?.Epoch ?? 0;
        bool persistent = cache != null && bindings.Length <= WebGPUBindGroupCache.MaxEntries;
        WGPUBindGroupEntry* entries = stackalloc WGPUBindGroupEntry[Math.Max(1, bindings.Length)];
        for (int i = 0; i < bindings.Length; i++)
        {
            ShaderDescriptorBinding binding = bindings[i];
            string name = binding.Slot.Name;
            var entry = new WGPUBindGroupEntry
            {
                binding = (uint)binding.PhysicalBinding,
                size = WebGPUNative.WholeSize,
            };
            switch (binding.Slot.Kind)
            {
                case ShaderBindingKind.Buffer:
                case ShaderBindingKind.StructuredBuffer:
                case ShaderBindingKind.StorageBuffer:
                    if (binding.Slot.Kind == ShaderBindingKind.Buffer &&
                        _transientUniformBuffers.TryGetValue(name, out PackedUniform packed) && packed.Buffer != 0)
                    {
                        if (packed.Size > _device.MaxUniformBindingSize)
                            return RejectOversizedBinding(name, packed.Size, _device.MaxUniformBindingSize);
                        entry.buffer = packed.Buffer;
                        entry.offset = packed.Offset;
                        entry.size = packed.Size;
                        // Oversized writes and pages past the resident page pool
                        // retire with this submission.
                        persistent &= packed.Retained;
                        break;
                    }

                    if (!_uniformBuffers.TryGetValue(name, out GraphicsBuffer? buffer) ||
                        buffer.Handle == 0 ||
                        !_device.Buffers.TryGetValue(buffer.Handle, out WebGPUBufferResource? bufferResource) ||
                        bufferResource.Buffer == 0)
                    {
                        if (binding.Slot.Kind != ShaderBindingKind.Buffer)
                            throw new InvalidOperationException($"WebGPU storage buffer '{name}' was not bound.");
                        // Degrade instead of terminating the editor over one bad material: bind a
                        // zeroed transient (degenerate constants → invisible output), log once.
                        LogDrawDegradationOnce($"buffer '{name}'");
                        entry.buffer = AllocateZeroedTransientUniform(binding.Slot.ByteSize);
                        persistent = false;
                        break;
                    }

                    ulong limit = binding.Slot.Kind == ShaderBindingKind.Buffer
                        ? _device.MaxUniformBindingSize : _device.MaxStorageBindingSize;
                    if (bufferResource.Size > limit)
                        return RejectOversizedBinding(name, bufferResource.Size, limit);
                    if (persistent) bufferResource.Bindings = cache;
                    entry.buffer = bufferResource.Buffer;
                    break;
                case ShaderBindingKind.Texture:
                case ShaderBindingKind.StorageTexture:
                {
                    WebGPUTextureResource texture = RequireTexture(binding);
                    nint view = CreateBindingView(
                        texture,
                        binding.Slot.ResourceShape,
                        binding.Slot.Kind == ShaderBindingKind.StorageTexture
                            ? WGPUTextureUsage.StorageBinding
                            : WGPUTextureUsage.TextureBinding);
                    persistent &= view == texture.SampledView;
                    if (persistent) texture.Bindings = cache;
                    entry.textureView = view;
                    break;
                }
                case ShaderBindingKind.Sampler:
                {
                    if (WebGPUBindGroupLayouts.NeedsPointSampler(name))
                    {
                        if (_depthPointSampler == 0)
                        {
                            WGPUSamplerDescriptor point = new()
                            {
                                addressModeU = WGPUAddressMode.ClampToEdge,
                                addressModeV = WGPUAddressMode.ClampToEdge,
                                addressModeW = WGPUAddressMode.ClampToEdge,
                                minFilter = WGPUFilterMode.Nearest,
                                magFilter = WGPUFilterMode.Nearest,
                                mipmapFilter = WGPUMipmapFilterMode.Nearest,
                                maxAnisotropy = 1,
                            };
                            _depthPointSampler = WebGPUNative.wgpuDeviceCreateSampler(_device.NativeDevice, &point);
                        }
                        entry.sampler = _depthPointSampler;
                        break;
                    }
                    WebGPUTextureResource texture = RequireTexture(binding);
                    EnsureSampler(texture);
                    if (persistent) texture.Bindings = cache;
                    entry.sampler = texture.Sampler;
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(binding), binding.Slot.Kind, "Unsupported WebGPU bind-group entry kind.");
            }

            entries[i] = entry;
        }

        // A nested upload can change resource lifetimes during resolution.
        // Keep the original submission-scoped ownership in that case.
        int slot = 0;
        uint signature = 0;
        var span = new ReadOnlySpan<WGPUBindGroupEntry>(entries, bindings.Length);
        if (persistent && cache!.Epoch == epoch)
        {
            nint cached = cache.Lookup(groupLayout, span, out slot, out signature);
            if (cached != 0) return cached;
        }
        WGPUBindGroupDescriptor descriptor = new()
        {
            layout = groupLayout,
            entryCount = (nuint)bindings.Length,
            entries = bindings.Length == 0 ? null : entries,
        };
        int before = _device.ValidationVersion;
        nint bindGroup = WebGPUNative.wgpuDeviceCreateBindGroup(_device.NativeDevice, &descriptor);
        if (_device.ValidationVersion != before)
        {
            if (bindGroup != 0)
                WebGPUNative.wgpuBindGroupRelease(bindGroup);
            return 0;
        }
        if (bindGroup == 0)
            throw new InvalidOperationException($"wgpuDeviceCreateBindGroup returned null for @group({group.Group}).");
        if (persistent && cache!.Epoch == epoch)
            cache.Store(slot, signature, groupLayout, span, bindGroup);
        else
            _transientBindGroups.Add(bindGroup);
        return bindGroup;
    }

    // Shader slot strings are stable across submissions. Slicing every sampler name
    // while recording every draw allocates a new string for each textured binding.
    private readonly System.Collections.Generic.Dictionary<(string, int), string> _samplerTextures = new();

    private string PairedTexture(string name, int suffixLength)
    {
        if (!_samplerTextures.TryGetValue((name, suffixLength), out string? texture))
        {
            texture = name[..^suffixLength];
            _samplerTextures.Add((name, suffixLength), texture);
        }
        return texture;
    }

    private WebGPUTextureResource RequireTexture(ShaderDescriptorBinding binding)
    {
        string name = binding.Slot.Name;
        WebGPUTextureResource? resource;
        if (binding.Slot.Kind == ShaderBindingKind.Sampler)
        {
            if (name.EndsWith("Sampler", StringComparison.Ordinal) &&
                TryResolveGpuTexture(PairedTexture(name, 7), out resource, allowFallback: false))
            {
                return resource!;
            }

            if (name.EndsWith("_sampler", StringComparison.OrdinalIgnoreCase) &&
                TryResolveGpuTexture(PairedTexture(name, 8), out resource, allowFallback: false))
            {
                return resource!;
            }

            ShaderBindingLayout? layout = (_computeShader ?? _currentShader)?.Bytecode?.BindingLayout;
            if (layout != null)
            {
                string? textureName = FindTextureNameForSampler(layout.Textures, binding.Slot.Slot);
                if (textureName != null && TryResolveGpuTexture(textureName, out resource, allowFallback: false))
                    return resource!;
            }
        }

        // Lookup of an absent name returns the white texture. Only try the sampler's
        // own name once we have checked its paired texture and sampler settings.
        if (TryResolveGpuTexture(name, out resource))
            return resource!;
        throw new InvalidOperationException($"WebGPU bind group missing texture '{name}'.");
    }

    private bool TryResolveGpuTexture(string name, out WebGPUTextureResource? resource, bool allowFallback = true)
    {
        resource = null;
        if (!TryGetBoundTexture(name, out GraphicsTexture texture, allowFallback) ||
            texture.Handle == 0 ||
            !_device.Textures.TryGetValue(texture.Handle, out resource) ||
            resource.Texture == 0)
        {
            return false;
        }

        return true;
    }

    private nint CreateBindingView(WebGPUTextureResource texture, ShaderResourceShape shape, WGPUTextureUsage usage)
    {
        WGPUTextureViewDimension dimension = shape switch
        {
            ShaderResourceShape.TextureCube or ShaderResourceShape.TextureCubeArray => WGPUTextureViewDimension.Cube,
            ShaderResourceShape.Texture2DArray => WGPUTextureViewDimension.D2Array,
            ShaderResourceShape.Texture3D => WGPUTextureViewDimension.D3,
            _ => texture.Type == TextureType.TextureCubeMap ? WGPUTextureViewDimension.Cube : WGPUTextureViewDimension.D2,
        };
        // Keep the common full-mip sampling view on the resource. Storage
        // bindings and alternate dimensions remain scoped to this encoder.
        bool sampled = usage == WGPUTextureUsage.TextureBinding;
        if (sampled && texture.SampledView != 0 && texture.SampledDimension == dimension)
            return texture.SampledView;
        var key = (texture.Texture, shape, usage);
        if (_bindingViews.TryGetValue(key, out nint existing))
            return existing;
        uint arrayLayers = dimension == WGPUTextureViewDimension.Cube ? 6u : 1u;
        uint mipCount = Math.Max(1u, texture.MipLevels);
        WGPUTextureViewDescriptor descriptor = new()
        {
            format = texture.Format switch
            {
                WGPUTextureFormat.Depth24PlusStencil8 => WGPUTextureFormat.Depth24Plus,
                WGPUTextureFormat.Depth32FloatStencil8 => WGPUTextureFormat.Depth32Float,
                _ => texture.Format,
            },
            dimension = dimension,
            baseMipLevel = 0,
            mipLevelCount = mipCount,
            baseArrayLayer = 0,
            arrayLayerCount = arrayLayers,
            aspect = WebGPUFormats.HasStencil(texture.Format) ? WGPUTextureAspect.DepthOnly : WGPUTextureAspect.All,
            usage = usage,
        };
        nint view = WebGPUNative.wgpuTextureCreateView(texture.Texture, &descriptor);
        if (view == 0)
            throw new InvalidOperationException("wgpuTextureCreateView returned null.");
        if (sampled && texture.SampledView == 0)
        {
            texture.SampledDimension = dimension;
            texture.SampledView = view;
            return view;
        }
        _transientViews.Add(view);
        _bindingViews.Add(key, view);
        return view;
    }

    private WebGPURenderTargetFormats GetCurrentTargetFormats()
    {
        if (_pendingRenderTarget is { Handle: not 0 } &&
            _device.Framebuffers.TryGetValue(_pendingRenderTarget.Handle, out WebGPUFramebufferResource? framebuffer))
        {
            return new WebGPURenderTargetFormats(framebuffer.ColorFormats, framebuffer.DepthFormat);
        }

        if (_device.HasSurface)
            return new WebGPURenderTargetFormats(_device.SurfaceFormat);

        return new WebGPURenderTargetFormats(WGPUTextureFormat.RGBA8Unorm);
    }

    private int ResolveAttachments(
        Span<nint> colorViews,
        out uint width,
        out uint height,
        out nint depthView,
        out WGPUTextureFormat depthFormat)
    {
        if (_pendingRenderTarget != null)
        {
            if (_pendingRenderTarget.Handle == 0)
                CreateFramebuffer(_pendingRenderTarget);
            if (!_device.Framebuffers.TryGetValue(_pendingRenderTarget.Handle, out WebGPUFramebufferResource? framebuffer) ||
                (framebuffer.ColorViews.Length == 0 && framebuffer.DepthView == 0))
            {
                throw new InvalidOperationException("WebGPU render target has no attachments.");
            }

            for (int i = 0; i < framebuffer.ColorViews.Length; i++)
            {
                if (framebuffer.ColorViews[i] == 0)
                    throw new InvalidOperationException($"WebGPU color attachment {i} has no view.");
                colorViews[i] = framebuffer.ColorViews[i];
            }

            width = framebuffer.Width;
            height = framebuffer.Height;
            depthView = framebuffer.DepthView;
            depthFormat = framebuffer.DepthFormat;
            return framebuffer.ColorViews.Length;
        }

        if (_device.HasSurface && _device.CurrentSurfaceTexture != 0)
        {
            width = _device.SurfaceWidth;
            height = _device.SurfaceHeight;
            colorViews[0] = CreateTextureView(
                _device.CurrentSurfaceTexture,
                _device.SurfaceFormat,
                0,
                WGPUTextureUsage.RenderAttachment);
            _transientViews.Add(colorViews[0]);
            depthView = 0;
            depthFormat = WGPUTextureFormat.Undefined;
            return 1;
        }

        EnsureScratch(Math.Max(1u, _viewportWidth), Math.Max(1u, _viewportHeight));
        colorViews[0] = _scratchView;
        width = _scratchWidth;
        height = _scratchHeight;
        depthView = 0;
        depthFormat = WGPUTextureFormat.Undefined;
        return 1;
    }

    private void BlitFramebuffer(
        int srcX,
        int srcY,
        int srcWidth,
        int srcHeight,
        int dstX,
        int dstY,
        int dstWidth,
        int dstHeight,
        ClearFlags mask)
    {
        EndPass();
        if (mask == 0)
            return;
        if (srcWidth != dstWidth || srcHeight != dstHeight)
            throw new NotSupportedException("WebGPU framebuffer blit currently requires matching source and destination extents.");
        if (srcWidth <= 0 || srcHeight <= 0)
            return;
        if (_pendingRenderTarget == null || _pendingReadTarget == null)
            throw new InvalidOperationException("WebGPU framebuffer blit requires draw and read targets.");

        if (_pendingRenderTarget.Handle == 0)
            CreateFramebuffer(_pendingRenderTarget);
        if (_pendingReadTarget.Handle == 0)
            CreateFramebuffer(_pendingReadTarget);
        if (!_device.Framebuffers.TryGetValue(_pendingRenderTarget.Handle, out WebGPUFramebufferResource? destination) ||
            !_device.Framebuffers.TryGetValue(_pendingReadTarget.Handle, out WebGPUFramebufferResource? source))
        {
            throw new InvalidOperationException("WebGPU framebuffer blit targets are not ready.");
        }

        if (mask == ClearFlags.Depth)
        {
            CopyFramebufferAttachment(
                source.DepthHandle,
                source.DepthMip,
                destination.DepthHandle,
                destination.DepthMip,
                srcX, srcY, dstX, dstY, srcWidth, srcHeight,
                depth: true);
            return;
        }

        if (mask != ClearFlags.Color)
            throw new NotSupportedException("WebGPU framebuffer blits currently support color-only or depth-only masks.");
        if (source.ColorHandles.Length == 0 || destination.ColorHandles.Length == 0)
            throw new InvalidOperationException("WebGPU color framebuffer blit requires a color attachment on each target.");

        CopyFramebufferAttachment(
            source.ColorHandles[0],
            source.ColorMips[0],
            destination.ColorHandles[0],
            destination.ColorMips[0],
            srcX, srcY, dstX, dstY, srcWidth, srcHeight,
            depth: false);
    }

    private void CopyFramebufferAttachment(
        uint sourceHandle,
        int sourceMip,
        uint destinationHandle,
        int destinationMip,
        int srcX,
        int srcY,
        int dstX,
        int dstY,
        int width,
        int height,
        bool depth)
    {
        if (sourceHandle == 0 || destinationHandle == 0)
            throw new InvalidOperationException($"WebGPU framebuffer blit is missing a {(depth ? "depth" : "color")} attachment.");
        if (sourceHandle == destinationHandle && sourceMip == destinationMip)
            throw new InvalidOperationException("WebGPU framebuffer blit source and destination subresources must differ.");
        if (!_device.Textures.TryGetValue(sourceHandle, out WebGPUTextureResource? source) || source.Texture == 0 ||
            !_device.Textures.TryGetValue(destinationHandle, out WebGPUTextureResource? destination) || destination.Texture == 0)
        {
            throw new InvalidOperationException("WebGPU framebuffer blit attachment is not ready.");
        }

        nint encoder = GetEncoder();
        WGPUTexelCopyTextureInfo src = new()
        {
            texture = source.Texture,
            mipLevel = (uint)Math.Max(0, sourceMip),
            origin = new WGPUOrigin3D { x = (uint)Math.Max(0, srcX), y = (uint)Math.Max(0, srcY) },
            // WebGPU depth/stencil texture-to-texture copies require both aspects.
            aspect = WGPUTextureAspect.All,
        };
        WGPUTexelCopyTextureInfo dst = new()
        {
            texture = destination.Texture,
            mipLevel = (uint)Math.Max(0, destinationMip),
            origin = new WGPUOrigin3D { x = (uint)Math.Max(0, dstX), y = (uint)Math.Max(0, dstY) },
            aspect = WGPUTextureAspect.All,
        };
        WGPUExtent3D extent = new()
        {
            width = (uint)width,
            height = (uint)height,
            depthOrArrayLayers = 1,
        };
        WebGPUNative.wgpuCommandEncoderCopyTextureToTexture(encoder, &src, &dst, &extent);
    }

    private void EnsureScratch(uint width, uint height)
    {
        width = Math.Max(1u, width);
        height = Math.Max(1u, height);
        if (_scratchColor != 0 && _scratchWidth == width && _scratchHeight == height)
            return;

        ReleaseScratch();
        _scratchWidth = width;
        _scratchHeight = height;
        _scratchColor = _device.CreateGpuTexture(width, height, 1, TextureImageFormat.Color4b, WGPUTextureFormat.RGBA8Unorm);
        _scratchView = CreateTextureView(_scratchColor, WGPUTextureFormat.RGBA8Unorm, 0, WGPUTextureUsage.RenderAttachment);
    }

    private void ReleaseScratch()
    {
        if (_scratchView != 0)
        {
            WebGPUNative.wgpuTextureViewRelease(_scratchView);
            _scratchView = 0;
        }

        if (_scratchColor != 0)
        {
            WebGPUNative.wgpuTextureRelease(_scratchColor);
            _scratchColor = 0;
        }
    }

    private void ReleaseTransients()
    {
        for (int i = 0; i < _transientBindGroups.Count; i++)
        {
            if (_transientBindGroups[i] != 0)
                WebGPUNative.wgpuBindGroupRelease(_transientBindGroups[i]);
        }

        _transientBindGroups.Clear();
        for (int i = 0; i < _transientViews.Count; i++)
        {
            if (_transientViews[i] != 0)
                WebGPUNative.wgpuTextureViewRelease(_transientViews[i]);
        }

        _transientViews.Clear();
        _bindingViews.Clear();
        ReleaseTransientUniforms();
    }

    private static nint CreateTextureView(nint texture, WGPUTextureFormat format, uint mip, WGPUTextureUsage usage)
    {
        WGPUTextureViewDescriptor descriptor = new()
        {
            format = format,
            dimension = WGPUTextureViewDimension.D2,
            baseMipLevel = mip,
            mipLevelCount = 1,
            baseArrayLayer = 0,
            arrayLayerCount = 1,
            aspect = WGPUTextureAspect.All,
            usage = usage,
        };
        nint view = WebGPUNative.wgpuTextureCreateView(texture, &descriptor);
        if (view == 0)
            throw new InvalidOperationException("wgpuTextureCreateView returned null.");
        return view;
    }
}
