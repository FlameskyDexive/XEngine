// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Backends.WebGPU;

internal sealed unsafe partial class WebGPUCommandTranslator
{
    private readonly record struct PackedUniform(nint Buffer, ulong Offset, ulong Size, bool Retained = false);
    private readonly Dictionary<string, PackedUniform> _transientUniformBuffers = new(StringComparer.Ordinal);
    private readonly List<nint> _transientUniformGpu = new();
    private readonly Dictionary<string, GraphicsTexture> _materialTextures = new(StringComparer.Ordinal);
    private readonly MaterialUniformSnapshotCache _uniformTemplates = new();
    private readonly WebGPUTextureSnapshotCache _textureSnapshots = new();
    private Dictionary<string, GraphicsTexture>? _recordedTextures;
    private bool _materialSnapshotPending;
    private readonly HashSet<string> _objectTextureNames = new(StringComparer.Ordinal);
    private PropertyState? _materialProperties;
    private Resources.Shader? _materialShader;
    // Instance PropertyState carrying material-block overrides for the current draw (null when
    // the instance state only holds per-object data). Merged over _materialProperties by
    // EffectiveMaterialProperties; the scratch below backs that merge without allocating.
    private PropertyState? _instanceMaterialOverrides;
    private readonly PropertyState _mergedMaterialProperties = new();
    private readonly PropertyState _computeProperties = new();
    private ObjectUniformsData _objectUniforms = ObjectUniformsData.Identity;
    private bool _objectUniformsDirty = true;
    private GlobalUniformsData _globalUniformsSnapshot;
    private bool _hasGlobalUniformsSnapshot;
    private bool _globalUniformsExplicitlyBound;
    private bool _materialUniformsDirty = true;
    // Pooled scratch for generic cbuffer packing (fallback path). Grows on demand.
    private byte[]? _genericUniformScratch;
    private bool _standardLightingDirty = true;
    private UIVertexUniformsData _uiVertexUniforms;
    private bool _uiVertexUniformsDirty = true;
    private UIFragmentUniformsData _uiFragmentUniforms;
    private bool _uiFragmentUniformsDirty = true;

    // White texture fallback for missing texture bindings. WebGPU requires all bind group
    // bindings to be valid; when a shader declares a sampler but no texture is provided
    // (e.g., material override missing and no shader default), bind a 1x1 white texture
    // instead of crashing the draw with "WebGPU bind group missing texture '<name>'".
    // The shared default is loaded on demand. Its nested upload uses a separate translator.
    private Texture2D? _whiteTextureFallbackRef;

    private void ResetUniformState(CommandBuffer commandBuffer)
    {
        _transientUniformBuffers.Clear();
        _lastGenericSize = 0;
        if (_device.PendingCommands == 0) _pagesInUse = 0;
        _objectUniforms = ObjectUniformsData.Identity;
        _objectUniformsDirty = true;
        _uiVertexUniforms = default;
        _uiVertexUniformsDirty = true;
        _uiFragmentUniforms = default;
        _uiFragmentUniformsDirty = true;
        _globalUniformsSnapshot = commandBuffer._globalUniformsSnapshot;
        _hasGlobalUniformsSnapshot = commandBuffer._hasGlobalUniformsSnapshot;
        _globalUniformsExplicitlyBound = false;
        _materialProperties = null;
        _materialShader = null;
        _instanceMaterialOverrides = null;
        _materialUniformsDirty = true;
        _standardLightingDirty = true;
        _objectTextureNames.Clear();
        _materialTextures.Clear();
        _materialSnapshotPending = false;
        _recordedTextures = null;
        GraphicsBuffer? globalUniforms = GlobalUniforms.GetBuffer();
        if (globalUniforms is { Handle: not 0 })
            _uniformBuffers["GlobalUniforms"] = globalUniforms;
    }

    private void PackComputeUniforms(ShaderVariant shader, WebGPUBuiltins builtins)
    {
        if (shader.Bytecode?.BindingLayout is not { } layout)
            return;
        EnsureGlobalUniformsBuffer(builtins);
        foreach (ref readonly ShaderBindingSlot slot in layout.Buffers.AsSpan())
        {
            if (slot.Kind != ShaderBindingKind.Buffer || slot.Name is "XEnginePerFrame" or "GlobalUniforms")
                continue;
            // Compute constants are scoped to the command buffer, not the previous draw material.
            _transientUniformBuffers.Remove(slot.Name);
            PackGenericUniform(slot.Name, slot, _computeProperties, shader);
            _materialUniformsDirty = true;
        }
    }

    private void EnsurePackedUniforms(ShaderVariant shader, WebGPUShaderLayoutResource layout)
    {
        WebGPUBuiltins mask = layout.Builtins;
        EnsureGlobalUniformsBuffer(mask);
        if (_objectUniformsDirty && (mask & WebGPUBuiltins.Object) != 0)
        {
            StorePackedUniform("ObjectUniforms", _objectUniforms);
            _objectUniformsDirty = false;
        }
        if (_standardLightingDirty && (mask & WebGPUBuiltins.Lighting) != 0)
        {
            StorePackedUniform("StandardLighting", MaterialUniformPacking.PackStandardLighting());
            _standardLightingDirty = false;
        }
        if ((mask & WebGPUBuiltins.Shadows) != 0)
            StorePackedUniform("StandardShadows", MaterialUniformPacking.PackStandardShadows());
        if ((mask & WebGPUBuiltins.ReflectionProbes) != 0)
            StorePackedUniform("StandardReflectionProbes", MaterialUniformPacking.PackStandardReflectionProbes());
        if ((mask & WebGPUBuiltins.LightCookies) != 0)
            StorePackedUniform("StandardLightCookies", MaterialUniformPacking.PackStandardLightCookies());

        EnsureMaterialUniformsBuffer(layout.MaterialBuffers, shader);

        if (_uiVertexUniformsDirty && (mask & WebGPUBuiltins.UIVertex) != 0)
        {
            StorePackedUniform("UIVS", _uiVertexUniforms);
            _uiVertexUniformsDirty = false;
        }
        if (_uiFragmentUniformsDirty && (mask & WebGPUBuiltins.UIFragment) != 0)
        {
            StorePackedUniform("UIPS", _uiFragmentUniforms);
            _uiFragmentUniformsDirty = false;
        }
    }

    private void EnsureGlobalUniformsBuffer(WebGPUBuiltins mask)
    {
        if (!_hasGlobalUniformsSnapshot || _globalUniformsExplicitlyBound ||
            (mask & (WebGPUBuiltins.Global | WebGPUBuiltins.PerFrame)) == 0)
            return;

        if (!_transientUniformBuffers.ContainsKey("GlobalUniforms"))
            StorePackedUniform("GlobalUniforms", _globalUniformsSnapshot);

        if ((mask & WebGPUBuiltins.PerFrame) != 0 && _transientUniformBuffers.TryGetValue("GlobalUniforms", out PackedUniform packed))
            _transientUniformBuffers["XEnginePerFrame"] = packed;
    }

    /// <summary>
    /// The PropertyState the material uniform pack reads from: the bound material snapshot,
    /// overlaid with the current draw's instance properties when those carry material-block
    /// keys (see <see cref="MaterialUniformPacking.HasMaterialBlockOverrides"/>).
    /// Instance properties are documented to apply AFTER material properties so they can
    /// override them; without this merge a per-draw _MainColor/_Tiling/_Clip* override is
    /// silently replaced by the shared material's value (UI images tinted via instance
    /// _MainColor rendered solid white).
    /// </summary>
    private PropertyState? EffectiveMaterialProperties
    {
        get
        {
            if (_instanceMaterialOverrides == null)
                return _materialProperties;
            _mergedMaterialProperties.Clear();
            if (_materialProperties != null)
                _mergedMaterialProperties.ApplyOverride(_materialProperties);
            _mergedMaterialProperties.ApplyOverride(_instanceMaterialOverrides);
            return _mergedMaterialProperties;
        }
    }

    private void EnsureMaterialUniformsBuffer(ShaderBindingSlot[] buffers, ShaderVariant shader)
    {
        if (!_materialUniformsDirty)
            return;

        PropertyState? materialProperties = EffectiveMaterialProperties;
        for (int i = 0; i < buffers.Length; i++)
        {
            string name = buffers[i].Name;
            bool packed = name switch
            {
                "BlitMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackBlit(materialProperties, _materialShader)),
                "UnlitMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackUnlit(materialProperties, _materialShader)),
                "UnlitSurfaceMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackUnlitSurface(materialProperties, _materialShader)),
                "ParticleMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackParticle(materialProperties, _materialShader)),
                "VfxOutputMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackVfxOutput(materialProperties, _materialShader)),
                "StandardMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackStandard(materialProperties, _materialShader)),
                "StandardSurfaceMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackStandardSurface(materialProperties, _materialShader)),
                "AnisotropicMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackAnisotropic(materialProperties, _materialShader)),
                "TerrainMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackTerrain(materialProperties, _materialShader)),
                "GrassMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackGrass(materialProperties, _materialShader)),
                "PrepassMaterial" or "ShadowMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackCutout(materialProperties, _materialShader)),
                "GradientPS" => StorePackedUniform(name, MaterialUniformPacking.PackGradientSkybox(materialProperties, _materialShader)),
                "CubemapSkyboxPS" => StorePackedUniform(name, MaterialUniformPacking.PackCubemapSkybox(materialProperties, _materialShader)),
                "GizmoIconMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackGizmoIcon(materialProperties, _materialShader)),
                "SkyVS" => StorePackedUniform(name, MaterialUniformPacking.PackProceduralSkybox(materialProperties, _materialShader)),
                "TonemapperPS" => StorePackedUniform(name, MaterialUniformPacking.PackTonemapper(materialProperties, _materialShader)),
                "FrameDebugPreviewPS" => StorePackedUniform(name, MaterialUniformPacking.PackFrameDebugPreview(materialProperties, _materialShader)),
                "BlurDownPS" or "BlurUpPS" => StorePackedUniform(name, MaterialUniformPacking.PackUIBlur(materialProperties, _materialShader)),
                "FXAAPS" => StorePackedUniform(name, MaterialUniformPacking.PackFXAA(materialProperties, _materialShader)),
                "SMAAPS" => StorePackedUniform(name, MaterialUniformPacking.PackSMAA(materialProperties, _materialShader)),
                "FogTemporalPS" => StorePackedUniform(name, MaterialUniformPacking.PackFogTemporal(materialProperties)),
                "FogMarchPS" => StorePackedUniform(name, MaterialUniformPacking.PackFogMarch(materialProperties)),
                "FogCompositePS" => StorePackedUniform(name, MaterialUniformPacking.PackFogComposite(materialProperties)),
                "RefractionMaterial" => StorePackedUniform(name, MaterialUniformPacking.PackRefraction(materialProperties, _materialShader)),
                "CinematicEffectsPS" => StorePackedUniform(name, MaterialUniformPacking.PackCinematicEffects(materialProperties)),
                "BloomThresholdPS" => StorePackedUniform(name, MaterialUniformPacking.PackBloomThreshold(materialProperties, _materialShader)),
                "BloomCompositePS" => StorePackedUniform(name, MaterialUniformPacking.PackBloomComposite(materialProperties, _materialShader)),
                "BokehDoFPS" => StorePackedUniform(name, MaterialUniformPacking.PackBokehDoF(materialProperties, _materialShader)),
                "SSRRayCastPS" => StorePackedUniform(name, MaterialUniformPacking.PackSSRRayCast(materialProperties, _materialShader)),
                "SSRSceneBlurPS" => StorePackedUniform(name, MaterialUniformPacking.PackSSRSceneBlur(materialProperties, _materialShader)),
                "SSRResolvePS" => StorePackedUniform(name, MaterialUniformPacking.PackSSRResolve(materialProperties, _materialShader)),
                "SSRTemporalPS" => StorePackedUniform(name, MaterialUniformPacking.PackSSRTemporal(materialProperties, _materialShader)),
                "SSRCombinePS" => StorePackedUniform(name, MaterialUniformPacking.PackSSRCombine(materialProperties, _materialShader)),
                "MotionBlurPS" => StorePackedUniform(name, MaterialUniformPacking.PackMotionBlur(materialProperties, _materialShader)),
                "AutoExposureAdaptPS" => StorePackedUniform(name, MaterialUniformPacking.PackAutoExposureAdapt(materialProperties, _materialShader)),
                "AutoExposureApplyPS" => StorePackedUniform(name, MaterialUniformPacking.PackAutoExposureApply(materialProperties, _materialShader)),
                "TAAResolvePS" => StorePackedUniform(name, MaterialUniformPacking.PackTAA(materialProperties, _materialShader)),
                "GTAOCalculatePS" => StorePackedUniform(name, MaterialUniformPacking.PackGTAOCalculate(materialProperties, _materialShader)),
                "GTAOBlurPS" => StorePackedUniform(name, MaterialUniformPacking.PackGTAOBlur(materialProperties, _materialShader)),
                "GTAOTemporalPS" => StorePackedUniform(name, MaterialUniformPacking.PackGTAOTemporal(materialProperties, _materialShader)),
                "ScreenSpaceDecalPS" => StorePackedUniform(name, MaterialUniformPacking.PackScreenSpaceDecal(materialProperties, _materialShader)),
                "ScreenSpaceShadowsPS" => StorePackedUniform(name, MaterialUniformPacking.PackScreenSpaceShadows(materialProperties, _materialShader)),
                "GridPS" => StorePackedUniform(name, MaterialUniformPacking.PackGrid(materialProperties, _materialShader)),
                _ => PackGenericUniform(name, buffers[i], materialProperties, shader),
            };
            if (!packed)
                continue;
        }

        _materialUniformsDirty = false;
    }

    /// <summary>Generic fallback: reflection-driven cbuffer packing for game-owned shaders.</summary>
    private bool PackGenericUniform(string name, ShaderBindingSlot slot, PropertyState? materialProperties, ShaderVariant shader)
    {
        // Explicitly opcode-bound buffers (SetBuffer, e.g. Paper's UiBrushes records) are
        // excluded: a reflection-packed transient must not shadow the explicit binding.
        if (_uniformBuffers.ContainsKey(name))
            return false;

        Rendering.GenericMaterialUniformPacking.GenericUniformOp[]? plan =
            Rendering.GenericMaterialUniformPacking.GetWritePlan(shader.Bytecode, name);
        if (plan == null)
            return false;

        int byteSize = slot.ByteSize;
        if (byteSize <= 0)
            return false;

        Span<byte> scratch = GetPooledScratch(byteSize).AsSpan(0, byteSize);
        var materialShader = ReferenceEquals(materialProperties, _computeProperties) ? null : _materialShader;
        if (!_uniformTemplates.TryPack(plan, materialProperties, materialShader, scratch))
            GenericMaterialUniformPacking.Pack(plan, materialProperties, materialShader, scratch);
        // Consecutive draws can bind different textures but identical
        // constants. Compare the final bytes (after global and per-instance
        // overrides) inside the current, still writable upload page.
        if (_uniformPage == 0 || _lastGenericSize != byteSize ||
            _lastGeneric.Buffer != _uniformPage ||
            !scratch.SequenceEqual(_uniformPageData.AsSpan((int)_lastGeneric.Offset, byteSize)))
        {
            _lastGeneric = PackUniform(scratch);
            _lastGenericSize = byteSize <= UniformPageSize ? byteSize : 0;
        }
        _transientUniformBuffers[name] = _lastGeneric;
        return true;
    }

    private bool StorePackedUniform<T>(string name, T data) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1));
        _transientUniformBuffers[name] = PackUniform(bytes);
        return true;
    }

    /// <summary>Zero-filled transient uniform buffer (AllocateTransientUniform clears the mapped
    /// range). Used by the missing-buffer degradation path in bind-group creation.</summary>
    private nint AllocateZeroedTransientUniform(int byteSize)
        => AllocateTransientUniform(byteSize > 0 ? new byte[byteSize] : ReadOnlySpan<byte>.Empty);

    // Draw-degradation log throttle: one loud error per unique missing binding per process.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_degradedDraws = new();

    private static void LogDrawDegradationOnce(string what)
    {
        if (s_degradedDraws.TryAdd(what, 0))
            Debug.LogError($"[WebGPU] Draw degraded — missing {what}; bound zeros and continuing. (logged once per binding; fix the material/shader)");
    }

    // Batch transient uniforms per encoder. Every draw retains an immutable range
    // until submission, including draws recorded before a page fills.
    private const int UniformPageSize = 256 * 1024;
    // Each pending command needs its own page. Recycle only after a queue
    // submission has ordered all earlier draws before the next write. Nested
    // translations have independent pages. Bound retained memory at 2 MiB.
    private readonly nint[] _uniformPages = new nint[WebGPUGraphicsDevice.MaxPendingCommands];
    private int _pagesInUse;

    private bool _retainedPage;

    private nint AcquireUniformPage()
    {
        _retainedPage = _pagesInUse < _uniformPages.Length;
        if (_retainedPage)
        {
            ref nint page = ref _uniformPages[_pagesInUse++];
            if (page == 0)
                page = CreateGpuBuffer(UniformPageSize, WGPUBufferUsage.Uniform | WGPUBufferUsage.CopyDst, mappedAtCreation: false);
            return page;
        }

        nint transient = CreateGpuBuffer(UniformPageSize, WGPUBufferUsage.Uniform | WGPUBufferUsage.CopyDst, mappedAtCreation: false);
        _transientUniformGpu.Add(transient);
        return transient;
    }

    private void ReleaseUniformPages()
    {
        for (int i = 0; i < _uniformPages.Length; i++)
        {
            if (_uniformPages[i] == 0) continue;
            WebGPUNative.wgpuBufferRelease(_uniformPages[i]);
            _uniformPages[i] = 0;
        }
        _pagesInUse = 0;
    }

    private byte[]? _uniformPageData;
    private nint _uniformPage;
    private int _uniformPageLength;
    private PackedUniform _lastGeneric;
    private int _lastGenericSize;

    private void FlushUniformPage()
    {
        if (_uniformPageLength > 0)
            WriteBuffer(_uniformPage, 0, _uniformPageData.AsSpan(0, _uniformPageLength), fresh: true);
        _uniformPage = 0;
        _uniformPageLength = 0;
        _lastGenericSize = 0;
    }

    private PackedUniform PackUniform(ReadOnlySpan<byte> bytes)
    {
        int size = checked((int)WebGPUFormats.Align((ulong)Math.Max(bytes.Length, 16), 16));
        if (size <= UniformPageSize)
        {
            // WebGPU's baseline alignment for uniform binding offsets is 256 bytes.
            int offset = (_uniformPageLength + 255) & ~255;
            if (offset + size > UniformPageSize)
            {
                FlushUniformPage();
                offset = 0;
            }
            if (_uniformPage == 0)
            {
                _uniformPageData ??= new byte[UniformPageSize];
                _uniformPage = AcquireUniformPage();
            }
            var slice = _uniformPageData.AsSpan(offset, size);
            bytes.CopyTo(slice);
            slice[bytes.Length..].Clear();
            _uniformPageLength = offset + size;
            return new PackedUniform(_uniformPage, (ulong)offset, (ulong)size, _retainedPage);
        }
        return new PackedUniform(AllocateTransientUniform(bytes), 0, WebGPUNative.WholeSize);
    }

    private nint AllocateTransientUniform(ReadOnlySpan<byte> bytes)
    {
        ulong size = WebGPUFormats.Align((ulong)Math.Max(bytes.Length, 16), 16);
        nint gpu = CreateGpuBuffer(size, WGPUBufferUsage.Uniform | WGPUBufferUsage.CopyDst | WGPUBufferUsage.CopySrc, mappedAtCreation: true);
        void* mapped = WebGPUNative.wgpuBufferGetMappedRange(gpu, 0, (nuint)size);
        if (mapped == null)
        {
            WebGPUNative.wgpuBufferRelease(gpu);
            throw new InvalidOperationException("wgpuBufferGetMappedRange returned null for a packed uniform.");
        }

        NativeMemory.Clear(mapped, (nuint)size);
        fixed (byte* source = bytes)
            Buffer.MemoryCopy(source, mapped, (long)size, bytes.Length);
        WebGPUNative.wgpuBufferUnmap(gpu);
        _transientUniformGpu.Add(gpu);
        return gpu;
    }

    /// <summary>Pooled scratch byte array for generic cbuffer packing (fallback path only).
    /// Grows on demand; not cleared between uses — the generic packer zeroes the destination.</summary>
    private byte[] GetPooledScratch(int size)
    {
        if (_genericUniformScratch == null || _genericUniformScratch.Length < size)
            _genericUniformScratch = new byte[size];
        return _genericUniformScratch;
    }

    private void ApplyObjectProperties(PropertyState? properties)
    {
        _objectUniforms = ObjectUniformsData.Identity;
        ClearObjectTextureBindings();
        if (properties != null)
        {
            if (properties._matrices.TryGetValue("xengine_ObjectToWorld", out Float4x4 objectToWorld))
                _objectUniforms.xengine_ObjectToWorld = objectToWorld;
            if (properties._matrices.TryGetValue("xengine_WorldToObject", out Float4x4 worldToObject))
                _objectUniforms.xengine_WorldToObject = worldToObject;
            if (properties._matrices.TryGetValue("xengine_PrevObjectToWorld", out Float4x4 previousObjectToWorld))
                _objectUniforms.xengine_PrevObjectToWorld = previousObjectToWorld;
            if (properties._ints.TryGetValue("_ObjectID", out int objectId))
                _objectUniforms._ObjectID = objectId;
            if (properties._ints.TryGetValue("_GIMode", out int giMode))
                _objectUniforms._GIMode = giMode;
            if (properties._ints.TryGetValue("_LightmapUV", out int lightmapUV))
                _objectUniforms._LightmapUV = lightmapUV;
            if (properties._ints.TryGetValue("_RenderingLayerMask", out int renderingLayerMask))
                _objectUniforms._RenderingLayerMask = renderingLayerMask;
            if (properties._floats.TryGetValue("_ReceiveShadows", out float receiveShadows))
                _objectUniforms._ReceiveShadows = receiveShadows;
            if (properties._ints.TryGetValue("_BakedLightingFlags", out int bakedLightingFlags))
                _objectUniforms._BakedLightingFlags = bakedLightingFlags;
            if (properties._floats.TryGetValue("_LodFade", out float lodFade))
                _objectUniforms._LodFade = lodFade;
            if (properties._vectors4.TryGetValue("_LightmapScaleOffset", out Float4 lightmapScaleOffset))
                _objectUniforms._LightmapScaleOffset = lightmapScaleOffset;
            if (properties._vectors4.TryGetValue("xengine_SHAr", out Float4 shAr)) _objectUniforms.xengine_SHAr = shAr;
            if (properties._vectors4.TryGetValue("xengine_SHAg", out Float4 shAg)) _objectUniforms.xengine_SHAg = shAg;
            if (properties._vectors4.TryGetValue("xengine_SHAb", out Float4 shAb)) _objectUniforms.xengine_SHAb = shAb;
            if (properties._vectors4.TryGetValue("xengine_SHBr", out Float4 shBr)) _objectUniforms.xengine_SHBr = shBr;
            if (properties._vectors4.TryGetValue("xengine_SHBg", out Float4 shBg)) _objectUniforms.xengine_SHBg = shBg;
            if (properties._vectors4.TryGetValue("xengine_SHBb", out Float4 shBb)) _objectUniforms.xengine_SHBb = shBb;
            if (properties._vectors4.TryGetValue("xengine_SHC", out Float4 shC)) _objectUniforms.xengine_SHC = shC;
            foreach (KeyValuePair<string, AssetRef<Resources.Texture2D>> entry in properties._textures)
            {
                Resources.Texture2D? texture = entry.Value.Res;
                if (texture?.GetLiveHandle() is not { } handle)
                    continue;

                WritableTextures[entry.Key] = handle;
                _objectTextureNames.Add(entry.Key);
            }
        }

        _objectUniformsDirty = true;
    }

    private void ApplyMaterialTextureBindings()
    {
        _objectTextureNames.Clear();
        _materialTextures.Clear();
        ShaderBindingSlot[]? textureSlots = _currentShader?.Bytecode?.BindingLayout?.Textures;
        _recordedTextures = _textureSnapshots.Resolve(_materialProperties, textureSlots);
        if (_recordedTextures != null)
        {
            _materialSnapshotPending = false;
            _textures.Clear();
            return;
        }
        MaterialUniformPacking.ApplyReflectedTextureBindings(_textures, _materialProperties, _materialShader, textureSlots);
        _materialSnapshotPending = _textures.Count != 0;
    }

    // Most draws replace the material without any per-object texture overrides.
    // Keep the resolved bindings in the draw dictionary. Save a baseline only
    // on the first mutation, including global changes before an object override.
    private Dictionary<string, GraphicsTexture> WritableTextures
    {
        get
        {
            if (_recordedTextures != null)
            {
                foreach (var entry in _recordedTextures)
                {
                    _textures[entry.Key] = entry.Value;
                    _materialTextures[entry.Key] = entry.Value;
                }
                _recordedTextures = null;
            }
            else if (_materialSnapshotPending)
            {
                foreach (var entry in _textures)
                    _materialTextures[entry.Key] = entry.Value;
                _materialSnapshotPending = false;
            }
            return _textures;
        }
    }

    private void ClearObjectTextureBindings()
    {
        if (_objectTextureNames.Count == 0)
            return;
        foreach (string name in _objectTextureNames)
        {
            if (_materialTextures.TryGetValue(name, out GraphicsTexture materialTexture))
                _textures[name] = materialTexture;
            else if (PropertyState.s_globalTextures.TryGetValue(name, out Resources.Texture2D globalTexture)
                && globalTexture.GetLiveHandle() is { } handle)
                _textures[name] = handle;
            else
                _textures.Remove(name);
        }

        _objectTextureNames.Clear();
    }

    private void BindNamedBuffer(string? name, GraphicsBuffer? buffer)
    {
        if (name == null || buffer == null)
            return;

        _uniformBuffers[name] = buffer;
        if (name == "GlobalUniforms")
        {
            _globalUniformsExplicitlyBound = true;
            _transientUniformBuffers.Remove(name);
        }
    }

    private void BindNamedTexture(string? name, GraphicsTexture? texture)
    {
        if (name == null)
            return;
        if (texture != null)
            WritableTextures[name] = texture;
        else
            WritableTextures.Remove(name);
    }

    private void ApplySetUniformFloat(string name, float value)
    {
        if (_computeShader != null) { _computeProperties.SetFloat(name, value); return; }
        if (UIUniformPacking.TrySetFloat(ref _uiFragmentUniforms, name, value))
            _uiFragmentUniformsDirty = true;
    }

    private void ApplySetUniformInt(string name, int value)
    {
        if (_computeShader != null) { _computeProperties.SetInt(name, value); return; }
        if (name == "_ObjectID")
        {
            _objectUniforms._ObjectID = value;
            _objectUniformsDirty = true;
        }
        else if (UIUniformPacking.TrySetInt(ref _uiFragmentUniforms, name, value))
        {
            _uiFragmentUniformsDirty = true;
        }
    }

    private void ApplySetUniformVec2(string name, Float2 value)
    {
        if (_computeShader != null) { _computeProperties.SetVector(name, value); return; }
        if (UIUniformPacking.TrySetVector2(ref _uiFragmentUniforms, name, value))
            _uiFragmentUniformsDirty = true;
    }

    private void ApplySetUniformVec4(string name, Float4 value)
    {
        if (_computeShader != null) { _computeProperties.SetVector(name, value); return; }
        if (UIUniformPacking.TrySetVector4(ref _uiFragmentUniforms, name, value))
            _uiFragmentUniformsDirty = true;
    }

    private void ApplySetUniformMatrix(string name, Float4x4 value)
    {
        if (_computeShader != null) { _computeProperties.SetMatrix(name, value); return; }
        if (name == "projection")
        {
            _uiVertexUniforms.projection = value;
            _uiVertexUniformsDirty = true;
        }
        else if (name == "xengine_ObjectToWorld")
        {
            _objectUniforms.xengine_ObjectToWorld = value;
            _objectUniformsDirty = true;
        }
        else if (name == "xengine_WorldToObject")
        {
            _objectUniforms.xengine_WorldToObject = value;
            _objectUniformsDirty = true;
        }
        else if (name == "xengine_PrevObjectToWorld")
        {
            _objectUniforms.xengine_PrevObjectToWorld = value;
            _objectUniformsDirty = true;
        }
        else if (UIUniformPacking.TrySetMatrix(ref _uiFragmentUniforms, name, value))
        {
            _uiFragmentUniformsDirty = true;
        }
    }

    private bool TryGetBoundTexture(string name, out GraphicsTexture texture, bool allowFallback = true)
    {
        var textures = _recordedTextures ?? _textures;
        if (textures.TryGetValue(name, out texture) && texture.Handle != 0)
            return true;
        if (name == "_Lightmap" && textures.TryGetValue("_MainTex", out texture) && texture.Handle != 0)
            return true;
        if (PropertyState.s_globalTextures.TryGetValue(name, out Texture2D globalTexture)
            && globalTexture.GetLiveHandle() is { Handle: not 0 } globalTextureHandle)
        {
            texture = globalTextureHandle;
            return true;
        }

        if (PropertyState.s_globalTexturesCube.TryGetValue(name, out Cubemap globalCube)
            && globalCube.GetLiveHandle() is { Handle: not 0 } globalCubeHandle)
        {
            texture = globalCubeHandle;
            return true;
        }

        if (PropertyState.s_globalTextures3D.TryGetValue(name, out Texture3D globalTex3D)
            && globalTex3D.GetLiveHandle() is { Handle: not 0 } globalTex3DHandle)
        {
            texture = globalTex3DHandle;
            return true;
        }

        if (PropertyState.s_globalTextures2DArray.TryGetValue(name, out Texture2DArray globalTexArr)
            && globalTexArr.GetLiveHandle() is { Handle: not 0 } globalTexArrHandle)
        {
            texture = globalTexArrHandle;
            return true;
        }

        // Final fallback: bind a 1x1 white texture instead of leaving the bind group entry empty.
        // Missing texture bindings used to crash the draw; now the sampler reads white.
        // Sampler lookups may have other names to try first.
        if (!allowFallback) return false;
        texture = GetOrCreateWhiteTextureFallback();
        return true;
    }

    private GraphicsTexture GetOrCreateWhiteTextureFallback()
    {
        if (_whiteTextureFallbackRef?.GetLiveHandle() is { } live)
            return live;

        _whiteTextureFallbackRef = Texture2D.LoadDefault(DefaultTexture.White);
        return _whiteTextureFallbackRef.GetLiveHandle()
            ?? throw new InvalidOperationException("The default white texture is unavailable.");
    }

    private void ReleaseTransientUniforms()
    {
        _uniformPage = 0;
        _uniformPageLength = 0;
        for (int i = 0; i < _transientUniformGpu.Count; i++)
        {
            if (_transientUniformGpu[i] != 0)
                WebGPUNative.wgpuBufferRelease(_transientUniformGpu[i]);
        }

        _transientUniformGpu.Clear();
        _transientUniformBuffers.Clear();
    }
}
