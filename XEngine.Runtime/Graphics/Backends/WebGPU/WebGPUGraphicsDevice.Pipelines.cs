// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text;

using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Backends.WebGPU;

public sealed unsafe partial class WebGPUGraphicsDevice
{
    private readonly System.Collections.Generic.Dictionary<int, nint> _computePipelines = new();
    internal int ComputePipelineCount => _computePipelines.Count;

    internal nint GetOrCreateComputePipeline_NoLock(ShaderVariant variant, WebGPUShaderLayoutResource layout)
    {
        if (_computePipelines.TryGetValue(variant.Id, out nint cached))
            return cached;
        if (variant.Bytecode is not { Format: ShaderBytecodeFormat.Wgsl, HasCompute: true } bytecode)
            throw new InvalidOperationException("WebGPU compute dispatch requires WGSL compute bytecode.");

        string entry = WebGPUFormats.FindWgslEntryPoint(Encoding.UTF8.GetString(bytecode.ComputeBytecode), "compute");
        byte[] utf8 = Encoding.UTF8.GetBytes(entry);
        nint module = CreateWgslModule_NoLock(bytecode.ComputeBytecode);
        try
        {
            fixed (byte* ptr = utf8)
            {
                WGPUComputePipelineDescriptor descriptor = new()
                {
                    layout = layout.PipelineLayout,
                    compute = new WGPUComputeState
                    {
                        module = module,
                        entryPoint = new WGPUStringView { data = ptr, length = (nuint)utf8.Length },
                    },
                };
                nint pipeline = WebGPUNative.wgpuDeviceCreateComputePipeline(_device, &descriptor);
                if (pipeline == 0)
                    throw new InvalidOperationException($"WebGPU compute pipeline creation failed for '{entry}'.");
                _computePipelines.Add(variant.Id, pipeline);
                return pipeline;
            }
        }
        finally
        {
            WebGPUNative.wgpuShaderModuleRelease(module);
        }
    }

    public int PipelineCacheHitCount => _pipelineCacheHitCount;
    public int PipelineCreateCount => _pipelineCreateCount;

    internal nint GetOrCreateGraphicsPipeline(
        GraphicsPipelineKey key,
        ShaderVariant variant)
        => GetOrCreateGraphicsPipeline(key, variant, WGPUTextureFormat.RGBA8Unorm);

    internal nint GetOrCreateGraphicsPipeline(
        GraphicsPipelineKey key,
        ShaderVariant variant,
        WGPUTextureFormat colorFormat)
        => GetOrCreateGraphicsPipeline(key, variant, new WebGPURenderTargetFormats(colorFormat));

    internal nint GetOrCreateGraphicsPipeline(
        GraphicsPipelineKey key,
        ShaderVariant variant,
        WebGPURenderTargetFormats targetFormats)
    {
        ArgumentNullException.ThrowIfNull(variant);
        lock (_gate)
        {
            EnsureReady_NoLock();
            return GetOrCreateGraphicsPipeline_NoLock(key, variant, targetFormats);
        }
    }

    internal nint GetOrCreateGraphicsPipeline_NoLock(
        GraphicsPipelineKey key,
        ShaderVariant variant,
        WebGPURenderTargetFormats targetFormats)
    {
        var cacheKey = new WebGPUGraphicsPipelineKey(key, targetFormats);
        if (_graphicsPipelines.TryGetValue(cacheKey, out nint cached))
        {
            _pipelineCacheHitCount++;
            if (_pipelineCacheHitCount == 1)
                Debug.Log("[WebGPU] pipeline-cache first in-process hit");
            return cached;
        }

        nint pipeline = CreateGraphicsPipeline_NoLock(key, variant, targetFormats);
        _graphicsPipelines.Add(cacheKey, pipeline);
        _pipelineCreateCount++;
        return pipeline;
    }

    private nint CreateGraphicsPipeline_NoLock(
        GraphicsPipelineKey key,
        ShaderVariant variant,
        WebGPURenderTargetFormats targetFormats)
    {
        RasterizerState raster = key.RasterState;
        if ((raster.DepthTest || raster.DepthWrite) && targetFormats.DepthFormat == WGPUTextureFormat.Undefined)
        {
            raster.DepthTest = false;
            raster.DepthWrite = false;
        }
        if (raster.StencilEnabled && !WebGPUFormats.HasStencil(targetFormats.DepthFormat))
            raster.StencilEnabled = false;

        WebGPUShaderModuleResource modules = GetOrCreateShaderModules_NoLock(variant);
        WebGPUShaderLayoutResource layout = GetOrCreateShaderLayout_NoLock(variant);
        WebGPUVertexArrayResource? vertexArray = null;
        if (key.VertexArrayHandle != 0 && !VertexArrays.TryGetValue(key.VertexArrayHandle, out vertexArray))
            throw new InvalidOperationException($"WebGPU PSO references unknown vertex array {key.VertexArrayHandle}.");

        byte[] vertexNameBytes = Encoding.UTF8.GetBytes(modules.VertexEntryPoint);
        byte[] fragmentNameBytes = Encoding.UTF8.GetBytes(modules.FragmentEntryPoint);
        WGPUBlendState blend = CreateBlendState(in raster);
        WGPUDepthStencilState depthStencilState = default;
        bool hasDepth = targetFormats.DepthFormat != WGPUTextureFormat.Undefined;
        if (hasDepth)
            depthStencilState = CreateDepthStencilState(in raster, targetFormats.DepthFormat);

        int attributeCapacity = vertexArray == null
            ? 1
            : vertexArray.Format.Elements.Length + (vertexArray.InstanceFormat?.Elements.Length ?? 0);
        int bufferCapacity = vertexArray == null
            ? 1
            : vertexArray.Format.Streams.Length + (vertexArray.InstanceFormat == null ? 0 : 1);
        if (attributeCapacity > 32)
            throw new NotSupportedException("WebGPU vertex layouts support at most 32 attributes in this backend.");
        if (bufferCapacity > 8)
            throw new NotSupportedException("WebGPU vertex layouts support at most eight vertex-buffer bindings.");
        WGPUVertexAttribute* attributes = stackalloc WGPUVertexAttribute[attributeCapacity];
        WGPUVertexBufferLayout* buffers = stackalloc WGPUVertexBufferLayout[bufferCapacity];
        int bufferCount = FillVertexLayouts(vertexArray, modules.VertexInputs, attributes, buffers);

        fixed (byte* vertexName = vertexNameBytes)
        fixed (byte* fragmentName = fragmentNameBytes)
        {
            WGPUColorTargetState* targets = stackalloc WGPUColorTargetState[Math.Max(1, targetFormats.ColorCount)];
            for (int i = 0; i < targetFormats.ColorCount; i++)
            {
                targets[i] = new WGPUColorTargetState
                {
                    format = targetFormats[i],
                    blend = raster.DoBlend ? &blend : null,
                    writeMask = (WGPUColorWriteMask)raster.ColorMask,
                };
            }

            WGPUFragmentState fragment = new()
            {
                module = modules.FragmentModule,
                entryPoint = new WGPUStringView
                {
                    data = fragmentName,
                    length = (nuint)fragmentNameBytes.Length,
                },
                targetCount = (nuint)targetFormats.ColorCount,
                targets = targetFormats.ColorCount == 0 ? null : targets,
            };

            WGPURenderPipelineDescriptor descriptor = new()
            {
                layout = layout.PipelineLayout,
                vertex = new WGPUVertexState
                {
                    module = modules.VertexModule,
                    entryPoint = new WGPUStringView
                    {
                        data = vertexName,
                        length = (nuint)vertexNameBytes.Length,
                    },
                    bufferCount = (nuint)bufferCount,
                    buffers = bufferCount == 0 ? null : buffers,
                },
                primitive = new WGPUPrimitiveState
                {
                    topology = WebGPUFormats.ToTopology(key.Topology),
                    stripIndexFormat = WebGPUFormats.IsStripTopology(key.Topology)
                        ? (key.Index32Bit ? WGPUIndexFormat.Uint32 : WGPUIndexFormat.Uint16)
                        : WGPUIndexFormat.Undefined,
                    frontFace = WebGPUFormats.ToFrontFace(raster.Winding),
                    cullMode = WebGPUFormats.ToCullMode(raster.CullFace),
                },
                depthStencil = hasDepth ? (void*)&depthStencilState : null,
                multisample = new WGPUMultisampleState { count = 1, mask = 0xFFFFFFFFu },
                fragment = &fragment,
            };

            nint pipeline = WebGPUNative.wgpuDeviceCreateRenderPipeline(_device, &descriptor);
            if (pipeline == 0)
                throw new InvalidOperationException("wgpuDeviceCreateRenderPipeline returned null.");
            return pipeline;
        }
    }

    // Slang returns dense declaration ordinals from BindingIndex but its WGSL emitter
    // honors explicit TEXCOORD indices. In particular, the instance stream uses 8..13
    // even if declared before POSITION. Preserve hand-written WGSL and explicit layouts.
    internal static ShaderVertexInputLayout? ResolveVertexInputs(string wgsl, ShaderVertexInputLayout? layout)
    {
        if (layout == null || layout.Inputs.Length == 0) return layout;
        int start = wgsl.IndexOf("struct vertexInput_", StringComparison.Ordinal);
        if (start < 0) return layout;
        int end = wgsl.IndexOf('}', start);
        if (end < 0) return layout;
        var fields = wgsl.AsSpan(start, end - start);
        ShaderVertexInputSlot[]? adjusted = null;
        const string tag = "@location(";
        for (int i = 0; i < layout.Inputs.Length; i++)
        {
            int marker = fields.IndexOf(tag, StringComparison.Ordinal);
            if (marker < 0 || layout.Inputs[i].Location != i) return layout;
            fields = fields[(marker + tag.Length)..];
            int stop = fields.IndexOf(')');
            if (stop < 0 || !uint.TryParse(fields[..stop], out uint location)) return layout;
            if (location != i)
            {
                adjusted ??= (ShaderVertexInputSlot[])layout.Inputs.Clone();
                adjusted[i] = layout.Inputs[i] with { Location = location };
            }
            fields = fields[(stop + 1)..];
        }
        if (adjusted == null || fields.Contains(tag, StringComparison.Ordinal)) return layout;
        return new ShaderVertexInputLayout { Inputs = adjusted };
    }

    private static int FillVertexLayouts(
        WebGPUVertexArrayResource? vertexArray,
        ShaderVertexInputLayout? shaderInputs,
        WGPUVertexAttribute* attributes,
        WGPUVertexBufferLayout* buffers)
    {
        // An empty reflected layout means the shader only uses built-ins
        // (e.g. vertex_index) and storage buffers. A dummy per-vertex stream,
        // even with no attributes, limits the legal Draw vertex count.
        // A null layout still means reflection is unavailable.
        if (vertexArray == null || shaderInputs is { Inputs.Length: 0 })
            return 0;

        VertexFormat format = vertexArray.Format;
        VertexFormat.VertexStream[] streams = format.Streams;
        int attributeCount = 0;
        for (int i = 0; i < streams.Length; i++)
        {
            VertexFormat.VertexStream stream = streams[i];
            int streamAttributeCount = FillVertexAttributes(
                format,
                stream.SourceStream,
                shaderInputs,
                attributes + attributeCount);
            buffers[stream.BindingIndex] = new WGPUVertexBufferLayout
            {
                stepMode = WGPUVertexStepMode.Vertex,
                arrayStride = (ulong)stream.Stride,
                attributeCount = (nuint)streamAttributeCount,
                attributes = attributes + attributeCount,
            };
            attributeCount += streamAttributeCount;
        }
        int bufferCount = streams.Length;
        if (vertexArray.InstanceFormat != null)
        {
            if (vertexArray.InstanceFormat.Streams.Length != 1)
                throw new NotSupportedException("WebGPU instance input currently supports one vertex-buffer stream.");
            int instanceCount = FillVertexAttributes(
                vertexArray.InstanceFormat,
                vertexArray.InstanceFormat.Streams[0].SourceStream,
                shaderInputs,
                attributes + attributeCount);
            buffers[bufferCount] = new WGPUVertexBufferLayout
            {
                stepMode = WGPUVertexStepMode.Instance,
                arrayStride = (ulong)vertexArray.InstanceFormat.GetStreamStride(vertexArray.InstanceFormat.Streams[0].SourceStream),
                attributeCount = (nuint)instanceCount,
                attributes = attributes + attributeCount,
            };
            bufferCount++;
        }

        return bufferCount;
    }

    private static int FillVertexAttributes(
        VertexFormat format,
        byte sourceStream,
        ShaderVertexInputLayout? shaderInputs,
        WGPUVertexAttribute* attributes)
    {
        VertexFormat.Element[] elements = format.Elements;
        int destination = 0;
        for (int i = 0; i < elements.Length; i++)
        {
            VertexFormat.Element element = elements[i];
            if (element.Stream != sourceStream) continue;
            // Reflected WGSL locations are dense. A shadow pass may omit normals or UVs,
            // leaving their semantic numbers occupied by instance transform columns.
            uint location = element.Semantic;
            if (shaderInputs != null && !shaderInputs.TryGetLocation(element.Semantic, out location))
                continue;
            attributes[destination++] = new WGPUVertexAttribute
            {
                format = WebGPUFormats.ToVertexFormat(element.Type, element.Count, element.Normalized),
                offset = (ulong)(ushort)element.Offset,
                shaderLocation = location,
            };
        }

        return destination;
    }

    internal WebGPUShaderLayoutResource GetOrCreateShaderLayout(ShaderVariant variant)
    {
        lock (_gate)
        {
            EnsureReady_NoLock();
            return GetOrCreateShaderLayout_NoLock(variant);
        }
    }

    private WebGPUShaderModuleResource GetOrCreateShaderModules_NoLock(ShaderVariant variant)
    {
        if (_shaderModules.TryGetValue(variant.Id, out WebGPUShaderModuleResource? cached))
            return cached;

        CompiledShaderBytecode bytecode = variant.Bytecode
            ?? throw new InvalidOperationException("WebGPU PSO creation requires WGSL bytecode.");
        if (bytecode.Format != ShaderBytecodeFormat.Wgsl)
            throw new InvalidOperationException($"WebGPU PSO creation requires WGSL, got {bytecode.Format}.");

        string vertexWgsl = Encoding.UTF8.GetString(bytecode.VertexBytecode);
        string fragmentWgsl = Encoding.UTF8.GetString(bytecode.FragmentBytecode);
        var resource = new WebGPUShaderModuleResource
        {
            VertexModule = CreateWgslModule_NoLock(bytecode.VertexBytecode),
            VertexInputs = ResolveVertexInputs(vertexWgsl, bytecode.VertexInputLayout),
            FragmentModule = CreateWgslModule_NoLock(bytecode.FragmentBytecode),
            VertexEntryPoint = WebGPUFormats.FindWgslEntryPoint(vertexWgsl, "vertex"),
            FragmentEntryPoint = WebGPUFormats.FindWgslEntryPoint(fragmentWgsl, "fragment"),
        };
        _shaderModules.Add(variant.Id, resource);
        return resource;
    }

    private nint CreateWgslModule_NoLock(byte[] wgsl)
    {
        fixed (byte* ptr = wgsl)
        {
            WGPUShaderSourceWGSL source = new()
            {
                chain = new WGPUChainedStruct { sType = WGPUSType.ShaderSourceWGSL },
                code = new WGPUStringView { data = ptr, length = (nuint)wgsl.Length },
            };
            WGPUShaderModuleDescriptor descriptor = new()
            {
                nextInChain = (WGPUChainedStruct*)&source,
            };
            nint module = WebGPUNative.wgpuDeviceCreateShaderModule(_device, &descriptor);
            if (module == 0)
                throw new InvalidOperationException("wgpuDeviceCreateShaderModule returned null.");
            return module;
        }
    }

    internal WebGPUShaderLayoutResource GetOrCreateShaderLayout_NoLock(ShaderVariant variant)
    {
        if (_shaderLayouts.TryGetValue(variant.Id, out WebGPUShaderLayoutResource? cached))
            return cached;

        ShaderBindingLayout bindingLayout = variant.Bytecode?.BindingLayout ?? new ShaderBindingLayout();
        ShaderDescriptorLayoutPlan plan = ShaderDescriptorLayoutPlan.Create(bindingLayout);
        nint[] bindGroupLayouts = WebGPUBindGroupLayouts.CreateNativeLayouts(_device, plan);
        nint pipelineLayout;
        fixed (nint* layouts = bindGroupLayouts)
        {
            WGPUPipelineLayoutDescriptor descriptor = new()
            {
                bindGroupLayoutCount = (nuint)bindGroupLayouts.Length,
                bindGroupLayouts = bindGroupLayouts.Length == 0 ? null : layouts,
            };
            pipelineLayout = WebGPUNative.wgpuDeviceCreatePipelineLayout(_device, &descriptor);
        }

        if (pipelineLayout == 0)
        {
            WebGPUBindGroupLayouts.Release(bindGroupLayouts);
            throw new InvalidOperationException("wgpuDeviceCreatePipelineLayout returned null.");
        }

        var resource = new WebGPUShaderLayoutResource(bindingLayout.Buffers)
        {
            BindGroupLayouts = bindGroupLayouts,
            PipelineLayout = pipelineLayout,
            Plan = plan,
            Samplers = WebGPUSamplerSource.Build(bindingLayout.Textures, plan.BindGroups),
        };
        _shaderLayouts.Add(variant.Id, resource);
        return resource;
    }

    private static WGPUBlendState CreateBlendState(in RasterizerState raster)
    {
        WGPUBlendComponent color = new()
        {
            operation = WebGPUFormats.ToBlendOp(raster.Blend),
            srcFactor = WebGPUFormats.ToBlendFactor(raster.BlendSrc),
            dstFactor = WebGPUFormats.ToBlendFactor(raster.BlendDst),
        };
        // Separate alpha blend factors (falls back to AlphaBlendFactor(BlendSrc/Dst) when unset).
        WGPUBlendComponent alpha = new()
        {
            operation = WebGPUFormats.ToBlendOp(raster.BlendAlpha),
            srcFactor = WebGPUFormats.ToBlendFactor(raster.BlendSrcAlpha),
            dstFactor = WebGPUFormats.ToBlendFactor(raster.BlendDstAlpha),
        };
        return new WGPUBlendState { color = color, alpha = alpha };
    }

    private static WGPUDepthStencilState CreateDepthStencilState(in RasterizerState raster, WGPUTextureFormat format)
    {
        WGPUStencilFaceState stencil = new()
        {
            compare = raster.StencilEnabled
                ? WebGPUFormats.ToCompare(raster.StencilFunc)
                : WGPUCompareFunction.Always,
            failOp = WebGPUFormats.ToStencilOp(raster.StencilFailOp),
            depthFailOp = WebGPUFormats.ToStencilOp(raster.StencilZFailOp),
            passOp = WebGPUFormats.ToStencilOp(raster.StencilPassOp),
        };
        return new WGPUDepthStencilState
        {
            format = format,
            depthWriteEnabled = raster.DepthWrite ? WGPUOptionalBool.True : WGPUOptionalBool.False,
            depthCompare = raster.DepthTest ? WebGPUFormats.ToCompare(raster.Depth) : WGPUCompareFunction.Always,
            stencilFront = stencil,
            stencilBack = stencil,
            stencilReadMask = (uint)raster.StencilReadMask,
            stencilWriteMask = (uint)raster.StencilWriteMask,
        };
    }

    private void ReleasePipelines_NoLock()
    {
        foreach (nint pipeline in _computePipelines.Values)
            WebGPUNative.wgpuComputePipelineRelease(pipeline);
        _computePipelines.Clear();

        foreach (nint pipeline in _graphicsPipelines.Values)
        {
            if (pipeline != 0)
                WebGPUNative.wgpuRenderPipelineRelease(pipeline);
        }
        _graphicsPipelines.Clear();

        foreach (WebGPUShaderModuleResource modules in _shaderModules.Values)
        {
            if (modules.VertexModule != 0)
                WebGPUNative.wgpuShaderModuleRelease(modules.VertexModule);
            if (modules.FragmentModule != 0)
                WebGPUNative.wgpuShaderModuleRelease(modules.FragmentModule);
        }
        _shaderModules.Clear();

        foreach (WebGPUShaderLayoutResource layout in _shaderLayouts.Values)
        {
            if (layout.PipelineLayout != 0)
                WebGPUNative.wgpuPipelineLayoutRelease(layout.PipelineLayout);
            if (layout.BindGroupLayouts != null)
                WebGPUBindGroupLayouts.Release(layout.BindGroupLayouts);
        }
        _shaderLayouts.Clear();
    }
}

internal sealed class WebGPUShaderModuleResource
{
    public ShaderVertexInputLayout? VertexInputs;
    public nint VertexModule;
    public nint FragmentModule;
    public string VertexEntryPoint = "";
    public string FragmentEntryPoint = "";
}

[Flags]
internal enum WebGPUBuiltins
{
    None = 0,
    Global = 1,
    PerFrame = 2,
    Object = 4,
    Lighting = 8,
    Shadows = 16,
    ReflectionProbes = 32,
    LightCookies = 64,
    UIVertex = 128,
    UIFragment = 256,
}

// Sampler-to-texture resolution is fixed by reflection, while texture
// resources, their filters and all global overrides stay late-bound.
internal readonly struct WebGPUSamplerSource
{
    internal readonly bool Point;
    internal readonly string? Direct, Underscore, BySlot;

    internal WebGPUSamplerSource(in ShaderBindingSlot sampler, ShaderBindingSlot[] textures)
    {
        string name = sampler.Name;
        Point = WebGPUBindGroupLayouts.NeedsPointSampler(name);
        if (Point) return;
        if (name.EndsWith("Sampler", StringComparison.Ordinal))
            Direct = name[..^7];
        if (name.EndsWith("_sampler", StringComparison.OrdinalIgnoreCase))
            Underscore = name[..^8];
        foreach (ref readonly var texture in textures.AsSpan())
        {
            if (texture.Slot != sampler.Slot) continue;
            if (texture.Name != Direct && texture.Name != Underscore)
                BySlot = texture.Name;
            break;
        }
    }

    internal static WebGPUSamplerSource[][] Build(ShaderBindingSlot[] textures, ShaderBindGroupPlan[] groups)
    {
        var result = new WebGPUSamplerSource[groups.Length][];
        for (int g = 0; g < groups.Length; g++)
        {
            var bindings = groups[g].Bindings;
            var sources = Array.Empty<WebGPUSamplerSource>();
            for (int i = 0; i < bindings.Length; i++)
            {
                ref readonly var binding = ref bindings[i];
                if (binding.Slot.Kind != ShaderBindingKind.Sampler) continue;
                if (sources.Length == 0) sources = new WebGPUSamplerSource[bindings.Length];
                sources[i] = new WebGPUSamplerSource(binding.Slot, textures);
            }
            result[g] = sources;
        }
        return result;
    }
}

internal sealed class WebGPUShaderLayoutResource
{
    public WebGPUSamplerSource[][] Samplers = [];
    public readonly WebGPUBuiltins Builtins;
    public readonly ShaderBindingSlot[] MaterialBuffers;

    // Classify once for this immutable variant. Do not scan every structured
    // buffer for each engine uniform on every draw in the browser.
    public WebGPUShaderLayoutResource(ShaderBindingSlot[] buffers)
    {
        var materials = new System.Collections.Generic.List<ShaderBindingSlot>();
        foreach (ref readonly var slot in buffers.AsSpan())
        {
            if (slot.Kind != ShaderBindingKind.Buffer) continue;
            switch (slot.Name)
            {
                case "GlobalUniforms": Builtins |= WebGPUBuiltins.Global; break;
                case "ObjectUniforms": Builtins |= WebGPUBuiltins.Object; break;
                case "StandardLighting": Builtins |= WebGPUBuiltins.Lighting; break;
                case "StandardShadows": Builtins |= WebGPUBuiltins.Shadows; break;
                case "StandardReflectionProbes": Builtins |= WebGPUBuiltins.ReflectionProbes; break;
                case "StandardLightCookies": Builtins |= WebGPUBuiltins.LightCookies; break;
                case "UIVS": Builtins |= WebGPUBuiltins.UIVertex; break;
                case "UIPS": Builtins |= WebGPUBuiltins.UIFragment; break;
                default:
                    // This alias also participates in generic material packing
                    // when it carries its own reflection data.
                    if (slot.Name == "XEnginePerFrame") Builtins |= WebGPUBuiltins.PerFrame;
                    materials.Add(slot);
                    break;
            }
        }
        MaterialBuffers = materials.ToArray();
    }
    public nint[] BindGroupLayouts = [];
    public nint PipelineLayout;
    public ShaderDescriptorLayoutPlan Plan = null!;
}

internal readonly struct WebGPUGraphicsPipelineKey : IEquatable<WebGPUGraphicsPipelineKey>
{
    private readonly GraphicsPipelineKey _pipeline;
    private readonly WebGPURenderTargetFormats _targetFormats;

    public WebGPUGraphicsPipelineKey(GraphicsPipelineKey pipeline, WebGPURenderTargetFormats targetFormats)
    {
        _pipeline = pipeline;
        _targetFormats = targetFormats;
    }

    public bool Equals(WebGPUGraphicsPipelineKey other) =>
        _pipeline.Equals(other._pipeline) && _targetFormats.Equals(other._targetFormats);

    public override bool Equals(object? obj) => obj is WebGPUGraphicsPipelineKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_pipeline, _targetFormats);
}

internal readonly struct WebGPURenderTargetFormats : IEquatable<WebGPURenderTargetFormats>
{
    private readonly WGPUTextureFormat _format0;
    private readonly WGPUTextureFormat _format1;
    private readonly WGPUTextureFormat _format2;
    private readonly WGPUTextureFormat _format3;

    public WebGPURenderTargetFormats(WGPUTextureFormat colorFormat)
        : this(colorFormat, WGPUTextureFormat.Undefined)
    {
    }

    public WebGPURenderTargetFormats(WGPUTextureFormat colorFormat, WGPUTextureFormat depthFormat)
        : this([colorFormat], depthFormat)
    {
    }

    public WebGPURenderTargetFormats(WGPUTextureFormat[] colorFormats, WGPUTextureFormat depthFormat)
    {
        ArgumentNullException.ThrowIfNull(colorFormats);
        if (colorFormats.Length > 4)
            throw new NotSupportedException("WebGPU render targets currently support at most four color attachments.");

        ColorCount = colorFormats.Length;
        _format0 = colorFormats.Length > 0 ? colorFormats[0] : default;
        _format1 = colorFormats.Length > 1 ? colorFormats[1] : default;
        _format2 = colorFormats.Length > 2 ? colorFormats[2] : default;
        _format3 = colorFormats.Length > 3 ? colorFormats[3] : default;
        DepthFormat = depthFormat;
    }

    public int ColorCount { get; }
    public WGPUTextureFormat DepthFormat { get; }

    public WGPUTextureFormat this[int index] => index switch
    {
        0 => _format0,
        1 => _format1,
        2 => _format2,
        3 => _format3,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    public bool Equals(WebGPURenderTargetFormats other) =>
        ColorCount == other.ColorCount &&
        DepthFormat == other.DepthFormat &&
        _format0 == other._format0 &&
        _format1 == other._format1 &&
        _format2 == other._format2 &&
        _format3 == other._format3;

    public override bool Equals(object? obj) => obj is WebGPURenderTargetFormats other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ColorCount, DepthFormat, _format0, _format1, _format2, _format3);
}
