// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using Silk.NET.OpenGL;

using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>
/// WebGL2 executes Slang-compiled HLSL shaders whose per-object and per-material cbuffers
/// (<c>ObjectUniforms</c>, <c>DefaultUIMaterial</c>, etc.) are <c>std140</c> uniform blocks.
/// Desktop OpenGL uses legacy GLSL shaders with loose uniforms, so this partial fills and binds
/// the required WebGL2 UBO slots with zero per-frame allocations.
/// </summary>
internal sealed partial class OpenGLCommandExecutor
{
    private uint _webGL2ObjectUbo;
    private uint _webGL2DefaultUiUbo;
    private uint _webGL2StandardSurfaceUbo;
    private uint _webGL2StandardLightingUbo;
    private uint _webGL2UnlitSurfaceUbo;
    private uint _webGL2FallbackMatUbo;
    private ObjectUniformsData _webGL2ObjectData = ObjectUniformsData.Identity;
    private bool _webGL2ObjectDirty = true;
    private readonly byte[] _webGL2ObjectBytes = new byte[352];
    private readonly byte[] _webGL2DefaultUiBytes = new byte[320];
    private readonly byte[] _webGL2StandardSurfaceBytes = new byte[128];
    private readonly byte[] _webGL2StandardLightingBytes = new byte[368];
    private readonly byte[] _webGL2UnlitSurfaceBytes = new byte[48];
    private readonly byte[] _webGL2FallbackMatBytes = new byte[4096];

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
            bool isTextLayout = IsDefaultTextLayout(p, uiIdx);
            if (isTextLayout)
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
            PackWebGL2StandardSurfaceBytes(_boundProperties, _boundInstanceProperties);
            UploadUbo(_webGL2StandardSurfaceUbo, _webGL2StandardSurfaceBytes);
            _gl.UniformBlockBinding(p.Handle, stdSurfIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2StandardSurfaceUbo);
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

        uint unlitSurfIdx = _propertyApply.BlockIndexOf(p, "UnlitSurfaceMaterial");
        if (unlitSurfIdx != 0xFFFFFFFFu)
        {
            EnsureUbo(ref _webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes.Length);
            PackWebGL2UnlitSurfaceBytes(_boundProperties, _boundInstanceProperties);
            UploadUbo(_webGL2UnlitSurfaceUbo, _webGL2UnlitSurfaceBytes);
            _gl.UniformBlockBinding(p.Handle, unlitSurfIdx, 2u);
            _gl.BindBufferBase(BufferTargetARB.UniformBuffer, 2u, _webGL2UnlitSurfaceUbo);
        }

        // For other Slang material/lighting blocks, bind a zero-initialized UBO large enough for
        // std140 (incl. StandardShadows 2640 B) so WebGL2 never drops draws with GL_INVALID_OPERATION.
        BindFallbackBlockIfPresent(p, "StandardShadows", 4u);
        BindFallbackBlockIfPresent(p, "StandardReflectionProbes", 5u);
        BindFallbackBlockIfPresent(p, "StandardLightCookies", 6u);
        BindFallbackBlockIfPresent(p, "StandardMaterial", 2u);
        BindFallbackBlockIfPresent(p, "BlitMaterial", 2u);
        BindFallbackBlockIfPresent(p, "SpriteMaterial", 2u);
        BindFallbackBlockIfPresent(p, "UnlitMaterial", 2u);
    }

    private void PackWebGL2UnlitSurfaceBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        Array.Clear(_webGL2UnlitSurfaceBytes);
        MemoryMarshal.Write(_webGL2UnlitSurfaceBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2UnlitSurfaceBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2UnlitSurfaceBytes.AsSpan(16, 16), in color);
    }

    private static Float4 GetColorProp(PropertyState? matProps, PropertyState? instProps, string primary, string secondary, Float4 fallback)
    {
        if (instProps != null)
        {
            if (instProps._vectors4.TryGetValue(primary, out Float4 ic1)) return ic1;
            if (instProps._vectors4.TryGetValue(secondary, out Float4 ic2)) return ic2;
        }
        if (matProps != null)
        {
            if (matProps._vectors4.TryGetValue(primary, out Float4 mc1)) return mc1;
            if (matProps._vectors4.TryGetValue(secondary, out Float4 mc2)) return mc2;
        }
        return fallback;
    }

    private bool IsDefaultTextLayout(GraphicsProgram p, uint blockIdx)
    {
        _gl.GetActiveUniformBlock(p.Handle, blockIdx, UniformBlockPName.DataSize, out int dataSize);
        return dataSize >= 272;
    }

    private void PackWebGL2StandardSurfaceBytes(PropertyState? matProps, PropertyState? instProps)
    {
        Float2 tiling = GetVec2Prop(matProps, instProps, "_Tiling", Float2.One);
        if (tiling == Float2.Zero) tiling = Float2.One;
        Float2 offset = GetVec2Prop(matProps, instProps, "_Offset", Float2.Zero);
        Float4 color = GetColorProp(matProps, instProps, "_MainColor", "_Color", Float4.One);
        float emission = GetFloatProp(matProps, instProps, "_EmissionIntensity", 0f);
        float alphaCutoff = GetFloatProp(matProps, instProps, "_AlphaCutoff", 0.5f);
        float srgbDecode = GetFloatProp(matProps, instProps, "_MainTex_SrgbDecode", 0f);
        float emSrgbDecode = GetFloatProp(matProps, instProps, "_EmissionTex_SrgbDecode", 0f);
        float hasEmMap = HasTextureProp(matProps, instProps, "_EmissionTex") ? 1f : 0f;
        float hasNormalMap = HasTextureProp(matProps, instProps, "_NormalTex") ? 1f : 0f;

        Array.Clear(_webGL2StandardSurfaceBytes);
        MemoryMarshal.Write(_webGL2StandardSurfaceBytes.AsSpan(0, 8), in tiling);
        MemoryMarshal.Write(_webGL2StandardSurfaceBytes.AsSpan(8, 8), in offset);
        MemoryMarshal.Write(_webGL2StandardSurfaceBytes.AsSpan(16, 16), in color);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(32, 4), emission);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(36, 4), alphaCutoff);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(64, 4), srgbDecode);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(68, 4), emSrgbDecode);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(104, 4), hasEmMap);
        BitConverter.TryWriteBytes(_webGL2StandardSurfaceBytes.AsSpan(108, 4), hasNormalMap);
    }

    private static bool HasTextureProp(PropertyState? matProps, PropertyState? instProps, string name)
    {
        if (instProps != null && instProps._textures.TryGetValue(name, out var it) && it != null) return true;
        if (matProps != null && matProps._textures.TryGetValue(name, out var mt) && mt != null) return true;
        return false;
    }

    private static Float2 GetVec2Prop(PropertyState? matProps, PropertyState? instProps, string name, Float2 fallback)
    {
        if (instProps != null && instProps._vectors2.TryGetValue(name, out Float2 iv)) return iv;
        if (matProps != null && matProps._vectors2.TryGetValue(name, out Float2 mv)) return mv;
        return fallback;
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
        Float4 outlineColor = GetVec4Prop(matProps, instProps, "_OutlineColor", Float4.Zero);
        Float4 underlayColor = GetVec4Prop(matProps, instProps, "_UnderlayColor", Float4.Zero);
        Float4 glowColor = GetVec4Prop(matProps, instProps, "_GlowColor", Float4.Zero);
        Float2 underlayOffset = GetVec2Prop(matProps, instProps, "_UnderlayOffset", Float2.Zero);
        float outlineWidth = GetFloatProp(matProps, instProps, "_OutlineWidth", 0f);
        float underlaySoftness = GetFloatProp(matProps, instProps, "_UnderlaySoftness", 0f);
        float glowPower = GetFloatProp(matProps, instProps, "_GlowPower", 0f);

        if (instProps != null)
        {
            if (instProps._vectors4.TryGetValue("_MainColor", out Float4 ic)) color = ic;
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

    private void BindFallbackBlockIfPresent(GraphicsProgram p, string name, uint bindingPoint)
    {
        uint idx = _propertyApply.BlockIndexOf(p, name);
        if (idx == 0xFFFFFFFFu)
            return;
        EnsureUbo(ref _webGL2FallbackMatUbo, _webGL2FallbackMatBytes.Length);
        _gl.UniformBlockBinding(p.Handle, idx, bindingPoint);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, bindingPoint, _webGL2FallbackMatUbo);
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
        float srgbDecode = GetFloatProp(matProps, instProps, "_MainTex_SrgbDecode", 0f);
        Float4x4 clipToLocal2 = GetMatrixProp(matProps, instProps, "_ClipToLocal2", Float4x4.Identity);
        Float4 clipRect2 = GetVec4Prop(matProps, instProps, "_ClipRect2", Float4.Zero);
        float clipRadius2 = GetFloatProp(matProps, instProps, "_ClipRadius2", 0f);
        float clipSoftness2 = GetFloatProp(matProps, instProps, "_ClipSoftness2", 0f);
        float clipEnable2 = GetFloatProp(matProps, instProps, "_ClipEnable2", 0f);
        float grayscale = GetFloatProp(matProps, instProps, "_Grayscale", 0f);
        float alphaClip = GetFloatProp(matProps, instProps, "_AlphaClip", 0f);

        if (instProps != null)
        {
            if (instProps._vectors4.TryGetValue("_MainColor", out Float4 ic))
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
        if (_webGL2UnlitSurfaceUbo != 0) { _gl.DeleteBuffer(_webGL2UnlitSurfaceUbo); _webGL2UnlitSurfaceUbo = 0; }
        if (_webGL2FallbackMatUbo != 0) { _gl.DeleteBuffer(_webGL2FallbackMatUbo); _webGL2FallbackMatUbo = 0; }
    }
}
