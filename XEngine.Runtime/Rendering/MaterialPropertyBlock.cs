// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Unity-compatible per-renderer shader property override container. Allows multiple renderers
/// sharing one <see cref="Material"/> asset to override uniforms, arrays, or textures without
/// cloning the material. Calling <see cref="MeshRenderer.SetPropertyBlock(MaterialPropertyBlock?)"/>
/// or <see cref="SkinnedMeshRenderer.SetPropertyBlock(MaterialPropertyBlock?)"/> snapshots the
/// block so a single <see cref="MaterialPropertyBlock"/> instance can be cleared and reused
/// across many renderers.
/// </summary>
public sealed class MaterialPropertyBlock
{
    private readonly PropertyState _state = new();

    public bool isEmpty => _state.IsEmpty;
    public bool IsEmpty => _state.IsEmpty;

    internal PropertyState State => _state;

    public void Clear() => _state.Clear();

    public void SetFloat(string name, float value) => _state.SetFloat(name, value);
    public float GetFloat(string name) => _state.GetFloat(name);

    public void SetInt(string name, int value) => _state.SetInt(name, value);
    public int GetInt(string name) => _state.GetInt(name);

    public void SetVector(string name, Float2 value) => _state.SetVector(name, value);
    public void SetVector(string name, Float3 value) => _state.SetVector(name, value);
    public void SetVector(string name, Float4 value) => _state.SetVector(name, value);
    public Float4 GetVector(string name) => _state.GetVector4(name);

    public void SetColor(string name, Color value) => _state.SetColor(name, value);
    public Color GetColor(string name) => _state.GetColor(name);

    public void SetMatrix(string name, Float4x4 value) => _state.SetMatrix(name, value);
    public Float4x4 GetMatrix(string name) => _state.GetMatrix(name);

    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public void SetFloatArray(string name, float[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _state.SetFloatArray(name, (float[])values.Clone());
    }

    public void SetFloatArray(string name, List<float> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        float[] copy = new float[values.Count];
        values.CopyTo(copy);
        _state.SetFloatArray(name, copy);
    }

    public float[]? GetFloatArray(string name)
        => _state.GetFloatArray(name) is { } arr ? (float[])arr.Clone() : null;

    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public void SetVectorArray(string name, Float4[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _state.SetVectorArray(name, (Float4[])values.Clone());
    }

    public void SetVectorArray(string name, List<Float4> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Float4[] copy = new Float4[values.Count];
        values.CopyTo(copy);
        _state.SetVectorArray(name, copy);
    }

    public Float4[]? GetVectorArray(string name)
        => _state.GetVectorArray(name) is { } arr ? (Float4[])arr.Clone() : null;

    public void SetMatrixArray(string name, Float4x4[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _state.SetMatrices(name, values);
    }

    public void SetTexture(string name, Texture2D? value)
    {
        if (value == null) _state.RemoveProperty(name);
        else _state.SetTexture(name, value);
    }

    public void SetTexture(string name, Texture3D? value)
    {
        if (value == null) _state.RemoveProperty(name);
        else _state.SetTexture3D(name, value);
    }

    public void SetTexture(string name, Texture2DArray? value)
    {
        if (value == null) _state.RemoveProperty(name);
        else _state.SetTexture2DArray(name, value);
    }

    public void SetTexture(string name, Cubemap? value)
    {
        if (value == null) _state.RemoveProperty(name);
        else _state.SetTextureCube(name, value);
    }

    public void SetTexture(string name, Texture? value)
    {
        switch (value)
        {
            case null:
                _state.RemoveProperty(name);
                break;
            case Texture2D t2:
                _state.SetTexture(name, t2);
                break;
            case Texture3D t3:
                _state.SetTexture3D(name, t3);
                break;
            case Texture2DArray t2a:
                _state.SetTexture2DArray(name, t2a);
                break;
            case Cubemap cube:
                _state.SetTextureCube(name, cube);
                break;
        }
    }

    public Texture? GetTexture(string name)
    {
        if (_state._textures.TryGetValue(name, out AssetRef<Texture2D> t2)) return t2.Res;
        if (_state._textures3D.TryGetValue(name, out AssetRef<Texture3D> t3)) return t3.Res;
        if (_state._textures2DArray.TryGetValue(name, out AssetRef<Texture2DArray> t2a)) return t2a.Res;
        if (_state._texturesCube.TryGetValue(name, out AssetRef<Cubemap> cube)) return cube.Res;
        return null;
    }

    public void SetBuffer(string name, GraphicsBuffer value, uint bindingPoint = 0)
        => _state.SetBuffer(name, value, bindingPoint);

    internal static PropertyState CloneDeep(PropertyState source)
    {
        var copy = new PropertyState();
        copy.ApplyOverride(source);
        // Deep-clone array payloads so mutating or reusing the source MPB cannot alias.
        if (source._floatArr.Count > 0)
        {
            foreach (var kv in source._floatArr)
                copy._floatArr[kv.Key] = (float[])kv.Value.Clone();
        }
        if (source._vector4Arr.Count > 0)
        {
            foreach (var kv in source._vector4Arr)
                copy._vector4Arr[kv.Key] = (Float4[])kv.Value.Clone();
        }
        if (source._matrixArr.Count > 0)
        {
            foreach (var kv in source._matrixArr)
                copy._matrixArr[kv.Key] = (Float4x4[])kv.Value.Clone();
        }
        return copy;
    }

    internal void CopyFrom(PropertyState? source)
    {
        _state.Clear();
        if (source == null || source.IsEmpty)
            return;
        _state.ApplyOverride(CloneDeep(source));
    }
}
