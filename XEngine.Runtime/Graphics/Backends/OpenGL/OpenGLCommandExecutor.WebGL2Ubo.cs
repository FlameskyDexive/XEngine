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
    private readonly Dictionary<uint, bool> _webGL2DefaultTextLayoutCache = new();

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

    private void BindWebGL2SlangUniformBlocks()
    {
        GraphicsProgram? p = _boundProgram;
        if (p == null)
            return;

        uint objIdx = _propertyApply.BlockIndexOf(p, "ObjectUniforms");
        if (objIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2ObjectUbo, _webGL2ObjectBytes.Length);
            if (_webGL2ObjectDirty)
            {
                MemoryMarshal.Write(_webGL2ObjectBytes.AsSpan(0, 352), in _webGL2ObjectData);
                UploadUbo(_webGL2ObjectUbo, _webGL2ObjectBytes);
                _webGL2ObjectDirty = false;
            }
            _gl.UniformBlockBinding(p.Handle, objIdx, 1u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 1u, _webGL2ObjectUbo);
        }

        uint uiIdx = _propertyApply.BlockIndexOf(p, "DefaultUIMaterial");
        if (uiIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2DefaultUiUbo, _webGL2DefaultUiBytes.Length);
            if (IsDefaultTextLayout(p, uiIdx))
                PackWebGL2DefaultTextBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            else
                PackWebGL2DefaultUiBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadUbo(_webGL2DefaultUiUbo, _webGL2DefaultUiBytes);
            _gl.UniformBlockBinding(p.Handle, uiIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2DefaultUiUbo);
            return;
        }

        uint stdSurfIdx = _propertyApply.BlockIndexOf(p, "StandardSurfaceMaterial");
        if (stdSurfIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes.Length);
            PackWebGL2StandardSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadUbo(_webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes);
            _gl.UniformBlockBinding(p.Handle, stdSurfIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2StandardSurfaceUbo);
        }
        else
        {
            uint stdMatIdx = _propertyApply.BlockIndexOf(p, "StandardMaterial");
            if (stdMatIdx != 0xFFFFFFFFu)
            {
                EnsureUbo(ref _webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes.Length);
                PackWebGL2StandardSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes);
                _gl.UniformBlockBinding(p.Handle, stdMatIdx, 2u);
                _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2StandardSurfaceUbo);
            }
        }

        uint stdLightIdx = _propertyApply.BlockIndexOf(p, "StandardLighting");
        if (stdLightIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2StandardLightingUbo, _webGL2StandardLightingBytes.Length);
            StandardLightingUniformsData lighting = MaterialUniformPacking.PackStandardLighting();
            MemoryMarshal.Write(_webGL2StandardLightingBytes.AsSpan(0, 368), in lighting);
            UploadUbo(_webGL2StandardLightingUbo, _webGL2StandardLightingBytes);
            _gl.UniformBlockBinding(p.Handle, stdLightIdx, 3u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 3u, _webGL2StandardLightingUbo);
        }

        uint probesIdx = _propertyApply.BlockIndexOf(p, "StandardReflectionProbes");
        if (probesIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2StandardProbesUbo, _webGL2StandardProbesBytes.Length);
            StandardReflectionProbesUniformsData probes = MaterialUniformPacking.PackStandardReflectionProbes();
            MemoryMarshal.Write(_webGL2StandardProbesBytes.AsSpan(0, 112), in probes);
            UploadUbo(_webGL2StandardProbesUbo, _webGL2StandardProbesBytes);
            _gl.UniformBlockBinding(p.Handle, probesIdx, 5u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 5u, _webGL2StandardProbesUbo);
        }

        uint cookiesIdx = _propertyApply.BlockIndexOf(p, "StandardLightCookies");
        if (cookiesIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2StandardCookiesUbo, _webGL2StandardCookiesBytes.Length);
            StandardLightCookiesUniformsData cookies = MaterialUniformPacking.PackStandardLightCookies();
            MemoryMarshal.Write(_webGL2StandardCookiesBytes.AsSpan(0, 80), in cookies);
            UploadUbo(_webGL2StandardCookiesUbo, _webGL2StandardCookiesBytes);
            _gl.UniformBlockBinding(p.Handle, cookiesIdx, 6u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 6u, _webGL2StandardCookiesUbo);
        }

        uint unlitSurfIdx = _propertyApply.BlockIndexOf(p, "UnlitSurfaceMaterial");
        if (unlitSurfIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes.Length);
            PackWebGL2UnlitSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadUbo(_webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes);
            _gl.UniformBlockBinding(p.Handle, unlitSurfIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2UnlitSurfaceUbo);
        }
        else
        {
            uint unlitMatIdx = _propertyApply.BlockIndexOf(p, "UnlitMaterial");
            if (unlitMatIdx != 0xFFFFFFFFu)
            {
                EnsureUbo(ref _webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes.Length);
                PackWebGL2UnlitSurfaceBytes(_boundProperties, _boundInstanceProperties, _boundShader);
                UploadUbo(_webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes);
                _gl.UniformBlockBinding(p.Handle, unlitMatIdx, 2u);
                _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2UnlitSurfaceUbo);
            }
        }

        uint spriteIdx = _propertyApply.BlockIndexOf(p, "SpriteMaterial");
        if (spriteIdx == 0xFFFFFFFFu)
            spriteIdx = _propertyApply.BlockIndexOf(p, "SpineMaterial");
        if (spriteIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2SpriteUbo, _webGL2SpriteBytes.Length);
            PackWebGL2SpriteBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadUbo(_webGL2SpriteUbo, _webGL2SpriteBytes);
            _gl.UniformBlockBinding(p.Handle, spriteIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2SpriteUbo);
        }

        uint blitIdx = _propertyApply.BlockIndexOf(p, "BlitMaterial");
        if (blitIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2BlitUbo, _webGL2BlitBytes.Length);
            PackWebGL2BlitBytes(_boundProperties, _boundInstanceProperties);
            UploadUbo(_webGL2BlitUbo, _webGL2BlitBytes);
            _gl.UniformBlockBinding(p.Handle, blitIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2BlitUbo);
        }

        BindWebGL2AuxMaterialBlocks(p);

        // StandardShadows stays zeroed (_ShadowParams0.x = 0 -> shadowFactor = 1.0) on WebGL2 until
        // the GL [-1,1] shadow depth path is unified with the modern [0,1] StandardShadowSampling pass.
        BindFallbackBlockIfPresent(p, "StandardShadows", 4u);
    }

    private void BindWebGL2AuxMaterialBlocks(GraphicsProgram p)
    {
        uint idx = _propertyApply.BlockIndexOf(p, "ScreenEffectsPS");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2ScreenEffectsBytes(_boundProperties, _boundInstanceProperties);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "TonemapperPS");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2TonemapperBytes(_boundProperties, _boundInstanceProperties);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpineFillMaterial");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpineFillBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpineGhostMaterial");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpineGhostBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpineTintBlackMaterial");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpineTintBlackBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpineUIMaterial");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpineUiBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpriteAdditiveParams");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpriteAdditiveBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpriteMaskParams");
        if (idx != 0xFFFFFFFFu)
        {
            Array.Clear(_webGL2AuxMatBytes);
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_AlphaCutoff", 0.5f));
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "Light2DParams");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2Light2DBytes(_boundProperties, _boundInstanceProperties);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "ParticleMaterial");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2ParticleBytes(_boundProperties, _boundInstanceProperties);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "BloomThresholdPS");
        if (idx != 0xFFFFFFFFu)
        {
            Array.Clear(_webGL2AuxMatBytes);
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_Threshold", 1f));
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(4, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_SoftKnee", 0.5f));
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(8, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_BloomClamp", 65472f));
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(12, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_FlipY", 0f));
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "BloomCompositePS");
        if (idx != 0xFFFFFFFFu)
        {
            Array.Clear(_webGL2AuxMatBytes);
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(0, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_Intensity", 0.5f));
            BitConverter.TryWriteBytes(_webGL2AuxMatBytes.AsSpan(4, 4), GetFloatProp(_boundProperties, _boundInstanceProperties, "_FlipY", 0f));
            Float4 tint = GetColorProp(_boundProperties, _boundInstanceProperties, "_BloomTint", "_BloomTint", Float4.One);
            MemoryMarshal.Write(_webGL2AuxMatBytes.AsSpan(16, 16), in tint);
            UploadAuxMatUbo(p, idx, 2u);
            return;
        }

        idx = _propertyApply.BlockIndexOf(p, "SpriteRefract2DParams");
        if (idx != 0xFFFFFFFFu)
        {
            PackWebGL2SpriteRefract2DBytes(_boundProperties, _boundInstanceProperties, _boundShader);
            UploadAuxMatUbo(p, idx, 2u);
        }
    }

    private void UploadAuxMatUbo(GraphicsProgram p, uint blockIdx, uint bindingPoint)
    {
        EnsureUbo(ref _webGL2AuxMatUbo, _webGL2AuxMatBytes.Length);
        UploadUbo(_webGL2AuxMatUbo, _webGL2AuxMatBytes);
        _gl.UniformBlockBinding(p.Handle, blockIdx, bindingPoint);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, bindingPoint, _webGL2AuxMatUbo);
    }

    private bool IsDefaultTextLayout(GraphicsProgram p, uint blockIdx)
    {
        if (_webGL2DefaultTextLayoutCache.TryGetValue(p.Handle, out bool cached))
            return cached;
        _gl.GetActiveUniformBlock(p.Handle, blockIdx, UniformBlockPName.DataSize, out int dataSize);
        bool isText = dataSize >= 272;
        _webGL2DefaultTextLayoutCache[p.Handle] = isText;
        return isText;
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

    private void BindFallbackBlockIfPresent(GraphicsProgram p, string name, uint bindingPoint)
    {
        uint idx = _propertyApply.BlockIndexOf(p, name);
        if (idx == 0xFFFFFFFFu)
            return;
        EnsureUbo(ref _webGL2FallbackMatUbo, _webGL2FallbackMatBytes.Length);
        _gl.UniformBlockBinding(p.Handle, idx, bindingPoint);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, bindingPoint, _webGL2FallbackMatUbo);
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

    private unsafe void UploadUbo(uint handle, byte[] data)
    {
        _gl.BindBuffer(BufferTargetARB.UniformBuffer, handle);
        fixed (byte* ptr = data)
            _gl.BufferSubData(BufferTargetARB.UniformBuffer, 0, (nuint)data.Length, ptr);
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
        _webGL2DefaultTextLayoutCache.Clear();
    }
}
