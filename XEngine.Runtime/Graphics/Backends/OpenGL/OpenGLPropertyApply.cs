// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Silk.NET.OpenGL;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>
/// Bridges between <see cref="PropertyState"/> (engine-side property dictionaries) and
/// the OpenGL uniform/texture/buffer-binding APIs. Every method that touches GL goes
/// through here so the executor stays focused on opcode dispatch.
///
/// Uniform locations are cached per program via the program's own dictionaries; uniform
/// values are cached on <see cref="GraphicsProgram.uniformCache"/> so redundant
/// uploads are skipped at the per-uniform level.
/// </summary>
internal sealed class OpenGLPropertyApply
{
    private readonly GL _gl;

    public OpenGLPropertyApply(GL gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
    }

    // ─────────────────────── Per-uniform cached writes ───────────────────────

    public void SetFloatCached(GraphicsProgram p, string name, float v)
    {
        var cache = p.uniformCache;
        if (cache.floats.TryGetValue(name, out var cv) && cv == v) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.Uniform1(loc, v);
        cache.floats[name] = v;
    }

    public void SetIntCached(GraphicsProgram p, string name, int v)
    {
        var cache = p.uniformCache;
        if (cache.ints.TryGetValue(name, out var cv) && cv == v) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.Uniform1(loc, v);
        cache.ints[name] = v;
    }

    public void SetVec2Cached(GraphicsProgram p, string name, Float2 v)
    {
        var cache = p.uniformCache;
        if (cache.vectors2.TryGetValue(name, out var cv) && cv.Equals(v)) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.Uniform2(loc, v);
        cache.vectors2[name] = v;
    }

    public void SetVec3Cached(GraphicsProgram p, string name, Float3 v)
    {
        var cache = p.uniformCache;
        if (cache.vectors3.TryGetValue(name, out var cv) && cv.Equals(v)) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.Uniform3(loc, v);
        cache.vectors3[name] = v;
    }

    public void SetVec4Cached(GraphicsProgram p, string name, Float4 v)
    {
        var cache = p.uniformCache;
        if (cache.vectors4.TryGetValue(name, out var cv) && cv.Equals(v)) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.Uniform4(loc, v);
        cache.vectors4[name] = v;
    }

    public void SetMatrixCached(GraphicsProgram p, string name, in Float4x4 m)
    {
        // Matrices skip the cache compare (struct is large; comparison cost dwarfs
        // the upload savings). Matches the previous Graphics.SetUniformMatrix behavior.
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.UniformMatrix4(loc, 1u, false, in m.c0.X);
    }

    public void SetMatrixArray(GraphicsProgram p, string name, uint count, ReadOnlySpan<Float4x4> data)
    {
        if (data.Length == 0) return;
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        _gl.UniformMatrix4(loc, count, false, in data[0].c0.X);
    }

    public void BindUniformBuffer(GraphicsProgram p, string name, GraphicsBuffer buf, uint bindingPoint, OpenGLCommandExecutor? exec = null)
    {
        uint blockIdx = BlockIndexOf(p, name);
        if (blockIdx == 0xFFFFFFFFu) return; // not found
        _gl.UniformBlockBinding(p.Handle, blockIdx, bindingPoint);
        _gl.BindBufferBase(BufferTargetARB.UniformBuffer, bindingPoint, buf.Handle);
        exec?.NotifyWebGL2UboSlotBound(bindingPoint, buf.Handle);
    }

    // ─────────────────────── PropertyState walking ───────────────────────

    public void ApplyGlobals(GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        // Global PropertyState statics (set via PropertyState.SetGlobal*).
        WalkFloats(PropertyState.s_globalFloats, p);
        WalkInts(PropertyState.s_globalInts, p);
        WalkVec2(PropertyState.s_globalVectors2, p);
        WalkVec3(PropertyState.s_globalVectors3, p);
        WalkVec4(PropertyState.s_globalVectors4, p);
        WalkColors(PropertyState.s_globalColors, p);
        WalkMatrices(PropertyState.s_globalMatrices, p);
        WalkMatrixArraysNumeric(PropertyState.s_globalMatrixArr, p);
        WalkFloatArrays(PropertyState.s_globalFloatArr, p);
        WalkVec4Arrays(PropertyState.s_globalVector4Arr, p);
        WalkBuffers(PropertyState.s_globalBuffers, PropertyState.s_globalBufferBindings, p, exec);
        WalkGlobalTextures(PropertyState.s_globalTextures, p, exec);
        WalkGlobalTextures3D(PropertyState.s_globalTextures3D, p, exec);
        WalkGlobalTextures2DArray(PropertyState.s_globalTextures2DArray, p, exec);
        WalkGlobalTexturesCube(PropertyState.s_globalTexturesCube, p, exec);
    }

    /// <summary>
    /// Fast path for WebGL2 Slang programs whose scalar/vector/matrix uniforms live exclusively
    /// in std140 UBOs: binds only global UBOs and samplers, skipping all 11 scalar/matrix
    /// ConcurrentDictionary walks and their enumerator allocations.
    /// </summary>
    public void ApplyGlobalTexturesAndBuffers(GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        WalkBuffers(PropertyState.s_globalBuffers, PropertyState.s_globalBufferBindings, p, exec);
        WalkGlobalTextures(PropertyState.s_globalTextures, p, exec);
        WalkGlobalTextures3D(PropertyState.s_globalTextures3D, p, exec);
        WalkGlobalTextures2DArray(PropertyState.s_globalTextures2DArray, p, exec);
        WalkGlobalTexturesCube(PropertyState.s_globalTexturesCube, p, exec);
    }

    public void ApplyMaterial(PropertyState state, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        WalkFloats(state._floats, p);
        WalkInts(state._ints, p);
        WalkVec2(state._vectors2, p);
        WalkVec3(state._vectors3, p);
        WalkVec4(state._vectors4, p);
        WalkColors(state._colors, p);
        WalkMatrices(state._matrices, p);
        WalkMatrixArrays(state._matrixArr, p);
        WalkFloatArrays(state._floatArr, p);
        WalkVec4Arrays(state._vector4Arr, p);
        WalkBuffers(state._buffers, state._bufferBindings, p, exec);
        WalkAssetTextures(state, state._textures, TextureType.Texture2D, p, exec, fallbackWhite: true);
        WalkAssetTextures(state, state._textures3D, TextureType.Texture3D, p, exec);
        WalkAssetTextures(state, state._textures2DArray, TextureType.Texture2DArray, p, exec);
        WalkAssetTextures(state, state._texturesCube, TextureType.TextureCubeMap, p, exec);
    }

    /// <summary>
    /// Fast path for WebGL2 Slang programs: binds only material/instance UBOs and textures.
    /// </summary>
    public void ApplyMaterialTexturesAndBuffers(PropertyState state, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (state._buffers.Count > 0)
            WalkBuffers(state._buffers, state._bufferBindings, p, exec);
        if (state._textures.Count > 0)
            WalkAssetTextures(state, state._textures, TextureType.Texture2D, p, exec, fallbackWhite: true);
        if (state._textures3D.Count > 0)
            WalkAssetTextures(state, state._textures3D, TextureType.Texture3D, p, exec);
        if (state._textures2DArray.Count > 0)
            WalkAssetTextures(state, state._textures2DArray, TextureType.Texture2DArray, p, exec);
        if (state._texturesCube.Count > 0)
            WalkAssetTextures(state, state._texturesCube, TextureType.TextureCubeMap, p, exec);
    }

    public void ApplyInstance(PropertyState state, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        // Same walk; instance just runs AFTER material so it overrides.
        ApplyMaterial(state, p, exec);
    }

    public void ApplyTextureSampling(GraphicsProgram program, PropertyState? properties, Resources.Shader? shader,
        PropertyState? instance, List<(string name, GraphicsTexture tex, float decode)> direct)
    {
        var uniforms = program.textureSamplingUniforms;
        for (int i = 0; i < uniforms.Length; i++)
        {
            var uniform = uniforms[i];
            float decode = TextureSamplingMetadata.Resolve(uniform.Texture, properties, shader, instance);
            // Direct commands bind after globals/material/instance; last assignment wins.
            for (int j = direct.Count - 1; j >= 0; j--)
                if (direct[j].name == uniform.Texture)
                {
                    decode = direct[j].decode;
                    break;
                }
            SetFloatCached(program, uniform.Uniform, decode);
        }
    }

    /// <summary>For every property the shader declares but <paramref name="overrides"/>
    /// doesn't override, push the shader's default value through the cached uniform
    /// setters. Pass <c>null</c> overrides to apply all defaults unconditionally.</summary>
    public void FillShaderDefaults(Resources.Shader shader, PropertyState? overrides, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        foreach (var prop in shader.Properties)
        {
            string name = prop.Name;
            switch (prop.PropertyType)
            {
                case ShaderPropertyType.Float:
                    if (overrides == null || !overrides._floats.ContainsKey(name))
                        SetFloatCached(p, name, (float)prop.Value.X);
                    break;
                case ShaderPropertyType.Int:
                    if (overrides == null || !overrides._ints.ContainsKey(name))
                        SetIntCached(p, name, (int)prop.Value.X);
                    break;
                case ShaderPropertyType.Vector2:
                    if (overrides == null || !overrides._vectors2.ContainsKey(name))
                        SetVec2Cached(p, name, new Float2((float)prop.Value.X, (float)prop.Value.Y));
                    break;
                case ShaderPropertyType.Vector3:
                    if (overrides == null || !overrides._vectors3.ContainsKey(name))
                        SetVec3Cached(p, name, new Float3((float)prop.Value.X, (float)prop.Value.Y, (float)prop.Value.Z));
                    break;
                case ShaderPropertyType.Vector4:
                case ShaderPropertyType.Color:
                    if (overrides == null || (!overrides._vectors4.ContainsKey(name) && !overrides._colors.ContainsKey(name)))
                        SetVec4Cached(p, name, prop.Value);
                    break;
                case ShaderPropertyType.Matrix:
                    if (overrides == null || !overrides._matrices.ContainsKey(name))
                    {
                        var m = prop.MatrixValue;
                        SetMatrixCached(p, name, in m);
                    }
                    break;
                case ShaderPropertyType.Texture2D:
                    if ((overrides == null || !overrides._textures.ContainsKey(name)) && !PropertyState.s_globalTextures.ContainsKey(name))
                    {
                        if (prop.Texture2DValue.IsValid())
                            BindTexUniform(p, name, prop.Texture2DValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.Texture3D:
                    if ((overrides == null || !overrides._textures3D.ContainsKey(name)) && !PropertyState.s_globalTextures3D.ContainsKey(name))
                    {
                        if (prop.Texture3DValue.IsValid())
                            BindTexUniform(p, name, prop.Texture3DValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.Texture2DArray:
                    if ((overrides == null || !overrides._textures2DArray.ContainsKey(name)) && !PropertyState.s_globalTextures2DArray.ContainsKey(name))
                    {
                        if (prop.Texture2DArrayValue.IsValid())
                            BindTexUniform(p, name, prop.Texture2DArrayValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.TextureCube:
                    if ((overrides == null || !overrides._texturesCube.ContainsKey(name)) && !PropertyState.s_globalTexturesCube.ContainsKey(name))
                    {
                        if (prop.TextureCubeValue.IsValid())
                            BindTexUniform(p, name, prop.TextureCubeValue.Handle, exec);
                    }
                    break;
            }
        }
    }

    /// <summary>WebGL2 Slang fast path: binds only default texture properties that neither the
    /// material nor globals override (scalar/vector/matrix defaults are packed into UBOs).</summary>
    public void FillShaderDefaultTextures(Resources.Shader shader, PropertyState? overrides, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        var props = shader.PropertyArray;
        for (int i = 0; i < props.Length; i++)
        {
            var prop = props[i];
            switch (prop.PropertyType)
            {
                case ShaderPropertyType.Texture2D:
                    if ((overrides == null || !overrides._textures.ContainsKey(prop.Name)) && !PropertyState.s_globalTextures.ContainsKey(prop.Name))
                    {
                        if (prop.Texture2DValue.IsValid())
                            BindTexUniform(p, prop.Name, prop.Texture2DValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.Texture3D:
                    if ((overrides == null || !overrides._textures3D.ContainsKey(prop.Name)) && !PropertyState.s_globalTextures3D.ContainsKey(prop.Name))
                    {
                        if (prop.Texture3DValue.IsValid())
                            BindTexUniform(p, prop.Name, prop.Texture3DValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.Texture2DArray:
                    if ((overrides == null || !overrides._textures2DArray.ContainsKey(prop.Name)) && !PropertyState.s_globalTextures2DArray.ContainsKey(prop.Name))
                    {
                        if (prop.Texture2DArrayValue.IsValid())
                            BindTexUniform(p, prop.Name, prop.Texture2DArrayValue.Handle, exec);
                    }
                    break;
                case ShaderPropertyType.TextureCube:
                    if ((overrides == null || !overrides._texturesCube.ContainsKey(prop.Name)) && !PropertyState.s_globalTexturesCube.ContainsKey(prop.Name))
                    {
                        if (prop.TextureCubeValue.IsValid())
                            BindTexUniform(p, prop.Name, prop.TextureCubeValue.Handle, exec);
                    }
                    break;
            }
        }
    }

    // ─────────────────────── Bulk walkers ───────────────────────

    private void WalkFloats(Dictionary<string, float> d, GraphicsProgram p)
    {
        foreach (var kv in d) SetFloatCached(p, kv.Key, kv.Value);
    }

    private void WalkFloats(ConcurrentDictionary<string, float> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) SetFloatCached(p, kv.Key, kv.Value);
    }

    private void WalkInts(Dictionary<string, int> d, GraphicsProgram p)
    {
        foreach (var kv in d) SetIntCached(p, kv.Key, kv.Value);
    }

    private void WalkInts(ConcurrentDictionary<string, int> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) SetIntCached(p, kv.Key, kv.Value);
    }

    private void WalkVec2(Dictionary<string, Float2> d, GraphicsProgram p)
    {
        foreach (var kv in d) SetVec2Cached(p, kv.Key, kv.Value);
    }

    private void WalkVec2(ConcurrentDictionary<string, Float2> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) SetVec2Cached(p, kv.Key, kv.Value);
    }

    private void WalkVec3(Dictionary<string, Float3> d, GraphicsProgram p)
    {
        foreach (var kv in d) SetVec3Cached(p, kv.Key, kv.Value);
    }

    private void WalkVec3(ConcurrentDictionary<string, Float3> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) SetVec3Cached(p, kv.Key, kv.Value);
    }

    private void WalkVec4(Dictionary<string, Float4> d, GraphicsProgram p)
    {
        foreach (var kv in d) SetVec4Cached(p, kv.Key, kv.Value);
    }

    private void WalkVec4(ConcurrentDictionary<string, Float4> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) SetVec4Cached(p, kv.Key, kv.Value);
    }

    private void WalkColors(Dictionary<string, Color> d, GraphicsProgram p)
    {
        foreach (var kv in d)
        {
            Float4 v = new((float)kv.Value.R, (float)kv.Value.G, (float)kv.Value.B, (float)kv.Value.A);
            SetVec4Cached(p, kv.Key, v);
        }
    }

    private void WalkColors(ConcurrentDictionary<string, Color> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            Float4 v = new((float)kv.Value.R, (float)kv.Value.G, (float)kv.Value.B, (float)kv.Value.A);
            SetVec4Cached(p, kv.Key, v);
        }
    }

    private void WalkMatrices(Dictionary<string, Float4x4> d, GraphicsProgram p)
    {
        foreach (var kv in d) { var v = kv.Value; SetMatrixCached(p, kv.Key, in v); }
    }

    private void WalkMatrices(ConcurrentDictionary<string, Float4x4> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d) { var v = kv.Value; SetMatrixCached(p, kv.Key, in v); }
    }

    private void WalkMatrixArrays(Dictionary<string, Float4x4[]> d, GraphicsProgram p)
    {
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.UniformMatrix4(loc, (uint)kv.Value.Length, false, in kv.Value[0].c0.X);
        }
    }

    private void WalkMatrixArraysNumeric(ConcurrentDictionary<string, System.Numerics.Matrix4x4[]> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.UniformMatrix4(loc, (uint)kv.Value.Length, false, in kv.Value[0].M11);
        }
    }

    private void WalkFloatArrays(Dictionary<string, float[]> d, GraphicsProgram p)
    {
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.Uniform1(loc, (uint)kv.Value.Length, in kv.Value[0]);
        }
    }

    private void WalkFloatArrays(ConcurrentDictionary<string, float[]> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.Uniform1(loc, (uint)kv.Value.Length, in kv.Value[0]);
        }
    }

    private void WalkVec4Arrays(Dictionary<string, Float4[]> d, GraphicsProgram p)
    {
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.Uniform4(loc, (uint)kv.Value.Length, in kv.Value[0].X);
        }
    }

    private void WalkVec4Arrays(ConcurrentDictionary<string, Float4[]> d, GraphicsProgram p)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            if (kv.Value == null || kv.Value.Length == 0) continue;
            int loc = LocationOf(p, kv.Key);
            if (loc < 0) continue;
            _gl.Uniform4(loc, (uint)kv.Value.Length, in kv.Value[0].X);
        }
    }

    private void WalkBuffers(Dictionary<string, GraphicsBuffer> d, Dictionary<string, uint> bindings, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        // Indexed buffer bindings belong to the context, not the shared program.
        // Rebind just as GlobalUniforms does; a program value cache cannot dedupe this.
        foreach (var kv in d)
        {
            uint bp = bindings.TryGetValue(kv.Key, out uint b) ? b : 0u;
            BindUniformBuffer(p, kv.Key, kv.Value, bp, exec);
        }
    }

    private void WalkBuffers(ConcurrentDictionary<string, GraphicsBuffer> d, ConcurrentDictionary<string, uint> bindings, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            uint bp = bindings.TryGetValue(kv.Key, out uint b) ? b : 0u;
            BindUniformBuffer(p, kv.Key, kv.Value, bp, exec);
        }
    }

    // Device-owned streaming fallback. Loading a high-level default texture here would
    // enqueue an upload and wait on this same render thread's FIFO.
    private uint _whiteFallbackTexture;
    private uint _blackFallbackCubemap;
    internal bool BoundSpecCube0;

    private void WalkAssetTextures<T>(PropertyState state, Dictionary<string, AssetRef<T>> textures,
        TextureType type, GraphicsProgram p, OpenGLCommandExecutor exec, bool fallbackWhite = false) where T : Resources.Texture
    {
        foreach (string name in textures.Keys)
        {
            GraphicsTexture? handle = state.ResolveTextureHandle(textures, type, name);
            if (handle != null)
                BindTexUniform(p, name, handle, exec);
            else if (fallbackWhite)
                BindWhiteFallback(p, name, exec);
        }
    }

    private void BindWhiteFallback(GraphicsProgram p, string name, OpenGLCommandExecutor exec)
    {
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        int slot = exec.AllocateTextureSlot();
        if (_whiteFallbackTexture == 0)
        {
            _gl.ActiveTexture((TextureUnit)((uint)TextureUnit.Texture0 + slot));
            CreateWhiteFallback();
            exec.InvalidateTextureUnitCache();
        }
        else
        {
            exec.BindRawTextureToUnit(slot, TextureTarget.Texture2D, _whiteFallbackTexture);
        }
        SetSamplerUniformSlotCached(p, loc, slot);
    }

    internal void BindUnboundWebGL2CubemapFallback(GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (BoundSpecCube0) return;
        int loc = LocationOf(p, "U_SpecCube0");
        if (loc < 0) loc = LocationOf(p, "_SpecCube0");
        if (loc < 0) return;
        int slot = exec.AllocateTextureSlot();
        if (_blackFallbackCubemap == 0)
        {
            _gl.ActiveTexture((TextureUnit)((uint)TextureUnit.Texture0 + slot));
            CreateBlackFallbackCubemap();
            exec.InvalidateTextureUnitCache();
        }
        else
        {
            exec.BindRawTextureToUnit(slot, TextureTarget.TextureCubeMap, _blackFallbackCubemap);
        }
        SetSamplerUniformSlotCached(p, loc, slot);
        p.uniformCache.ints.Remove("U_SpecCube0");
        p.uniformCache.ints.Remove("_SpecCube0");
    }

    private unsafe void CreateBlackFallbackCubemap()
    {
        uint texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.TextureCubeMap, texture);
        uint black = 0xFF000000;
        for (int face = 0; face < 6; face++)
        {
            _gl.TexImage2D((TextureTarget)((int)TextureTarget.TextureCubeMapPositiveX + face), 0,
                InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, &black);
        }
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureMinFilter, (int)GLEnum.Nearest);
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureMagFilter, (int)GLEnum.Nearest);
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureWrapS, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureWrapT, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureWrapR, (int)GLEnum.ClampToEdge);
        _gl.TexParameter(TextureTarget.TextureCubeMap, GLEnum.TextureMaxLevel, 0);
        _blackFallbackCubemap = texture;
    }

    private unsafe void CreateWhiteFallback()
    {
        int unpackBuffer = _gl.GetInteger(GLEnum.PixelUnpackBufferBinding);
        int alignment = _gl.GetInteger(GLEnum.UnpackAlignment);
        int rowLength = _gl.GetInteger(GLEnum.UnpackRowLength);
        int skipRows = _gl.GetInteger(GLEnum.UnpackSkipRows);
        int skipPixels = _gl.GetInteger(GLEnum.UnpackSkipPixels);
        uint texture = _gl.GenTexture();
        try
        {
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.BindBuffer(BufferTargetARB.PixelUnpackBuffer, 0);
            _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
            _gl.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
            _gl.PixelStore(PixelStoreParameter.UnpackSkipRows, 0);
            _gl.PixelStore(PixelStoreParameter.UnpackSkipPixels, 0);
            uint white = 0xFFFFFFFF;
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8,
                1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, &white);
            _gl.TexParameter(TextureTarget.Texture2D, GLEnum.TextureMinFilter, (int)GLEnum.Nearest);
            _gl.TexParameter(TextureTarget.Texture2D, GLEnum.TextureMagFilter, (int)GLEnum.Nearest);
            _gl.TexParameter(TextureTarget.Texture2D, GLEnum.TextureWrapS, (int)GLEnum.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, GLEnum.TextureWrapT, (int)GLEnum.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, GLEnum.TextureMaxLevel, 0);
            _whiteFallbackTexture = texture;
        }
        finally
        {
            _gl.BindBuffer(BufferTargetARB.PixelUnpackBuffer, (uint)unpackBuffer);
            _gl.PixelStore(PixelStoreParameter.UnpackAlignment, alignment);
            _gl.PixelStore(PixelStoreParameter.UnpackRowLength, rowLength);
            _gl.PixelStore(PixelStoreParameter.UnpackSkipRows, skipRows);
            _gl.PixelStore(PixelStoreParameter.UnpackSkipPixels, skipPixels);
            if (_whiteFallbackTexture == 0) _gl.DeleteTexture(texture);
        }
    }

    // Called by device shutdown after the FIFO drains and its context is made current.
    public void Dispose()
    {
        uint texture = _whiteFallbackTexture;
        _whiteFallbackTexture = 0;
        if (texture != 0) _gl.DeleteTexture(texture);
        uint cube = _blackFallbackCubemap;
        _blackFallbackCubemap = 0;
        if (cube != 0) _gl.DeleteTexture(cube);
    }

    private void WalkGlobalTexturesCube(ConcurrentDictionary<string, Cubemap> d, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            var tex = kv.Value;
            if (!tex.IsValid()) continue;
            BindTexUniform(p, kv.Key, tex.Handle, exec);
        }
    }

    private void WalkGlobalTextures(ConcurrentDictionary<string, Texture2D> d, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            var tex = kv.Value;
            if (!tex.IsValid()) continue;
            BindTexUniform(p, kv.Key, tex.Handle, exec);
        }
    }

    private void WalkGlobalTextures3D(ConcurrentDictionary<string, Texture3D> d, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            var tex = kv.Value;
            if (!tex.IsValid()) continue;
            BindTexUniform(p, kv.Key, tex.Handle, exec);
        }
    }

    private void WalkGlobalTextures2DArray(ConcurrentDictionary<string, Texture2DArray> d, GraphicsProgram p, OpenGLCommandExecutor exec)
    {
        if (d.IsEmpty) return;
        foreach (var kv in d)
        {
            var tex = kv.Value;
            if (!tex.IsValid()) continue;
            BindTexUniform(p, kv.Key, tex.Handle, exec);
        }
    }

    private void BindTexUniform(GraphicsProgram p, string name, GraphicsTexture tex, OpenGLCommandExecutor exec)
    {
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        int slot = exec.AllocateTextureSlot();
        exec.BindTextureToUnit(slot, tex);
        SetSamplerUniformSlotCached(p, loc, slot);
        p.uniformCache.ints.Remove(name);
        if (name is "U_SpecCube0" or "_SpecCube0" or "U_SpecCube0_0" or "_SpecCube0_0")
            BoundSpecCube0 = true;
    }

    internal void SetSamplerSlot(GraphicsProgram p, string name, int slot)
    {
        int loc = LocationOf(p, name);
        if (loc < 0) return;
        SetSamplerUniformSlotCached(p, loc, slot);
        p.uniformCache.ints.Remove(name);
        if (name is "U_SpecCube0" or "_SpecCube0" or "U_SpecCube0_0" or "_SpecCube0_0")
            BoundSpecCube0 = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetSamplerUniformSlotCached(GraphicsProgram p, int loc, int slot)
    {
        if (p.samplerSlots.TryGetValue(loc, out int current) && current == slot)
            return;
        _gl.Uniform1(loc, slot);
        p.samplerSlots[loc] = slot;
    }

    // ─────────────────────── Uniform location / block index ───────────────────────
    // Caches live on the program itself so they're freed when the program is.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int LocationOf(GraphicsProgram p, string name)
    {
        if (p.uniformLocations.TryGetValue(name, out int loc)) return loc;
        loc = _gl.GetUniformLocation(p.Handle, name);
        if (loc < 0 && !name.EndsWith("_0", StringComparison.Ordinal))
        {
            loc = _gl.GetUniformLocation(p.Handle, name + "_0");
            if (loc < 0 && name.StartsWith('_'))
            {
                // Slang escapes reserved `_<Upper>` GLSL identifiers by prepending `U`
                // (e.g. `_SurfaceTex` -> `U_SurfaceTex_0`, `_ShadowAtlas` -> `U_ShadowAtlas_0`,
                // `_SpecCube0` -> `U_SpecCube0_0`, `_Scene0` -> `U_Scene0_0`).
                loc = _gl.GetUniformLocation(p.Handle, "U" + name + "_0");
                if (loc < 0)
                    loc = _gl.GetUniformLocation(p.Handle, "U" + name);
            }
        }
        p.uniformLocations[name] = loc;
        return loc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint BlockIndexOf(GraphicsProgram p, string name)
    {
        if (p.blockIndices.TryGetValue(name, out uint idx)) return idx;
        idx = _gl.GetUniformBlockIndex(p.Handle, name);
        if (idx == 0xFFFFFFFFu)
        {
            idx = _gl.GetUniformBlockIndex(p.Handle, "block_SLANG_ParameterGroup_" + name + "_0");
            if (idx == 0xFFFFFFFFu && !name.EndsWith("_0", StringComparison.Ordinal))
                idx = _gl.GetUniformBlockIndex(p.Handle, name + "_0");
        }
        p.blockIndices[name] = idx;
        return idx;
    }
}
