// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Silk.NET.OpenGL;

using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>
/// WebGL2 executes Slang-compiled HLSL shaders whose per-object and per-material cbuffers
/// (<c>ObjectUniforms</c>, <c>DefaultUIMaterial</c>, <c>StandardSurfaceMaterial</c>, etc.)
/// are <c>std140</c> uniform blocks. Desktop OpenGL uses legacy GLSL shaders with loose uniforms,
/// so this partial fills and binds the required WebGL2 UBO slots with zero per-frame allocations.
/// </summary>
internal sealed partial class OpenGLCommandExecutor
{
    private enum WebGL2MaterialBlockKind : byte
    {
        None = 0,
        Reflected,
        DefaultUI,
        DefaultText,
        StandardSurface,
        UnlitSurface,
        Sprite,
        Blit,
        ScreenEffects,
        Tonemapper,
        SpineFill,
        SpineGhost,
        SpineTintBlack,
        SpineUI,
        SpriteAdditive,
        SpriteMask,
        Light2D,
        Particle,
        BloomThreshold,
        BloomComposite,
        SpriteRefract2D,
    }

    private readonly struct WebGL2ProgramUboLayout
    {
        public readonly bool HasGlobalUniforms;
        public readonly bool HasObjectUniforms;
        public readonly WebGL2MaterialBlockKind MaterialBlock;
        public readonly bool HasStandardLighting;
        public readonly bool HasStandardShadows;
        public readonly bool HasStandardProbes;
        public readonly bool HasStandardCookies;
        public readonly bool HasAnySlangBlock;

        public WebGL2ProgramUboLayout(
            bool hasGlobalUniforms,
            bool hasObjectUniforms,
            WebGL2MaterialBlockKind materialBlock,
            bool hasStandardLighting,
            bool hasStandardShadows,
            bool hasStandardProbes,
            bool hasStandardCookies)
        {
            HasGlobalUniforms = hasGlobalUniforms;
            HasObjectUniforms = hasObjectUniforms;
            MaterialBlock = materialBlock;
            HasStandardLighting = hasStandardLighting;
            HasStandardShadows = hasStandardShadows;
            HasStandardProbes = hasStandardProbes;
            HasStandardCookies = hasStandardCookies;
            HasAnySlangBlock = hasGlobalUniforms
                || hasObjectUniforms
                || materialBlock != WebGL2MaterialBlockKind.None
                || hasStandardLighting
                || hasStandardShadows
                || hasStandardProbes
                || hasStandardCookies;
        }
    }

    private uint _webGL2ObjectUbo;
    private uint _webGL2DefaultUiUbo;
    private uint _webGL2StandardSurfaceUbo;
    private uint _webGL2StandardLightingUbo;
    private uint _webGL2StandardProbesUbo;
    private uint _webGL2StandardCookiesUbo;
    private uint _webGL2UnlitSurfaceUbo;
    private uint _webGL2SpriteUbo;
    private uint _webGL2BlitUbo;
    private uint _webGL2AuxMatUbo;
    private uint _webGL2FallbackMatUbo;
    private uint _webGL2ReflectedUbo;
    // All WebGL2 implementations guarantee 16 KiB for a uniform block.
    private readonly byte[] _webGL2ReflectedBytes = new byte[16384];
    private ObjectUniformsData _webGL2ObjectData = ObjectUniformsData.Identity;
    private bool _webGL2ObjectDirty = true;
    private readonly byte[] _webGL2ObjectBytes = new byte[352];
    private readonly byte[] _webGL2DefaultUiBytes = new byte[320];
    private readonly byte[] _webGL2StandardSurfaceBytes = new byte[128];
    private readonly byte[] _webGL2StandardLightingBytes = new byte[368];
    private readonly byte[] _webGL2StandardProbesBytes = new byte[112];
    private readonly byte[] _webGL2StandardCookiesBytes = new byte[80];
    private readonly byte[] _webGL2UnlitSurfaceBytes = new byte[48];
    // GLSL ES 3.00 std140 aligns float3 _SpritePadding at offset 48 -> total 64 B.
    private readonly byte[] _webGL2SpriteBytes = new byte[64];
    private readonly byte[] _webGL2BlitBytes = new byte[16];
    private readonly byte[] _webGL2AuxMatBytes = new byte[512];
    private readonly byte[] _webGL2FallbackMatBytes = new byte[4096];
    private readonly Dictionary<uint, WebGL2ProgramUboLayout> _webGL2ProgramLayouts = new();
    private readonly uint[] _webGL2BoundUboSlots = new uint[8];
    private long _webGL2LightingGlobalsVersion = -1;
    private long _webGL2ProbesGlobalsVersion = -1;
    private long _webGL2CookiesGlobalsVersion = -1;

    internal void NotifyWebGL2UboSlotBound(uint bindingPoint, uint handle)
    {
        if (bindingPoint < (uint)_webGL2BoundUboSlots.Length)
            _webGL2BoundUboSlots[bindingPoint] = handle;
    }

    private void InvalidateWebGL2ProgramLayout(uint programHandle)
    {
        if (programHandle != 0)
            _webGL2ProgramLayouts.Remove(programHandle);
    }

    private void InvalidateWebGL2BufferHandle(uint bufferHandle)
    {
        if (bufferHandle == 0) return;
        for (int i = 0; i < _webGL2BoundUboSlots.Length; i++)
        {
            if (_webGL2BoundUboSlots[i] == bufferHandle)
                _webGL2BoundUboSlots[i] = 0;
        }
    }

    private void BindWebGL2UboSlot(uint slot, uint handle)
    {
        if (slot < (uint)_webGL2BoundUboSlots.Length && _webGL2BoundUboSlots[slot] == handle)
            return;
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, slot, handle);
        if (slot < (uint)_webGL2BoundUboSlots.Length)
            _webGL2BoundUboSlots[slot] = handle;
    }

    /// <summary>
    /// Resolves and caches a program's Slang std140 uniform blocks once per compiled program,
    /// assigning fixed binding slots via <c>glUniformBlockBinding</c> a single time instead of
    /// querying up to 26 block indices per draw call.
    /// </summary>
    private WebGL2ProgramUboLayout GetWebGL2ProgramLayout(GraphicsProgram p)
    {
        if (_webGL2ProgramLayouts.TryGetValue(p.Handle, out WebGL2ProgramUboLayout cached))
            return cached;

        bool hasGlobal = BindBlockOnce(p, "GlobalUniforms", 0u);
        bool hasObj = BindBlockOnce(p, "ObjectUniforms", 1u);
        bool hasLighting = BindBlockOnce(p, "StandardLighting", 3u);
        bool hasShadows = BindBlockOnce(p, "StandardShadows", 4u);
        bool hasProbes = BindBlockOnce(p, "StandardReflectionProbes", 5u);
        bool hasCookies = BindBlockOnce(p, "StandardLightCookies", 6u);

        WebGL2MaterialBlockKind matKind = WebGL2MaterialBlockKind.None;
        uint uiIdx = _propertyApply.BlockIndexOf(p, "DefaultUIMaterial");
        if (uiIdx != 0xFFFFFFFFu)
        {
            _gl.UniformBlockBinding(p.Handle, uiIdx, 2u);
            _gl.GetActiveUniformBlock(p.Handle, uiIdx, UniformBlockPName.DataSize, out int dataSize);
            matKind = dataSize >= 272 ? WebGL2MaterialBlockKind.DefaultText : WebGL2MaterialBlockKind.DefaultUI;
        }
        else if (BindBlockOnce(p, "SpriteMaterial", 2u) || BindBlockOnce(p, "SpineMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.Sprite;
        else if (BindBlockOnce(p, "StandardSurfaceMaterial", 2u) || BindBlockOnce(p, "StandardMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.StandardSurface;
        else if (BindBlockOnce(p, "UnlitSurfaceMaterial", 2u) || BindBlockOnce(p, "UnlitMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.UnlitSurface;
        else if (BindBlockOnce(p, "BlitMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.Blit;
        else if (BindBlockOnce(p, "ScreenEffectsPS", 2u))
            matKind = WebGL2MaterialBlockKind.ScreenEffects;
        else if (BindBlockOnce(p, "TonemapperPS", 2u))
            matKind = WebGL2MaterialBlockKind.Tonemapper;
        else if (BindBlockOnce(p, "SpineFillMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.SpineFill;
        else if (BindBlockOnce(p, "SpineGhostMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.SpineGhost;
        else if (BindBlockOnce(p, "SpineTintBlackMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.SpineTintBlack;
        else if (BindBlockOnce(p, "SpineUIMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.SpineUI;
        else if (BindBlockOnce(p, "SpriteAdditiveParams", 2u))
            matKind = WebGL2MaterialBlockKind.SpriteAdditive;
        else if (BindBlockOnce(p, "SpriteMaskParams", 2u))
            matKind = WebGL2MaterialBlockKind.SpriteMask;
        else if (BindBlockOnce(p, "Light2DParams", 2u))
            matKind = WebGL2MaterialBlockKind.Light2D;
        else if (BindBlockOnce(p, "ParticleMaterial", 2u))
            matKind = WebGL2MaterialBlockKind.Particle;
        else if (BindBlockOnce(p, "BloomThresholdPS", 2u))
            matKind = WebGL2MaterialBlockKind.BloomThreshold;
        else if (BindBlockOnce(p, "BloomCompositePS", 2u))
            matKind = WebGL2MaterialBlockKind.BloomComposite;
        else if (BindBlockOnce(p, "SpriteRefract2DParams", 2u))
            matKind = WebGL2MaterialBlockKind.SpriteRefract2D;
        else if (p.WebGL2MaterialBlock is { } block && BindBlockOnce(p, block.Name, 2u))
            matKind = WebGL2MaterialBlockKind.Reflected;

        var layout = new WebGL2ProgramUboLayout(
            hasGlobal,
            hasObj,
            matKind,
            hasLighting,
            hasShadows,
            hasProbes,
            hasCookies);
        _webGL2ProgramLayouts[p.Handle] = layout;
        return layout;
    }

    private bool BindBlockOnce(GraphicsProgram p, string name, uint bindingPoint)
    {
        uint idx = _propertyApply.BlockIndexOf(p, name);
        if (idx == 0xFFFFFFFFu)
            return false;
        _gl.UniformBlockBinding(p.Handle, idx, bindingPoint);
        return true;
    }

    private void UpdateWebGL2ObjectMatrix(string name, in Float4x4 matrix)
    {
        if (name == "xengine_ObjectToWorld")
        {
            _webGL2ObjectData.xengine_ObjectToWorld = matrix;
            _webGL2ObjectDirty = true;
        }
        else if (name == "xengine_WorldToObject")
        {
            _webGL2ObjectData.xengine_WorldToObject = matrix;
            _webGL2ObjectDirty = true;
        }
        else if (name == "xengine_PrevObjectToWorld")
        {
            _webGL2ObjectData.xengine_PrevObjectToWorld = matrix;
            _webGL2ObjectDirty = true;
        }
    }

    /// <summary>
    /// Fast path when program, globals, material, instance, and direct textures are unchanged:
    /// uploads only <c>ObjectUniforms</c> when its transform matrices changed.
    /// </summary>
    private void BindWebGL2ObjectBlockOnly(in WebGL2ProgramUboLayout layout)
    {
        if (!layout.HasObjectUniforms)
            return;
        EnsureUbo(ref _webGL2ObjectUbo, _webGL2ObjectBytes.Length);
        if (_webGL2ObjectDirty)
        {
            MemoryMarshal.Write(_webGL2ObjectBytes.AsSpan(0, 352), in _webGL2ObjectData);
            UploadUbo(_webGL2ObjectUbo, _webGL2ObjectBytes, 352);
            _webGL2ObjectDirty = false;
        }
        BindWebGL2UboSlot(1u, _webGL2ObjectUbo);
    }

    private void BindWebGL2SlangUniformBlocks(in WebGL2ProgramUboLayout layout)
    {
        if (!layout.HasAnySlangBlock)
            return;

        if (layout.HasObjectUniforms)
        {
            EnsureUbo(ref _webGL2ObjectUbo, _webGL2ObjectBytes.Length);
            if (_webGL2ObjectDirty)
            {
                MemoryMarshal.Write(_webGL2ObjectBytes.AsSpan(0, 352), in _webGL2ObjectData);
                UploadUbo(_webGL2ObjectUbo, _webGL2ObjectBytes, 352);
                _webGL2ObjectDirty = false;
            }
            BindWebGL2UboSlot(1u, _webGL2ObjectUbo);
        }

        switch (layout.MaterialBlock)
        {
            case WebGL2MaterialBlockKind.Reflected:
                if (_boundProgram?.WebGL2MaterialBlock is { } block)
                {
                    EnsureUbo(ref _webGL2ReflectedUbo, _webGL2ReflectedBytes.Length);
                    GenericMaterialUniformPacking.Pack(block.Plan, _boundProperties, _boundShader,
                        _webGL2ReflectedBytes.AsSpan(0, block.Size));
                    UploadUbo(_webGL2ReflectedUbo, _webGL2ReflectedBytes, block.Size);
                    BindWebGL2UboSlot(2u, _webGL2ReflectedUbo);
                }
                break;

            case WebGL2MaterialBlockKind.DefaultUI:
                EnsureUbo(ref _webGL2DefaultUiUbo, _webGL2DefaultUiBytes.Length);
                PackWebGL2DefaultUiBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2DefaultUiUbo, _webGL2DefaultUiBytes, 256);
                BindWebGL2UboSlot(2u, _webGL2DefaultUiUbo);
                return;

            case WebGL2MaterialBlockKind.DefaultText:
                EnsureUbo(ref _webGL2DefaultUiUbo, _webGL2DefaultUiBytes.Length);
                PackWebGL2DefaultTextBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2DefaultUiUbo, _webGL2DefaultUiBytes, 320);
                BindWebGL2UboSlot(2u, _webGL2DefaultUiUbo);
                return;

            case WebGL2MaterialBlockKind.Sprite:
                EnsureUbo(ref _webGL2SpriteUbo, _webGL2SpriteBytes.Length);
                PackWebGL2SpriteBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2SpriteUbo, _webGL2SpriteBytes, 64);
                BindWebGL2UboSlot(2u, _webGL2SpriteUbo);
                break;

            case WebGL2MaterialBlockKind.StandardSurface:
                EnsureUbo(ref _webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes.Length);
                PackWebGL2StandardSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes, 128);
                BindWebGL2UboSlot(2u, _webGL2StandardSurfaceUbo);
                break;

            case WebGL2MaterialBlockKind.UnlitSurface:
                EnsureUbo(ref _webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes.Length);
                PackWebGL2UnlitSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes, 48);
                BindWebGL2UboSlot(2u, _webGL2UnlitSurfaceUbo);
                break;

            case WebGL2MaterialBlockKind.Blit:
                EnsureUbo(ref _webGL2BlitUbo, _webGL2BlitBytes.Length);
                PackWebGL2BlitBytes(_boundProperties, _boundInstanceProperties);
                UploadUbo(_webGL2BlitUbo, _webGL2BlitBytes, 16);
                BindWebGL2UboSlot(2u, _webGL2BlitUbo);
                break;

            case WebGL2MaterialBlockKind.ScreenEffects:
                PackWebGL2ScreenEffectsBytes(_boundProperties, _boundInstanceProperties);
                UploadAuxMatUbo(160);
                break;

            case WebGL2MaterialBlockKind.Tonemapper:
                PackWebGL2TonemapperBytes(_boundProperties, _boundInstanceProperties);
                UploadAuxMatUbo(16);
                break;

            case WebGL2MaterialBlockKind.SpineFill:
                PackWebGL2SpineFillBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(64);
                break;

            case WebGL2MaterialBlockKind.SpineGhost:
                PackWebGL2SpineGhostBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(48);
                break;

            case WebGL2MaterialBlockKind.SpineTintBlack:
                PackWebGL2SpineTintBlackBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(64);
                break;

            case WebGL2MaterialBlockKind.SpineUI:
                PackWebGL2SpineUiBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(144);
                break;

            case WebGL2MaterialBlockKind.SpriteAdditive:
                PackWebGL2SpriteAdditiveBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(48);
                break;

            case WebGL2MaterialBlockKind.SpriteMask:
                Array.Clear(_webGL2AuxMatBytes, 0, 16);
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_AlphaCutoff", 0.5f));
                UploadAuxMatUbo(16);
                break;

            case WebGL2MaterialBlockKind.Light2D:
                PackWebGL2Light2DBytes(_boundProperties, _boundInstanceProperties);
                UploadAuxMatUbo(48);
                break;

            case WebGL2MaterialBlockKind.Particle:
                PackWebGL2ParticleBytes(_boundProperties, _boundInstanceProperties);
                UploadAuxMatUbo(48);
                break;

            case WebGL2MaterialBlockKind.BloomThreshold:
                Array.Clear(_webGL2AuxMatBytes, 0, 16);
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_Threshold", 1f));
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(4, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_SoftKnee", 0.5f));
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(8, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_BloomClamp", 65472f));
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(12, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_FlipY", 0f));
                UploadAuxMatUbo(16);
                break;

            case WebGL2MaterialBlockKind.BloomComposite:
                Array.Clear(_webGL2AuxMatBytes, 0, 32);
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_Intensity", 0.5f));
                BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(4, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_FlipY", 0f));
                Float4 tint = GetColorProp(_boundProperties, _boundInstanceProperties, "_BloomTint", "_BloomTint", Float4.One);
                MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in tint);
                UploadAuxMatUbo(32);
                break;

            case WebGL2MaterialBlockKind.SpriteRefract2D:
                PackWebGL2SpriteRefract2DBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadAuxMatUbo(80);
                break;
        }

        if (layout.HasStandardLighting)
        {
            EnsureUbo(ref _webGL2StandardLightingUbo, _webGL2StandardLightingBytes.Length);
            if (_webGL2LightingGlobalsVersion != _glGlobalsVersion)
            {
                StandardLightingUniformsData lighting = MaterialUniformPacking.PackStandardLighting();
                MemoryMarshal.Write(_webGL2StandardLightingBytes.AsSpan(0, 368), in lighting);
                UploadUbo(_webGL2StandardLightingUbo, _webGL2StandardLightingBytes, 368);
                _webGL2LightingGlobalsVersion = _glGlobalsVersion;
            }
            BindWebGL2UboSlot(3u, _webGL2StandardLightingUbo);
        }

        if (layout.HasStandardProbes)
        {
            EnsureUbo(ref _webGL2StandardProbesUbo, _webGL2StandardProbesBytes.Length);
            if (_webGL2ProbesGlobalsVersion != _glGlobalsVersion)
            {
                StandardReflectionProbesUniformsData probes = MaterialUniformPacking.PackStandardReflectionProbes();
                MemoryMarshal.Write(_webGL2StandardProbesBytes.AsSpan(0, 112), in probes);
                UploadUbo(_webGL2StandardProbesUbo, _webGL2StandardProbesBytes, 112);
                _webGL2ProbesGlobalsVersion = _glGlobalsVersion;
            }
            BindWebGL2UboSlot(5u, _webGL2StandardProbesUbo);
        }

        if (layout.HasStandardCookies)
        {
            EnsureUbo(ref _webGL2StandardCookiesUbo, _webGL2StandardCookiesBytes.Length);
            if (_webGL2CookiesGlobalsVersion != _glGlobalsVersion)
            {
                StandardLightCookiesUniformsData cookies = MaterialUniformPacking.PackStandardLightCookies();
                MemoryMarshal.Write(_webGL2StandardCookiesBytes.AsSpan(0, 80), in cookies);
                UploadUbo(_webGL2StandardCookiesUbo, _webGL2StandardCookiesBytes, 80);
                _webGL2CookiesGlobalsVersion = _glGlobalsVersion;
            }
            BindWebGL2UboSlot(6u, _webGL2StandardCookiesUbo);
        }

        // StandardShadows stays zeroed (_ShadowParams0.x = 0 -> shadowFactor = 1.0) on WebGL2 until
        // the GL [-1,1] shadow depth path is unified with the modern [0,1] StandardShadowSampling pass.
        if (layout.HasStandardShadows)
        {
            EnsureUbo(ref _webGL2FallbackMatUbo, _webGL2FallbackMatBytes.Length);
            BindWebGL2UboSlot(4u, _webGL2FallbackMatUbo);
        }
    }

    private void UploadAuxMatUbo(int byteCount)
    {
        EnsureUbo(ref _webGL2AuxMatUbo, _webGL2AuxMatBytes.Length);
        UploadUbo(_webGL2AuxMatUbo, _webGL2AuxMatBytes, byteCount);
        BindWebGL2UboSlot(2u, _webGL2AuxMatUbo);
    }

    private float ResolveWebGL2SrgbDecode(string texName, PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        float decode = TextureSamplingMetadata.Resolve(texName, matProps, shader, instProps);
        for (int i = 0; i < _pendingDirectTextures.Count; i++)
        {
            if (_pendingDirectTextures[i].name == texName)
                decode = _pendingDirectTextures[i].decode;
        }
        return decode;
    }

    private void PackWebGL2StandardSurfaceBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        StandardSurfaceMaterialUniformsData packed = MaterialUniformPacking.PackStandardSurface(matProps, shader);
        if (packed.Standard._Tiling == Float2.Zero)
            packed.Standard._Tiling = Float2.One;

        // Support legacy `_Color` alias when `_MainColor` was not explicitly set on the material.
        bool hasExplicitMainColor = HasColorProp(matProps, "_MainColor") || HasColorProp(instProps, "_MainColor");
        if (!hasExplicitMainColor && TryGetColorProp(matProps, "_Color", out Float4 legacyColor))
            packed.Standard._MainColor = legacyColor;

        if (instProps != null)
        {
            if (TryGetColorProp(instProps, "_MainColor", out Float4 ic) ||
                TryGetColorProp(instProps, "_Color", out ic))
            {
                packed.Standard._MainColor = ic;
            }
            if (instProps._vectors2.TryGetValue("_Tiling", out Float2 it))
                packed.Standard._Tiling = it;
            if (instProps._vectors2.TryGetValue("_Offset", out Float2 io))
                packed.Standard._Offset = io;
            if (instProps._floats.TryGetValue("_EmissionIntensity", out float iem))
                packed.Standard._EmissionIntensity = iem;
            if (instProps._floats.TryGetValue("_AlphaCutoff", out float iac))
                packed.Standard._AlphaCutoff = iac;
        }

        packed.Standard._MainTex_SrgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);
        packed.Standard._EmissionTex_SrgbDecode = ResolveWebGL2SrgbDecode("_EmissionTex", matProps, instProps, shader);

        Array.Clear(_webGL2StandardSurfaceBytes);
        MemoryMarshal.Write(_webGL2StandardSurfaceBytes.AsSpan(0, 112), in packed);
    }

    private void PackWebGL2UnlitSurfaceBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        UnlitSurfaceMaterialUniformsData packed = MaterialUniformPacking.PackUnlitSurface(matProps, shader);
        if (packed._Tiling == Float2.Zero)
            packed._Tiling = Float2.One;

        bool hasExplicitMainColor = HasColorProp(matProps, "_MainColor") || HasColorProp(instProps, "_MainColor");
        if (!hasExplicitMainColor && TryGetColorProp(matProps, "_Color", out Float4 legacyColor))
            packed._MainColor = legacyColor;

        if (instProps != null)
        {
            if (TryGetColorProp(instProps, "_MainColor", out Float4 ic) ||
                TryGetColorProp(instProps, "_Color", out ic))
            {
                packed._MainColor = ic;
            }
            if (instProps._vectors2.TryGetValue("_Tiling", out Float2 it))
                packed._Tiling = it;
            if (instProps._vectors2.TryGetValue("_Offset", out Float2 io))
                packed._Offset = io;
        }

        Array.Clear(_webGL2UnlitSurfaceBytes);
        MemoryMarshal.Write(_webGL2UnlitSurfaceBytes.AsSpan(0, 48), in packed);
    }

    private void PackWebGL2SpriteBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2SpriteBytes);
        MemoryMarshal.Write(_webGL2SpriteBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2SpriteBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2SpriteBytes.AsSpan(16, 16), in color);
        BitConverter.TryWriteBytes(_webGL2SpriteBytes.AsSpan(32, 4), srgbDecode);
    }

    private void PackWebGL2BlitBytes(PropertyState? matProps, PropertyState? instProps)
    {
        float flipY = GetFloatProp(matProps, instProps, "_FlipY", 0f);
        float encodeSrgb = GetFloatProp(matProps, instProps, "_EncodeSrgb", 0f);
        float forceOpaqueAlpha = GetFloatProp(matProps, instProps, "_ForceOpaqueAlpha", 0f);
        float decodeSrgb = GetFloatProp(matProps, instProps, "_DecodeSrgb", 0f);

        BitConverter.TryWriteBytes(_webGL2BlitBytes.AsSpan(0, 4), flipY);
        BitConverter.TryWriteBytes(_webGL2BlitBytes.AsSpan(4, 4), encodeSrgb);
        BitConverter.TryWriteBytes(_webGL2BlitBytes.AsSpan(8, 4), forceOpaqueAlpha);
        BitConverter.TryWriteBytes(_webGL2BlitBytes.AsSpan(12, 4), decodeSrgb);
    }

    private void PackWebGL2ScreenEffectsBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Float4 radial = GetVec4Prop(matProps, instProps, "_RadialBlurParams", new Float4(0.5f, 0.5f, 1f, 0f));
        Float4 flash = GetVec4Prop(matProps, instProps, "_ScreenFlashColor", new Float4(1f, 1f, 1f, 0f));
        Float4 fade = GetVec4Prop(matProps, instProps, "_ScreenFadeParams", Float4.Zero);
        Float4 bcgParams = GetVec4Prop(matProps, instProps, "_BcgParams", new Float4(1f, 1f, 1f, 0f));
        Float4 bcgCoeffs = GetVec4Prop(matProps, instProps, "_BcgCoeffs", new Float4(0.5f, 0.5f, 0.5f, 0f));
        Float4 photo = GetVec4Prop(matProps, instProps, "_PhotoFilterParams", new Float4(1f, 1f, 1f, 0f));
        Float4 glitch = GetVec4Prop(matProps, instProps, "_GlitchParams", new Float4(0f, 0f, 24f, 0f));
        Float4 displace = GetVec4Prop(matProps, instProps, "_GlitchDisplace", new Float4(0.02f, -0.02f, 0.01f, 0f));
        Float4 twirl = GetVec4Prop(matProps, instProps, "_TwirlParams", new Float4(0.5f, 0.5f, 0f, 0f));
        Float4 twirlRadius = GetVec4Prop(matProps, instProps, "_TwirlRadius", new Float4(0.35f, 0.35f, 0f, 0f));

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 16), in radial);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in flash);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 16), in fade);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(48, 16), in bcgParams);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(64, 16), in bcgCoeffs);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(80, 16), in photo);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(96, 16), in glitch);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(112, 16), in displace);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(128, 16), in twirl);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(144, 16), in twirlRadius);
    }

    private void PackWebGL2TonemapperBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Array.Clear(_webGL2AuxMatBytes);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(matProps, instProps, "Contrast", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(4, 4), GetFloatProp(matProps, instProps, "Saturation", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(8, 4), GetFloatProp(matProps, instProps, "_FlipY", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(12, 4), GetFloatProp(matProps, instProps, "_ForceOpaqueAlpha", 0f));
    }

    private void PackWebGL2SpineFillBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        Float4 fillColor = GetColorProp(matProps, instProps, "_FillColor", "_FillColor", Float4.One);
        float fillPhase = GetFloatProp(matProps, instProps, "_FillPhase", 0f);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 16), in fillColor);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(48, 4), fillPhase);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(52, 4), srgbDecode);
    }

    private void PackWebGL2SpineGhostBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float textureFade = GetFloatProp(matProps, instProps, "_TextureFade", 0.5f);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(32, 4), textureFade);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(36, 4), srgbDecode);
    }

    private void PackWebGL2SpineTintBlackBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        Float4 black = GetColorProp(matProps, instProps, "_Black", "_Black", Float4.Zero);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 16), in black);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(48, 4), srgbDecode);
    }

    private void PackWebGL2SpineUiBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        Float4x4 clipToLocal = GetMatrixProp(matProps, instProps, "_ClipToLocal", Float4x4.Identity);
        Float4 clipRect = GetVec4Prop(matProps, instProps, "_ClipRect", Float4.Zero);
        float clipRadius = GetFloatProp(matProps, instProps, "_ClipRadius", 0f);
        float clipSoftness = GetFloatProp(matProps, instProps, "_ClipSoftness", 0f);
        float clipEnable = GetFloatProp(matProps, instProps, "_ClipEnable", 0f);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);
        float grayscale = GetFloatProp(matProps, instProps, "_Grayscale", 0f);
        float alphaClip = GetFloatProp(matProps, instProps, "_AlphaClip", 0f);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 64), in clipToLocal);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(96, 16), in clipRect);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(112, 4), clipRadius);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(116, 4), clipSoftness);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(120, 4), clipEnable);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(124, 4), srgbDecode);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(128, 4), grayscale);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(132, 4), alphaClip);
    }

    private void PackWebGL2SpriteAdditiveBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float intensity = GetFloatProp(matProps, instProps, "_Intensity", 1f);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(32, 4), intensity);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(36, 4), srgbDecode);
    }

    private void PackWebGL2Light2DBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        Float4 cookieRect = GetVec4Prop(matProps, instProps, "_CookieUvRect", new Float4(0f, 0f, 1f, 1f));

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 16), in cookieRect);
    }

    private void PackWebGL2ParticleBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float soft = GetFloatProp(matProps, instProps, "_SoftParticlesFactor", 1f);
        float velScale = GetFloatProp(matProps, instProps, "_VelocityScale", 1f);
        float lenScale = GetFloatProp(matProps, instProps, "_LengthScale", 1f);
        float alphaClip = GetFloatProp(matProps, instProps, "_AlphaClip", 0f);
        float cutoff = GetFloatProp(matProps, instProps, "_Cutoff", 0.5f);
        Float4 surfaceOpts = new(0f, alphaClip, 0f, cutoff);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 16), in color);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(16, 4), soft);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(20, 4), velScale);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(24, 4), lenScale);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(32, 16), in surfaceOpts);
    }

    private void PackWebGL2SpriteRefract2DBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);

        Array.Clear(_webGL2AuxMatBytes);
        MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(0, 16), in color);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(16, 4), GetFloatProp(matProps, instProps, "_MainTexScrollX", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(20, 4), GetFloatProp(matProps, instProps, "_MainTexScrollY", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(24, 4), GetFloatProp(matProps, instProps, "_MainTexScaleX", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(28, 4), GetFloatProp(matProps, instProps, "_MainTexScaleY", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(32, 4), GetFloatProp(matProps, instProps, "_Refraction", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(36, 4), GetFloatProp(matProps, instProps, "_LitAmount", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(40, 4), srgbDecode);
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(48, 4), GetFloatProp(matProps, instProps, "_DispScrollSpeedX1", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(52, 4), GetFloatProp(matProps, instProps, "_DispScrollSpeedY1", 0f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(56, 4), GetFloatProp(matProps, instProps, "_DistortionScaleX", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(60, 4), GetFloatProp(matProps, instProps, "_DistortionScaleY", 1f));
        BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(64, 4), GetFloatProp(matProps, instProps, "_DistortionPower", 0f));
    }

    private void PackWebGL2DefaultTextBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        DefaultUIMaterialUniformsData packed = MaterialUniformPacking.PackDefaultUI(matProps, shader);
        Float2 tiling = packed._Tiling == Float2.Zero ? Float2.One : packed._Tiling;
        Float2 offset = packed._Offset;
        Float4 color = packed._MainColor;
        Float4x4 clipToLocal = packed._ClipToLocal;
        Float4 clipRect = packed._ClipRect;
        float clipRadius = packed._ClipRadius;
        float clipSoftness = packed._ClipSoftness;
        float clipEnable = packed._ClipEnable;
        float alphaClip = GetFloatProp(matProps, instProps, "_AlphaClip", 0f);
        Float4x4 clipToLocal2 = GetMatrixProp(matProps, instProps, "_ClipToLocal2", Float4x4.Identity);
        Float4 clipRect2 = GetVec4Prop(matProps, instProps, "_ClipRect2", Float4.Zero);
        float clipRadius2 = GetFloatProp(matProps, instProps, "_ClipRadius2", 0f);
        float clipSoftness2 = GetFloatProp(matProps, instProps, "_ClipSoftness2", 0f);
        float clipEnable2 = GetFloatProp(matProps, instProps, "_ClipEnable2", 0f);
        Float4 outlineColor = GetColorProp(matProps, instProps, "_OutlineColor", "_OutlineColor", Float4.Zero);
        Float4 underlayColor = GetColorProp(matProps, instProps, "_UnderlayColor", "_UnderlayColor", Float4.Zero);
        Float4 glowColor = GetColorProp(matProps, instProps, "_GlowColor", "_GlowColor", Float4.Zero);
        Float2 underlayOffset = GetVec2Prop(matProps, instProps, "_UnderlayOffset", Float2.Zero);
        float outlineWidth = GetFloatProp(matProps, instProps, "_OutlineWidth", 0f);
        float underlaySoftness = GetFloatProp(matProps, instProps, "_UnderlaySoftness", 0f);
        float glowPower = GetFloatProp(matProps, instProps, "_GlowPower", 0f);

        if (instProps != null)
        {
            if (TryGetColorProp(instProps, "_MainColor", out Float4 ic)) color = ic;
            if (instProps._vectors2.TryGetValue("_Tiling", out Float2 it)) tiling = it;
            if (instProps._vectors2.TryGetValue("_Offset", out Float2 io)) offset = io;
            if (instProps._matrices.TryGetValue("_ClipToLocal", out Float4x4 im)) clipToLocal = im;
            if (instProps._vectors4.TryGetValue("_ClipRect", out Float4 ir)) clipRect = ir;
            if (instProps._floats.TryGetValue("_ClipRadius", out float irad)) clipRadius = irad;
            if (instProps._floats.TryGetValue("_ClipSoftness", out float isoft)) clipSoftness = isoft;
            if (instProps._floats.TryGetValue("_ClipEnable", out float ien)) clipEnable = ien;
        }

        // Exact GLSL ES 3.00 std140 layout of Default/DefaultText DefaultUIMaterial (320 B).
        Array.Clear(_webGL2DefaultUiBytes);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(32, 64), in clipToLocal);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(96, 16), in clipRect);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(112, 4), clipRadius);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(116, 4), clipSoftness);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(120, 4), clipEnable);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(124, 4), alphaClip);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(128, 64), in clipToLocal2);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(192, 16), in clipRect2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(208, 4), clipRadius2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(212, 4), clipSoftness2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(216, 4), clipEnable2);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(224, 16), in outlineColor);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(240, 16), in underlayColor);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(256, 16), in glowColor);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(272, 8), in underlayOffset);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(280, 4), outlineWidth);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(284, 4), underlaySoftness);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(288, 4), glowPower);
    }

    private void PackWebGL2DefaultUiBytes(PropertyState? matProps, PropertyState? instProps, Resources.Shader? shader)
    {
        DefaultUIMaterialUniformsData packed = MaterialUniformPacking.PackDefaultUI(matProps, shader);
        Float2 tiling = packed._Tiling == Float2.Zero ? Float2.One : packed._Tiling;
        Float2 offset = packed._Offset;
        Float4 color = packed._MainColor;
        Float4x4 clipToLocal = packed._ClipToLocal;
        Float4 clipRect = packed._ClipRect;
        float clipRadius = packed._ClipRadius;
        float clipSoftness = packed._ClipSoftness;
        float clipEnable = packed._ClipEnable;
        float srgbDecode = ResolveWebGL2SrgbDecode("_MainTex", matProps, instProps, shader);
        Float4x4 clipToLocal2 = GetMatrixProp(matProps, instProps, "_ClipToLocal2", Float4x4.Identity);
        Float4 clipRect2 = GetVec4Prop(matProps, instProps, "_ClipRect2", Float4.Zero);
        float clipRadius2 = GetFloatProp(matProps, instProps, "_ClipRadius2", 0f);
        float clipSoftness2 = GetFloatProp(matProps, instProps, "_ClipSoftness2", 0f);
        float clipEnable2 = GetFloatProp(matProps, instProps, "_ClipEnable2", 0f);
        float grayscale = GetFloatProp(matProps, instProps, "_Grayscale", 0f);
        float alphaClip = GetFloatProp(matProps, instProps, "_AlphaClip", 0f);

        if (instProps != null)
        {
            if (TryGetColorProp(instProps, "_MainColor", out Float4 ic))
                color = ic;
            if (instProps._vectors2.TryGetValue("_Tiling", out Float2 it))
                tiling = it;
            if (instProps._vectors2.TryGetValue("_Offset", out Float2 io))
                offset = io;
            if (instProps._matrices.TryGetValue("_ClipToLocal", out Float4x4 im))
                clipToLocal = im;
            if (instProps._vectors4.TryGetValue("_ClipRect", out Float4 ir))
                clipRect = ir;
            if (instProps._floats.TryGetValue("_ClipRadius", out float irad))
                clipRadius = irad;
            if (instProps._floats.TryGetValue("_ClipSoftness", out float isoft))
                clipSoftness = isoft;
            if (instProps._floats.TryGetValue("_ClipEnable", out float ien))
                clipEnable = ien;
        }

        // Exact GLSL ES 3.00 std140 layout of block_SLANG_ParameterGroup_DefaultUIMaterial_0 (256 B).
        Array.Clear(_webGL2DefaultUiBytes);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(16, 16), in color);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(32, 64), in clipToLocal);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(96, 16), in clipRect);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(112, 4), clipRadius);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(116, 4), clipSoftness);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(120, 4), clipEnable);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(124, 4), srgbDecode);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(128, 64), in clipToLocal2);
        MemoryMarshal.Write(_webGL2DefaultUiBytes.AsSpan(192, 16), in clipRect2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(208, 4), clipRadius2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(212, 4), clipSoftness2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(216, 4), clipEnable2);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(220, 4), grayscale);
        BitConverter.TryWriteBytes(_webGL2DefaultUiBytes.AsSpan(224, 4), alphaClip);
    }

    private static bool HasColorProp(PropertyState? props, string name) =>
        props != null && (props._vectors4.ContainsKey(name) || props._colors.ContainsKey(name));

    private static bool TryGetColorProp(PropertyState? props, string name, out Float4 value)
    {
        if (props != null)
        {
            if (props._vectors4.TryGetValue(name, out value))
                return true;
            if (props._colors.TryGetValue(name, out Color c))
            {
                value = new Float4((float)c.R, (float)c.G, (float)c.B, (float)c.A);
                return true;
            }
        }
        value = default;
        return false;
    }

    private static Float4 GetColorProp(PropertyState? matProps, PropertyState? instProps, string primary, string secondary, Float4 fallback)
    {
        if (TryGetColorProp(instProps, primary, out Float4 ic1)) return ic1;
        if (secondary != primary && TryGetColorProp(instProps, secondary, out Float4 ic2)) return ic2;
        if (TryGetColorProp(matProps, primary, out Float4 mc1)) return mc1;
        if (secondary != primary && TryGetColorProp(matProps, secondary, out Float4 mc2)) return mc2;
        return fallback;
    }

    private static Float2 GetVec2Prop(PropertyState? matProps, PropertyState? instProps, string name, Float2 fallback)
    {
        if (instProps != null && instProps._vectors2.TryGetValue(name, out Float2 iv)) return iv;
        if (matProps != null && matProps._vectors2.TryGetValue(name, out Float2 mv)) return mv;
        return fallback;
    }

    private static float GetFloatProp(PropertyState? matProps, PropertyState? instProps, string name, float fallback)
    {
        if (instProps != null && instProps._floats.TryGetValue(name, out float iv)) return iv;
        if (matProps != null && matProps._floats.TryGetValue(name, out float mv)) return mv;
        return fallback;
    }

    private static Float4 GetVec4Prop(PropertyState? matProps, PropertyState? instProps, string name, Float4 fallback)
    {
        if (instProps != null && instProps._vectors4.TryGetValue(name, out Float4 iv)) return iv;
        if (matProps != null && matProps._vectors4.TryGetValue(name, out Float4 mv)) return mv;
        return fallback;
    }

    private static Float4x4 GetMatrixProp(PropertyState? matProps, PropertyState? instProps, string name, Float4x4 fallback)
    {
        if (instProps != null && instProps._matrices.TryGetValue(name, out Float4x4 iv)) return iv;
        if (matProps != null && matProps._matrices.TryGetValue(name, out Float4x4 mv)) return mv;
        return fallback;
    }

    private unsafe void EnsureUbo(ref uint handle, int sizeBytes)
    {
        if (handle != 0)
            return;
        handle = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.UniformBuffer, handle);
        _gl.BufferData(BufferTargetARB.UniformBuffer, (nuint)sizeBytes, null, BufferUsageARB.DynamicDraw);
    }

    private unsafe void UploadUbo(uint handle, byte[] data, int byteLength)
    {
        _gl.BindBuffer(BufferTargetARB.UniformBuffer, handle);
        fixed (byte* ptr = data)
            _gl.BufferSubData(BufferTargetARB.UniformBuffer, 0, (nuint)byteLength, ptr);
    }

    private void DisposeWebGL2Ubos()
    {
        if (_webGL2ObjectUbo != 0) { _gl.DeleteBuffer(_webGL2ObjectUbo); _webGL2ObjectUbo = 0; }
        if (_webGL2DefaultUiUbo != 0) { _gl.DeleteBuffer(_webGL2DefaultUiUbo); _webGL2DefaultUiUbo = 0; }
        if (_webGL2StandardSurfaceUbo != 0) { _gl.DeleteBuffer(_webGL2StandardSurfaceUbo); _webGL2StandardSurfaceUbo = 0; }
        if (_webGL2StandardLightingUbo != 0) { _gl.DeleteBuffer(_webGL2StandardLightingUbo); _webGL2StandardLightingUbo = 0; }
        if (_webGL2StandardProbesUbo != 0) { _gl.DeleteBuffer(_webGL2StandardProbesUbo); _webGL2StandardProbesUbo = 0; }
        if (_webGL2StandardCookiesUbo != 0) { _gl.DeleteBuffer(_webGL2StandardCookiesUbo); _webGL2StandardCookiesUbo = 0; }
        if (_webGL2UnlitSurfaceUbo != 0) { _gl.DeleteBuffer(_webGL2UnlitSurfaceUbo); _webGL2UnlitSurfaceUbo = 0; }
        if (_webGL2SpriteUbo != 0) { _gl.DeleteBuffer(_webGL2SpriteUbo); _webGL2SpriteUbo = 0; }
        if (_webGL2BlitUbo != 0) { _gl.DeleteBuffer(_webGL2BlitUbo); _webGL2BlitUbo = 0; }
        if (_webGL2AuxMatUbo != 0) { _gl.DeleteBuffer(_webGL2AuxMatUbo); _webGL2AuxMatUbo = 0; }
        if (_webGL2FallbackMatUbo != 0) { _gl.DeleteBuffer(_webGL2FallbackMatUbo); _webGL2FallbackMatUbo = 0; }
        if (_webGL2ReflectedUbo != 0) { _gl.DeleteBuffer(_webGL2ReflectedUbo); _webGL2ReflectedUbo = 0; }
        _webGL2ProgramLayouts.Clear();
        Array.Clear(_webGL2BoundUboSlots);
        _webGL2LightingGlobalsVersion = -1;
        _webGL2ProbesGlobalsVersion = -1;
        _webGL2CookiesGlobalsVersion = -1;
    }
}
