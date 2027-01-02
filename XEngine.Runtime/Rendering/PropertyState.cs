// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Vector;

using Texture2D = XEngine.Runtime.Resources.Texture2D;

namespace XEngine.Runtime.Rendering;

public partial class PropertyState
{
    internal bool PrepareTextures(Scene? owner = null) =>
        PrepareTextures(_textures, owner) & PrepareTextures(_textures3D, owner) &
        PrepareTextures(_textures2DArray, owner) & PrepareTextures(_texturesCube, owner);

    private static bool PrepareTextures<T>(Dictionary<string, AssetRef<T>> textures, Scene? owner)
        where T : Texture
    {
        if (textures.Count == 0) return true;
        bool ready = true;
        foreach (var pair in textures)
        {
            var reference = pair.Value;
            if (reference.IsExplicitNull) continue; // An empty slot uses the shader's default.
            if (owner != null) reference.LockToScene(owner);
            if (reference.Res?.IsReadyForRendering != true) ready = false;
        }
        return ready;
    }

    // Internal so backend property binders can walk these directly without
    // forcing every access through allocating accessor methods. Keep [SerializeField]
    // so the editor and Echo serializer still see them.
    [SerializeField] internal Dictionary<string, Color> _colors = [];
    [SerializeField] internal Dictionary<string, Float2> _vectors2 = [];
    [SerializeField] internal Dictionary<string, Float3> _vectors3 = [];
    [SerializeField] internal Dictionary<string, Float4> _vectors4 = [];
    [SerializeField] internal Dictionary<string, float> _floats = [];
    [SerializeField] internal Dictionary<string, int> _ints = [];
    [SerializeField] internal Dictionary<string, Float4x4> _matrices = [];
    [SerializeField] internal Dictionary<string, Float4x4[]> _matrixArr = [];
    [SerializeField] internal Dictionary<string, float[]> _floatArr = [];
    [SerializeField] internal Dictionary<string, Float4[]> _vector4Arr = [];
    [SerializeField] internal Dictionary<string, AssetRef<Texture2D>> _textures = [];
    [SerializeField] internal Dictionary<string, AssetRef<Texture3D>> _textures3D = [];
    [SerializeField] internal Dictionary<string, AssetRef<Texture2DArray>> _textures2DArray = [];
    [SerializeField] internal Dictionary<string, AssetRef<Cubemap>> _texturesCube = [];
    [SerializeField] internal Dictionary<string, GraphicsBuffer> _buffers = [];
    [SerializeField] internal Dictionary<string, uint> _bufferBindings = [];

    // Command-owned RHI objects, not numeric IDs: creation/deletion stays ordered
    // in the submitted FIFO. Never re-resolve a disposed Texture for an earlier draw.
    // Lazy so ordinary editable property states do not allocate this dictionary.
    private readonly record struct RecordedTextureBinding(GraphicsTexture Handle, float SrgbDecode);
    private Dictionary<(TextureType Type, string Name), RecordedTextureBinding>? _recordedTextureHandles;

    // Static renderables reuse their property state for many frames. Cache the batch key so
    // per-frame batching does not repeatedly sort the same dictionary keys and allocate lists.
    [System.NonSerialized] private ulong _batchHashCache;
    [System.NonSerialized] private bool _batchHashCacheValid;

    // Monotonic version bumped on every mutation (including direct PropertyState.Set* calls)
    // so Material and CommandBuffer can safely share immutable render snapshots across draws
    // and frames without deep-copying all 16 dictionaries per draw call.
    [System.NonSerialized] private long _mutationVersion;
    [System.NonSerialized] private long _snapshotId;

    // Cached immutable instance snapshot for stable per-object/per-batch PropertyStates.
    // Never returned to PropertyStatePool; replaced with a fresh object if mutated later.
    [System.NonSerialized] private PropertyState? _cachedInstanceSnapshot;
    [System.NonSerialized] private long _cachedInstanceSnapshotVersion = -1;
    [System.NonSerialized] private RHI.IGraphicsDevice? _cachedInstanceSnapshotDevice;
    [System.NonSerialized] private long _lastInstanceObservedMutationVersion = -1;
    [System.NonSerialized] private long _lastInstanceMutatedFrame = -2;
    [System.NonSerialized] private int _consecutiveInstanceMutationCount;

    private static long s_nextSnapshotId;

    internal static readonly PropertyState Empty = CreateEmptySnapshot();

    private static PropertyState CreateEmptySnapshot()
    {
        var empty = new PropertyState();
        empty._snapshotId = Interlocked.Increment(ref s_nextSnapshotId);
        return empty;
    }

    internal long MutationVersion => _mutationVersion;
    internal long SnapshotId => _snapshotId;
    // Only immutable snapshots have this compact view. A runtime-generated
    // texture is already a direct reference. A pending or GUID-backed asset
    // still goes through AssetRef on every validation so it can stream in,
    // refresh, and participate in the asset database's idle-timeout policy.
    private readonly record struct DirectTexture(string Name, TextureType Type, Texture Source,
        GraphicsTexture Handle, float Decode);
    [System.NonSerialized] private DirectTexture[]? _directTextures;

    // Snapshot defaults can add bindings but never remove explicit entries.
    // A miss retries normal preparation, including synchronous upload completion.
    internal bool DirectTexturesReady
    {
        get
        {
            if (_directTextures is not { } entries) return false;
            for (int i = 0; i < entries.Length; i++)
            {
                var texture = entries[i].Source;
                if (!texture.IsReadyForRendering || texture.AssetID != System.Guid.Empty) return false;
            }
            return true;
        }
    }

    internal void AssignSnapshotId()
    {
        _snapshotId = Interlocked.Increment(ref s_nextSnapshotId);
        int count = _textures.Count + _textures3D.Count + _textures2DArray.Count + _texturesCube.Count;
        if (count == 0 || count > 32 || _recordedTextureHandles?.Count != count) return;
        DirectTexture[]? entries = null;
        int i = 0;
        // Preserve the lookup precedence of reflected material bindings.
        if (Append(_textures, TextureType.Texture2D) && Append(_textures2DArray, TextureType.Texture2DArray)
            && Append(_textures3D, TextureType.Texture3D) && Append(_texturesCube, TextureType.TextureCubeMap))
            _directTextures = entries;

        bool Append<T>(Dictionary<string, AssetRef<T>> table, TextureType kind) where T : Texture
        {
            foreach (var item in table)
            {
                var reference = item.Value;
                if (!reference.IsRuntimeResource || reference.Res is not T texture ||
                    !_recordedTextureHandles!.TryGetValue((kind, item.Key), out var binding) ||
                    !ReferenceEquals(binding.Handle, texture.GetLiveHandle()))
                    return false;
                entries ??= new DirectTexture[count];
                entries[i++] = new(item.Key, kind, texture, binding.Handle, binding.SrgbDecode);
            }
            return true;
        }
    }

    internal bool HasMutableArrayOrBufferEntries =>
        _floatArr.Count > 0 || _vector4Arr.Count > 0 || _matrixArr.Count > 0 || _buffers.Count > 0;

    public PropertyState() { }

    public PropertyState(PropertyState clone)
    {
        _colors = new(clone._colors);
        _vectors2 = new(clone._vectors2);
        _vectors3 = new(clone._vectors3);
        _vectors4 = new(clone._vectors4);
        _floats = new(clone._floats);
        _ints = new(clone._ints);
        _matrices = new(clone._matrices);
        _matrixArr = new(clone._matrixArr);
        _floatArr = new(clone._floatArr);
        _vector4Arr = new(clone._vector4Arr);
        _textures = new(clone._textures);
        _textures3D = new(clone._textures3D);
        _textures2DArray = new(clone._textures2DArray);
        _texturesCube = new(clone._texturesCube);
        _buffers = new(clone._buffers);
        _bufferBindings = new(clone._bufferBindings);
        if (clone._recordedTextureHandles != null)
            _recordedTextureHandles = new(clone._recordedTextureHandles);
    }

    public bool IsEmpty => _colors.Count == 0 && _vectors4.Count == 0 && _vectors3.Count == 0 && _vectors2.Count == 0 && _floats.Count == 0 && _ints.Count == 0 && _matrices.Count == 0 && _matrixArr.Count == 0 && _floatArr.Count == 0 && _vector4Arr.Count == 0 && _textures.Count == 0 && _textures3D.Count == 0 && _textures2DArray.Count == 0 && _texturesCube.Count == 0;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static ulong Mix64(ulong x)
    {
        x ^= x >> 30;
        x *= 0xbf58476d1ce4e5b9UL;
        x ^= x >> 27;
        x *= 0x94d049bb133111ebUL;
        x ^= x >> 31;
        return x;
    }

    private static ulong HashDictionary<T>(Dictionary<string, T> dict, ulong hash)
    {
        if (dict.Count == 0)
            return hash;
        // Order-independent commutative sum over SplitMix64-avalanched per-entry digests:
        // identical dictionaries produce the exact same 64-bit hash regardless of bucket order,
        // with zero List<string> allocations and zero sorting.
        ulong sum = 0;
        foreach (KeyValuePair<string, T> kv in dict)
        {
            ulong kHash = (uint)System.StringComparer.Ordinal.GetHashCode(kv.Key);
            ulong vHash = (uint)(kv.Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(kv.Value));
            sum += Mix64((kHash << 32) | vHash);
        }
        hash ^= Mix64(sum ^ (ulong)(uint)dict.Count);
        hash *= 1099511628211UL;
        return hash;
    }

    private static ulong HashDictionary<T>(Dictionary<string, T> dict, ulong hash, string skippedName)
    {
        if (dict.Count == 0)
            return hash;
        ulong sum = 0;
        int counted = 0;
        foreach (KeyValuePair<string, T> kv in dict)
        {
            if (string.Equals(kv.Key, skippedName, System.StringComparison.Ordinal))
                continue;
            ulong kHash = (uint)System.StringComparer.Ordinal.GetHashCode(kv.Key);
            ulong vHash = (uint)(kv.Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(kv.Value));
            sum += Mix64((kHash << 32) | vHash);
            counted++;
        }
        if (counted == 0)
            return hash;
        hash ^= Mix64(sum ^ (ulong)(uint)counted);
        hash *= 1099511628211UL;
        return hash;
    }

    private static ulong HashDictionary<T>(Dictionary<string, T> dict, ulong hash, string skippedName,
        string skippedName2)
    {
        if (dict.Count == 0)
            return hash;
        ulong sum = 0;
        int counted = 0;
        foreach (KeyValuePair<string, T> kv in dict)
        {
            if (string.Equals(kv.Key, skippedName, System.StringComparison.Ordinal)
                || string.Equals(kv.Key, skippedName2, System.StringComparison.Ordinal))
                continue;
            ulong kHash = (uint)System.StringComparer.Ordinal.GetHashCode(kv.Key);
            ulong vHash = (uint)(kv.Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(kv.Value));
            sum += Mix64((kHash << 32) | vHash);
            counted++;
        }
        if (counted == 0)
            return hash;
        hash ^= Mix64(sum ^ (ulong)(uint)counted);
        hash *= 1099511628211UL;
        return hash;
    }

    /// <summary>
    /// Computes a FNV-1a 64-bit hash representing the current state of all properties.
    /// Used for material batching to group objects with identical material properties together,
    /// minimizing GPU state changes. Properties are ordered by key to ensure consistent hashing.
    /// </summary>
    /// <returns>A 64-bit FNV-1a hash of all property key-value pairs</returns>
    public ulong ComputeHash()
    {
        ulong hash = 14695981039346656037UL; // FNV-1a offset basis

        // Hash all property dictionaries (order is important for consistency)
        hash = HashDictionary(_floats, hash);
        hash = HashDictionary(_ints, hash);
        hash = HashDictionary(_vectors2, hash);
        hash = HashDictionary(_vectors3, hash);
        hash = HashDictionary(_vectors4, hash);
        hash = HashDictionary(_colors, hash);
        hash = HashDictionary(_matrices, hash);
        hash = HashFloatArrayDictionary(_floatArr, hash);
        hash = HashFloat4ArrayDictionary(_vector4Arr, hash);
        hash = HashDictionary(_textures, hash);
        hash = HashDictionary(_textures3D, hash);
        hash = HashDictionary(_textures2DArray, hash);
        hash = HashDictionary(_texturesCube, hash);
        hash = HashDictionary(_buffers, hash);

        return hash;
    }

    private static ulong HashFloatArrayDictionary(Dictionary<string, float[]> dict, ulong hash)
    {
        if (dict.Count == 0)
            return hash;
        ulong sum = 0;
        foreach (KeyValuePair<string, float[]> kv in dict)
        {
            ulong kHash = (uint)System.StringComparer.Ordinal.GetHashCode(kv.Key);
            ulong vHash = 14695981039346656037UL;
            float[]? arr = kv.Value;
            if (arr != null)
            {
                vHash ^= (ulong)(uint)arr.Length;
                vHash *= 1099511628211UL;
                for (int i = 0; i < arr.Length; i++)
                {
                    vHash ^= (uint)System.BitConverter.SingleToInt32Bits(arr[i]);
                    vHash *= 1099511628211UL;
                }
            }
            sum += Mix64((kHash << 32) ^ vHash);
        }
        hash ^= Mix64(sum ^ (ulong)(uint)dict.Count);
        hash *= 1099511628211UL;
        return hash;
    }

    private static ulong HashFloat4ArrayDictionary(Dictionary<string, Float4[]> dict, ulong hash)
    {
        if (dict.Count == 0)
            return hash;
        ulong sum = 0;
        foreach (KeyValuePair<string, Float4[]> kv in dict)
        {
            ulong kHash = (uint)System.StringComparer.Ordinal.GetHashCode(kv.Key);
            ulong vHash = 14695981039346656037UL;
            Float4[]? arr = kv.Value;
            if (arr != null)
            {
                vHash ^= (ulong)(uint)arr.Length;
                vHash *= 1099511628211UL;
                for (int i = 0; i < arr.Length; i++)
                {
                    vHash ^= (uint)arr[i].GetHashCode();
                    vHash *= 1099511628211UL;
                }
            }
            sum += Mix64((kHash << 32) ^ vHash);
        }
        hash ^= Mix64(sum ^ (ulong)(uint)dict.Count);
        hash *= 1099511628211UL;
        return hash;
    }

    /// <summary>
    /// Computes the state hash used when static renderers are promoted to a GPU instance batch.
    /// Object identity is an editor/debug property and does not change the shader state, so it is
    /// excluded from this key. Lightmap, texture, keyword and material override state remains part
    /// of the hash and therefore keeps incompatible objects in separate batches.
    /// </summary>
    public ulong ComputeBatchHash()
    {
        if (_batchHashCacheValid)
            return _batchHashCache;

        ulong hash = 14695981039346656037UL;
        hash = HashDictionary(_floats, hash, "_ReceiveShadows");
        hash = HashDictionary(_ints, hash, "_ObjectID");
        hash = HashDictionary(_vectors2, hash);
        hash = HashDictionary(_vectors3, hash);
        // Lightmap ST is per renderer and is carried by InstanceData for instanced draws.
        // Keeping it out of the group key matches the per-instance
        // lightmap scale/offset contract; the lightmap page, UV mode and GI mode remain in the key.
        hash = HashDictionary(_vectors4, hash, "_LightmapScaleOffset");
        hash = HashDictionary(_colors, hash);
        hash = HashDictionary(_matrices, hash);
        hash = HashDictionary(_matrixArr, hash);
        hash = HashFloatArrayDictionary(_floatArr, hash);
        hash = HashFloat4ArrayDictionary(_vector4Arr, hash);
        hash = HashDictionary(_textures, hash);
        hash = HashDictionary(_textures3D, hash);
        hash = HashDictionary(_textures2DArray, hash);
        hash = HashDictionary(_texturesCube, hash);
        hash = HashDictionary(_buffers, hash);
        hash = HashDictionary(_bufferBindings, hash);
        _batchHashCache = hash;
        _batchHashCacheValid = true;
        return hash;
    }

    private void InvalidateBatchHash()
    {
        _batchHashCacheValid = false;
        _directTextures = null;
        _mutationVersion++;
    }

    // Setters — short-circuit bitwise-identical writes so per-frame pipeline stamps such as
    // _RenderingLayerMask / _ReceiveShadows do not invalidate batch hashes or snapshot caches.
    public void SetColor(string name, Color value)
    {
        if (!_vectors4.ContainsKey(name) && _colors.TryGetValue(name, out Color existing) && existing.Equals(value))
            return;
        InvalidateBatchHash();
        _vectors4.Remove(name);
        _colors[name] = value;
    }
    public void SetVector(string name, Float2 value)
    {
        if (_vectors2.TryGetValue(name, out Float2 existing) && existing.Equals(value))
            return;
        InvalidateBatchHash();
        _vectors2[name] = value;
    }
    public void SetVector(string name, Float3 value)
    {
        if (_vectors3.TryGetValue(name, out Float3 existing) && existing.Equals(value))
            return;
        InvalidateBatchHash();
        _vectors3[name] = value;
    }
    public void SetVector(string name, Float4 value)
    {
        if (!_colors.ContainsKey(name) && _vectors4.TryGetValue(name, out Float4 existing) && existing.Equals(value))
            return;
        InvalidateBatchHash();
        _colors.Remove(name);
        _vectors4[name] = value;
    }
    public void SetFloat(string name, float value)
    {
        if (_floats.TryGetValue(name, out float existing)
            && System.BitConverter.SingleToInt32Bits(existing) == System.BitConverter.SingleToInt32Bits(value))
            return;
        InvalidateBatchHash();
        _floats[name] = value;
    }
    public void SetInt(string name, int value)
    {
        if (_ints.TryGetValue(name, out int existing) && existing == value)
            return;
        InvalidateBatchHash();
        _ints[name] = value;
    }
    public void SetMatrix(string name, Float4x4 value)
    {
        if (_matrices.TryGetValue(name, out Float4x4 existing) && existing.Equals(value))
            return;
        InvalidateBatchHash();
        _matrices[name] = value;
    }
    public void SetMatrices(string name, Float4x4[] value)
    {
        InvalidateBatchHash();
        var converted = new Float4x4[value.Length];
        for (int i = 0; i < value.Length; i++)
            converted[i] = value[i];
        _matrixArr[name] = converted;
    }
    public void SetFloatArray(string name, float[]? value)
    {
        InvalidateBatchHash();
        if (value == null) { _floatArr.Remove(name); return; }
        var copy = new float[value.Length];
        System.Array.Copy(value, copy, value.Length);
        _floatArr[name] = copy;
    }
    public void SetVectorArray(string name, Float4[]? value)
    {
        InvalidateBatchHash();
        if (value == null) { _vector4Arr.Remove(name); return; }
        var copy = new Float4[value.Length];
        System.Array.Copy(value, copy, value.Length);
        _vector4Arr[name] = copy;
    }
    public void SetTexture(string name, Texture2D value) => SetTexture(name, new AssetRef<Texture2D>(value));
    public void SetTexture(string name, AssetRef<Texture2D> value) => SetTextureValue(_textures, TextureType.Texture2D, name, value);
    public void SetTexture3D(string name, Texture3D value) => SetTexture3D(name, new AssetRef<Texture3D>(value));
    public void SetTexture3D(string name, AssetRef<Texture3D> value) => SetTextureValue(_textures3D, TextureType.Texture3D, name, value);
    public void SetTexture2DArray(string name, Texture2DArray value) => SetTexture2DArray(name, new AssetRef<Texture2DArray>(value));
    public void SetTexture2DArray(string name, AssetRef<Texture2DArray> value) => SetTextureValue(_textures2DArray, TextureType.Texture2DArray, name, value);
    public void SetTextureCube(string name, Cubemap value) => SetTextureCube(name, new AssetRef<Cubemap>(value));
    public void SetTextureCube(string name, AssetRef<Cubemap> value) => SetTextureValue(_texturesCube, TextureType.TextureCubeMap, name, value);

    private void SetTextureValue<T>(Dictionary<string, AssetRef<T>> textures, TextureType type,
        string name, AssetRef<T> value) where T : Texture
    {
        InvalidateBatchHash();
        textures[name] = value;
        _recordedTextureHandles?.Remove((type, name));
    }
    public void SetBuffer(string name, GraphicsBuffer value, uint bindingPoint = 0)
    {
        InvalidateBatchHash();
        _buffers[name] = value;
        _bufferBindings[name] = bindingPoint;
    }

    /// <summary>Yield the names of every property that has a value set on this
    /// <see cref="PropertyState"/>, regardless of type. Used by callers that need
    /// to iterate over "all properties this state owns" e.g. Material's
    /// override-tracking migration.</summary>
    public System.Collections.Generic.IEnumerable<string> EnumerateNames()
    {
        foreach (var k in _floats.Keys)     yield return k;
        foreach (var k in _ints.Keys)       yield return k;
        foreach (var k in _vectors2.Keys)   yield return k;
        foreach (var k in _vectors3.Keys)   yield return k;
        foreach (var k in _vectors4.Keys)   yield return k;
        foreach (var k in _colors.Keys)     yield return k;
        foreach (var k in _matrices.Keys)   yield return k;
        foreach (var k in _floatArr.Keys)   yield return k;
        foreach (var k in _vector4Arr.Keys) yield return k;
        foreach (var k in _textures.Keys)   yield return k;
        foreach (var k in _textures3D.Keys) yield return k;
        foreach (var k in _textures2DArray.Keys) yield return k;
        foreach (var k in _texturesCube.Keys) yield return k;
    }

    /// <summary>Drop the entry for <paramref name="name"/> from every type bucket.
    /// Idempotent no-op for names that aren't present. Used by the material
    /// inspector's revert-to-default action so the next render falls back to the
    /// shader's live default value.</summary>
    public void RemoveProperty(string name)
    {
        InvalidateBatchHash();
        _floats.Remove(name);
        _ints.Remove(name);
        _vectors2.Remove(name);
        _vectors3.Remove(name);
        _vectors4.Remove(name);
        _colors.Remove(name);
        _matrices.Remove(name);
        _matrixArr.Remove(name);
        _floatArr.Remove(name);
        _vector4Arr.Remove(name);
        _textures.Remove(name);
        _textures3D.Remove(name);
        _textures2DArray.Remove(name);
        _texturesCube.Remove(name);
        _buffers.Remove(name);
        _bufferBindings.Remove(name);
    }

    // Getters
    // Has* methods check if a property exists without retrieving it
    public bool HasFloat(string name) => _floats.ContainsKey(name);
    public bool HasInt(string name) => _ints.ContainsKey(name);
    public bool HasVector2(string name) => _vectors2.ContainsKey(name);
    public bool HasVector3(string name) => _vectors3.ContainsKey(name);
    public bool HasVector4(string name) => _vectors4.ContainsKey(name);
    public bool HasColor(string name) => _colors.ContainsKey(name);
    public bool HasMatrix(string name) => _matrices.ContainsKey(name);
    public bool HasFloatArray(string name) => _floatArr.ContainsKey(name);
    public bool HasVectorArray(string name) => _vector4Arr.ContainsKey(name);
    public bool HasTexture(string name) => _textures.ContainsKey(name);
    public bool HasTexture3D(string name) => _textures3D.ContainsKey(name);
    public bool HasTexture2DArray(string name) => _textures2DArray.ContainsKey(name);
    public bool HasTextureCube(string name) => _texturesCube.ContainsKey(name);

    public Color GetColor(string name) => _colors.TryGetValue(name, out Color value) ? value : Color.White;
    public Float2 GetVector2(string name) => _vectors2.TryGetValue(name, out Float2 value) ? value : Float2.Zero;
    public Float3 GetVector3(string name) => _vectors3.TryGetValue(name, out Float3 value) ? value : Float3.Zero;
    public Float4 GetVector4(string name) => _vectors4.TryGetValue(name, out Float4 value) ? value : Float4.Zero;
    public float GetFloat(string name) => _floats.TryGetValue(name, out float value) ? value : 0;
    /// <summary>The float stored for <paramref name="name"/>, or <paramref name="fallback"/> when it was never set.</summary>
    public float GetFloat(string name, float fallback) => _floats.TryGetValue(name, out float value) ? value : fallback;
    public int GetInt(string name) => _ints.TryGetValue(name, out int value) ? value : 0;
    public Float4x4 GetMatrix(string name) => _matrices.TryGetValue(name, out Float4x4 value) ? (Float4x4)value : Float4x4.Identity;
    public float[]? GetFloatArray(string name) => _floatArr.TryGetValue(name, out float[]? value) ? value : null;
    public Float4[]? GetVectorArray(string name) => _vector4Arr.TryGetValue(name, out Float4[]? value) ? value : null;
    // GetValueRefOrNullRef (not TryGetValue): TryGetValue's out param is a copy of the AssetRef, so
    // .Res on it would cache into a throwaway struct instead of the dictionary's own slot.
    public Texture2D? GetTexture(string name) => _textures.ContainsKey(name) ? CollectionsMarshal.GetValueRefOrNullRef(_textures, name).Res : null;
    public AssetRef<Texture2D> GetTextureRef(string name) => _textures.TryGetValue(name, out var value) ? value : default;
    public Texture3D? GetTexture3D(string name) => _textures3D.ContainsKey(name) ? CollectionsMarshal.GetValueRefOrNullRef(_textures3D, name).Res : null;
    public AssetRef<Texture3D> GetTexture3DRef(string name) => _textures3D.TryGetValue(name, out var value) ? value : default;
    public Texture2DArray? GetTexture2DArray(string name) => _textures2DArray.ContainsKey(name) ? CollectionsMarshal.GetValueRefOrNullRef(_textures2DArray, name).Res : null;
    public AssetRef<Texture2DArray> GetTexture2DArrayRef(string name) => _textures2DArray.TryGetValue(name, out var value) ? value : default;
    public Cubemap? GetTextureCube(string name) => _texturesCube.ContainsKey(name) ? CollectionsMarshal.GetValueRefOrNullRef(_texturesCube, name).Res : null;
    public AssetRef<Cubemap> GetTextureCubeRef(string name) => _texturesCube.TryGetValue(name, out var value) ? value : default;
    public GraphicsBuffer GetBuffer(string name) => _buffers.TryGetValue(name, out GraphicsBuffer value) ? value : null;
    public uint GetBufferBinding(string name) => _bufferBindings.TryGetValue(name, out uint value) ? value : 0;


    public void Clear()
    {
        InvalidateBatchHash();
        _textures.Clear();
        _textures3D.Clear();
        _textures2DArray.Clear();
        _texturesCube.Clear();
        _matrices.Clear();
        _matrixArr.Clear();
        _floatArr.Clear();
        _vector4Arr.Clear();
        _ints.Clear();
        _floats.Clear();
        _vectors2.Clear();
        _vectors3.Clear();
        _vectors4.Clear();
        _colors.Clear();
        _buffers.Clear();
        _bufferBindings.Clear();
        _recordedTextureHandles?.Clear();
    }

    internal void CaptureTextureHandles()
    {
        CaptureTextureHandles(_textures, TextureType.Texture2D);
        CaptureTextureHandles(_textures3D, TextureType.Texture3D);
        CaptureTextureHandles(_textures2DArray, TextureType.Texture2DArray);
        CaptureTextureHandles(_texturesCube, TextureType.TextureCubeMap);
    }

    private void CaptureTextureHandles<T>(Dictionary<string, AssetRef<T>> textures,
        TextureType type) where T : Texture
    {
        foreach (string name in textures.Keys)
        {
            ref AssetRef<T> reference = ref CollectionsMarshal.GetValueRefOrNullRef(textures, name);
            reference.Touch();
            if (TryGetRecordedTextureHandle(type, name, out _))
                continue;
            T? texture = reference.Res;
            if (texture.IsValid())
                (_recordedTextureHandles ??= new())[(type, name)] = new RecordedTextureBinding(
                    texture.Handle, texture is Texture2D colorTexture ? TextureSamplingMetadata.GetDecode(colorTexture) : 0f);
        }
    }

    internal bool TryGetRecordedTextureHandle(TextureType type, string name, out GraphicsTexture? handle)
    {
        handle = null;
        if (_directTextures is { } entries)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly var item = ref entries[i];
                if (item.Type != type || item.Name != name) continue;
                handle = item.Handle;
                return true;
            }
            return false;
        }
        if (_recordedTextureHandles == null || !_recordedTextureHandles.TryGetValue((type, name), out var binding))
            return false;
        handle = binding.Handle;
        return true;
    }

    internal bool TryGetRecordedTextureHandle(string name, out GraphicsTexture? handle)
    {
        if (_directTextures is { } entries)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Name != name) continue;
                handle = entries[i].Handle;
                return true;
            }
            handle = null;
            return false;
        }
        return TryGetRecordedTextureHandle(TextureType.Texture2D, name, out handle)
            || TryGetRecordedTextureHandle(TextureType.Texture2DArray, name, out handle)
            || TryGetRecordedTextureHandle(TextureType.Texture3D, name, out handle)
            || TryGetRecordedTextureHandle(TextureType.TextureCubeMap, name, out handle);
    }

    /// <summary>
    /// Fast zero-allocation check verifying that every texture referenced by <paramref name="source"/>
    /// (and every handle recorded on this snapshot) still resolves to the exact same live GPU handle
    /// and sRGB decode mode. Also touches AssetRefs so streaming LRU stays fresh.
    /// </summary>
    internal bool AreRecordedTexturesCurrent(PropertyState source)
    {
        // The caller has checked the source version, shader and device. Keep
        // checking live handles and color space even on a second draw within
        // the same frame, including any textures supplied by shader defaults.
        if (_directTextures is { } entries)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly var item = ref entries[i];
                if (item.Source.AssetID != System.Guid.Empty || item.Handle.Handle == 0 ||
                    !ReferenceEquals(item.Source.GetLiveHandle(), item.Handle) ||
                    (item.Source is Texture2D color && item.Decode != TextureSamplingMetadata.GetDecode(color, item.Handle)))
                    return false;
            }
            return true;
        }
        if (!AreTextureDictCurrent(source._textures, TextureType.Texture2D, checkSrgbDecode: true)) return false;
        if (!AreTextureDictCurrent(source._textures3D, TextureType.Texture3D, checkSrgbDecode: false)) return false;
        if (!AreTextureDictCurrent(source._textures2DArray, TextureType.Texture2DArray, checkSrgbDecode: false)) return false;
        if (!AreTextureDictCurrent(source._texturesCube, TextureType.TextureCubeMap, checkSrgbDecode: false)) return false;

        if (_recordedTextureHandles != null)
        {
            foreach (KeyValuePair<(TextureType Type, string Name), RecordedTextureBinding> kv in _recordedTextureHandles)
            {
                if (kv.Value.Handle == null || kv.Value.Handle.Handle == 0)
                    return false;
            }
        }
        return true;
    }

    private bool AreTextureDictCurrent<T>(Dictionary<string, AssetRef<T>> sourceTextures, TextureType type,
        bool checkSrgbDecode) where T : Texture
    {
        if (sourceTextures.Count == 0)
            return true;

        foreach (string name in sourceTextures.Keys)
        {
            ref AssetRef<T> reference = ref CollectionsMarshal.GetValueRefOrNullRef(sourceTextures, name);
            reference.Touch();
            T? tex = reference.Res;
            RecordedTextureBinding binding = default;
            bool hasRecorded = _recordedTextureHandles != null
                && _recordedTextureHandles.TryGetValue((type, name), out binding);
            if (tex.IsValid())
            {
                if (!hasRecorded || !ReferenceEquals(binding.Handle, tex.Handle) || binding.Handle.Handle == 0)
                    return false;
                if (checkSrgbDecode && tex is Texture2D colorTex)
                {
                    float expectedDecode = TextureSamplingMetadata.GetDecode(colorTex);
                    if (binding.SrgbDecode != expectedDecode)
                        return false;
                }
            }
            else if (hasRecorded)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns an immutable cached snapshot for stable instance properties (zero allocation,
    /// zero dictionary copying, zero pool contention) or falls back to <see cref="PropertyStatePool"/>
    /// when the state mutates repeatedly within a single frame or carries buffers/arrays.
    /// </summary>
    internal PropertyState GetOrRentInstanceSnapshot(out bool shouldReturnToPool)
    {
        if (IsEmpty && _buffers.Count == 0 && _recordedTextureHandles == null)
        {
            shouldReturnToPool = false;
            return Empty;
        }

        if (HasMutableArrayOrBufferEntries)
        {
            shouldReturnToPool = true;
            return PropertyStatePool.RentSnapshot(this);
        }

        RHI.IGraphicsDevice? device = Graphics.Device;
        PropertyState? cached = _cachedInstanceSnapshot;
        if (cached != null
            && _cachedInstanceSnapshotVersion == _mutationVersion
            && ReferenceEquals(_cachedInstanceSnapshotDevice, device)
            && cached.AreRecordedTexturesCurrent(this))
        {
            shouldReturnToPool = false;
            return cached;
        }

        long frame = RenderStats.FrameIndex;
        if (_mutationVersion != _lastInstanceObservedMutationVersion)
        {
            if (frame <= _lastInstanceMutatedFrame + 1)
                _consecutiveInstanceMutationCount++;
            else
                _consecutiveInstanceMutationCount = 1;
            _lastInstanceMutatedFrame = frame;
            _lastInstanceObservedMutationVersion = _mutationVersion;
        }
        if (_consecutiveInstanceMutationCount >= 2 && _lastInstanceMutatedFrame == frame)
        {
            shouldReturnToPool = true;
            return PropertyStatePool.RentSnapshot(this);
        }

        PropertyState snapshot = new PropertyState();
        snapshot.ApplyOverride(this);
        snapshot.CaptureTextureHandles();
        snapshot.AssignSnapshotId();

        _cachedInstanceSnapshot = snapshot;
        _cachedInstanceSnapshotVersion = _mutationVersion;
        _cachedInstanceSnapshotDevice = device;
        shouldReturnToPool = false;
        return snapshot;
    }

    internal bool TryGetTextureSrgbDecode(string name, out float decode)
    {
        decode = 0f;
        if (!_textures.ContainsKey(name))
            return false;
        if (_recordedTextureHandles != null && _recordedTextureHandles.TryGetValue((TextureType.Texture2D, name), out var binding))
            decode = binding.SrgbDecode;
        else
            decode = TextureSamplingMetadata.GetDecode(CollectionsMarshal.GetValueRefOrNullRef(_textures, name).Res);
        return true;
    }

    internal GraphicsTexture? ResolveTextureHandle<T>(Dictionary<string, AssetRef<T>> textures,
        TextureType type, string name) where T : Texture
    {
        if (TryGetRecordedTextureHandle(type, name, out GraphicsTexture? recorded))
            return recorded;
        if (!textures.ContainsKey(name))
            return null;
        T? texture = CollectionsMarshal.GetValueRefOrNullRef(textures, name).Res;
        return texture.IsValid() ? texture.Handle : null;
    }

    internal void ApplyTextureDefaults(Shader shader)
    {
        ShaderProperty[] defaults = shader.PropertyArray;
        bool changed = false;
        for (int i = 0; i < defaults.Length; i++)
        {
            ShaderProperty property = defaults[i];
            if (property.PropertyType != ShaderPropertyType.Texture2D || _textures.ContainsKey(property.Name))
                continue;

            Texture2D? texture = property.Texture2DValue;
            if (texture.IsNotValid())
            {
                if (texture != null && texture.AssetID != System.Guid.Empty)
                    texture = AssetDatabase.Get(texture.AssetID) as Texture2D;
                if (texture.IsNotValid())
                    texture = Texture2D.LoadDefault(DefaultTexture.White);
                property.Texture2DValue = texture;
            }

            _textures[property.Name] = new AssetRef<Texture2D>(texture);
            changed = true;
        }

        for (int i = 0; i < defaults.Length; i++)
        {
            ShaderProperty property = defaults[i];
            if (property.PropertyType != ShaderPropertyType.Texture2DArray || _textures2DArray.ContainsKey(property.Name))
                continue;

            Texture2DArray? texture = property.Texture2DArrayValue;
            if (texture.IsNotValid())
                texture = Texture2DArray.White;
            property.Texture2DArrayValue = texture;
            _textures2DArray[property.Name] = new AssetRef<Texture2DArray>(texture);
            changed = true;
        }

        for (int i = 0; i < defaults.Length; i++)
        {
            ShaderProperty property = defaults[i];
            if (property.PropertyType != ShaderPropertyType.TextureCube || _texturesCube.ContainsKey(property.Name))
                continue;

            Cubemap? cube = property.TextureCubeValue;
            if (cube.IsNotValid())
                cube = Cubemap.White;
            property.TextureCubeValue = cube;
            _texturesCube[property.Name] = new AssetRef<Cubemap>(cube);
            changed = true;
        }
        if (changed) InvalidateBatchHash();
    }

    public void ApplyOverride(PropertyState properties)
    {
        if (ReferenceEquals(this, properties))
            return;
        InvalidateBatchHash();
        foreach (KeyValuePair<string, Color> item in properties._colors)
            SetColor(item.Key, item.Value);
        foreach (KeyValuePair<string, Float2> item in properties._vectors2)
            _vectors2[item.Key] = item.Value;
        foreach (KeyValuePair<string, Float3> item in properties._vectors3)
            _vectors3[item.Key] = item.Value;
        foreach (KeyValuePair<string, Float4> item in properties._vectors4)
            SetVector(item.Key, item.Value);
        foreach (KeyValuePair<string, float> item in properties._floats)
            _floats[item.Key] = item.Value;
        foreach (KeyValuePair<string, int> item in properties._ints)
            _ints[item.Key] = item.Value;
        foreach (KeyValuePair<string, Float4x4> item in properties._matrices)
            _matrices[item.Key] = item.Value;
        foreach (KeyValuePair<string, Float4x4[]> item in properties._matrixArr)
            _matrixArr[item.Key] = item.Value;
        foreach (KeyValuePair<string, float[]> item in properties._floatArr)
            _floatArr[item.Key] = item.Value;
        foreach (KeyValuePair<string, Float4[]> item in properties._vector4Arr)
            _vector4Arr[item.Key] = item.Value;
        foreach (KeyValuePair<string, AssetRef<Texture2D>> item in properties._textures)
            SetTexture(item.Key, item.Value);
        foreach (KeyValuePair<string, AssetRef<Texture3D>> item in properties._textures3D)
            SetTexture3D(item.Key, item.Value);
        foreach (KeyValuePair<string, AssetRef<Texture2DArray>> item in properties._textures2DArray)
            SetTexture2DArray(item.Key, item.Value);
        foreach (KeyValuePair<string, AssetRef<Cubemap>> item in properties._texturesCube)
            SetTextureCube(item.Key, item.Value);
        if (properties._recordedTextureHandles != null)
        {
            foreach (var item in properties._recordedTextureHandles)
                (_recordedTextureHandles ??= new())[item.Key] = item.Value;
        }
        foreach (KeyValuePair<string, GraphicsBuffer> item in properties._buffers)
            _buffers[item.Key] = item.Value;
        foreach (KeyValuePair<string, uint> item in properties._bufferBindings)
            _bufferBindings[item.Key] = item.Value;
    }

}

public partial class PropertyState
{
    internal static readonly GlobalPropertyTable<Color> s_globalColors = new();
    internal static readonly GlobalPropertyTable<Float2> s_globalVectors2 = new();
    internal static readonly GlobalPropertyTable<Float3> s_globalVectors3 = new();
    internal static readonly GlobalPropertyTable<Float4> s_globalVectors4 = new();
    internal static readonly GlobalPropertyTable<float> s_globalFloats = new();
    internal static readonly GlobalPropertyTable<int> s_globalInts = new();
    internal static readonly GlobalPropertyTable<Float4x4> s_globalMatrices = new();
    internal static readonly GlobalPropertyTable<System.Numerics.Matrix4x4[]> s_globalMatrixArr = new();
    internal static readonly GlobalPropertyTable<float[]> s_globalFloatArr = new();
    internal static readonly GlobalPropertyTable<Float4[]> s_globalVector4Arr = new();
    internal static readonly GlobalPropertyTable<Texture2D> s_globalTextures = new();
    internal static readonly GlobalPropertyTable<Texture3D> s_globalTextures3D = new();
    internal static readonly GlobalPropertyTable<Texture2DArray> s_globalTextures2DArray = new();
    internal static readonly GlobalPropertyTable<Cubemap> s_globalTexturesCube = new();
    internal static readonly GlobalPropertyTable<GraphicsBuffer> s_globalBuffers = new();
    internal static readonly GlobalPropertyTable<uint> s_globalBufferBindings = new();

    /// <summary>
    /// Synchronized lookups used by <see cref="Shaders.ShaderPass.UpdateLightingVariant"/> on the main
    /// thread while the render thread may be mutating or clearing <see cref="s_globalInts"/>.
    /// </summary>
    internal static bool AreBothLightRootsNegative() =>
        s_globalInts.TryGetValue("_StaticLightRoot", out int staticRoot) && staticRoot < 0 &&
        s_globalInts.TryGetValue("_DynamicLightRoot", out int dynamicRoot) && dynamicRoot < 0;

    // Global setters route through a one-op CommandBuffer so the dict mutation
    // runs on the render thread, ordered against draws and free of races with
    // backend-side property enumeration.
    public static void SetGlobalColor(string name, Color value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalColor");
        cmd.SetGlobalColor(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalVector(string name, Float2 value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalVec2");
        cmd.SetGlobalVector(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalVector(string name, Float3 value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalVec3");
        cmd.SetGlobalVector(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalVector(string name, Float4 value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalVec4");
        cmd.SetGlobalVector(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalFloat(string name, float value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalFloat");
        cmd.SetGlobalFloat(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalInt(string name, int value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalInt");
        cmd.SetGlobalInt(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalMatrix(string name, Float4x4 value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalMatrix");
        cmd.SetGlobalMatrix(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalMatrices(string name, Float4x4[] value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalMatrices");
        cmd.SetGlobalMatrices(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalTexture(string name, Texture2D value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalTexture");
        cmd.SetGlobalTexture(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalTexture3D(string name, Texture3D value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalTexture3D");
        cmd.SetGlobalTexture3D(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalTextureCube(string name, Cubemap? value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalTextureCube");
        cmd.SetGlobalTextureCube(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalTexture2DArray(string name, Texture2DArray? value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalTexture2DArray");
        cmd.SetGlobalTexture2DArray(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalFloatArray(string name, float[]? value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalFloatArray");
        cmd.SetGlobalFloatArray(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalVectorArray(string name, Float4[]? value)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalVectorArray");
        cmd.SetGlobalVectorArray(name, value); Graphics.Submit(cmd);
    }
    public static void SetGlobalBuffer(string name, GraphicsBuffer value, uint bindingPoint = 0)
    {
        using var cmd = Graphics.GetCommandBuffer("SetGlobalBuffer");
        cmd.SetGlobalBuffer(name, value, bindingPoint); Graphics.Submit(cmd);
    }

    // Render-thread-only direct mutations, invoked by executor handlers. Bypass the
    // CB plumbing so they don't recurse into another submit.
    internal static void SetGlobalColorInternal(string name, Color value)
    {
        s_globalVectors4.TryRemove(name, out _);
        s_globalColors[name] = value;
    }

    internal static void SetGlobalVector4Internal(string name, Float4 value)
    {
        s_globalColors.TryRemove(name, out _);
        s_globalVectors4[name] = value;
    }

    internal static void SetGlobalFloatArrayInternal(string name, float[]? value)
    {
        if (value == null)
        {
            s_globalFloatArr.TryRemove(name, out _);
            return;
        }
        var copy = new float[value.Length];
        System.Array.Copy(value, copy, value.Length);
        s_globalFloatArr[name] = copy;
    }

    internal static void SetGlobalVectorArrayInternal(string name, Float4[]? value)
    {
        if (value == null)
        {
            s_globalVector4Arr.TryRemove(name, out _);
            return;
        }
        var copy = new Float4[value.Length];
        System.Array.Copy(value, copy, value.Length);
        s_globalVector4Arr[name] = copy;
    }
    internal static void SetGlobalMatricesInternal(string name, Float4x4[] value)
    {
        if (!s_globalMatrixArr.TryGetValue(name, out System.Numerics.Matrix4x4[]? converted)
            || converted.Length != value.Length)
        {
            converted = new System.Numerics.Matrix4x4[value.Length];
            s_globalMatrixArr[name] = converted;
        }
        for (int i = 0; i < value.Length; i++)
            converted[i] = (System.Numerics.Matrix4x4)(Float4x4)value[i];
    }

    internal static void ClearGlobalsInternal()
    {
        s_globalTextures.Clear();
        s_globalTextures3D.Clear();
        s_globalTextures2DArray.Clear();
        s_globalTexturesCube.Clear();
        s_globalMatrices.Clear();
        s_globalInts.Clear();
        s_globalFloats.Clear();
        s_globalVectors2.Clear();
        s_globalVectors3.Clear();
        s_globalVectors4.Clear();
        s_globalColors.Clear();
        s_globalMatrixArr.Clear();
        s_globalFloatArr.Clear();
        s_globalVector4Arr.Clear();
        s_globalBuffers.Clear();
        s_globalBufferBindings.Clear();
    }

    // Global getters
    public static Color GetGlobalColor(string name) => s_globalColors.TryGetValue(name, out Color value) ? value : Color.White;
    public static Float2 GetGlobalVector2(string name) => s_globalVectors2.TryGetValue(name, out Float2 value) ? value : Float2.Zero;
    public static Float3 GetGlobalVector3(string name) => s_globalVectors3.TryGetValue(name, out Float3 value) ? value : Float3.Zero;
    public static Float4 GetGlobalVector4(string name) => s_globalVectors4.TryGetValue(name, out Float4 value) ? value : Float4.Zero;
    public static float GetGlobalFloat(string name) => s_globalFloats.TryGetValue(name, out float value) ? value : 0;
    public static int GetGlobalInt(string name) => s_globalInts.TryGetValue(name, out int value) ? value : 0;
    public static Float4x4 GetGlobalMatrix(string name) => s_globalMatrices.TryGetValue(name, out Float4x4 value) ? value : Float4x4.Identity;

    /// <summary>
    /// Read a global matrix array uploaded via <see cref="SetGlobalMatrices"/> (for example
    /// <c>_PointShadowMatrices</c> / <c>_SpotShadowMatrices</c>). Returns null when no array was
    /// uploaded for <paramref name="name"/>; the caller is responsible for sizing the destination.
    /// Stored as <see cref="System.Numerics.Matrix4x4"/> on the render thread; the conversion back
    /// to engine <see cref="Float4x4"/> is deferred to the caller so hot readers can keep it inline.
    /// </summary>
    public static System.Numerics.Matrix4x4[]? GetGlobalMatrices(string name) =>
        s_globalMatrixArr.TryGetValue(name, out System.Numerics.Matrix4x4[]? value) ? value : null;
    public static float[]? GetGlobalFloatArray(string name) =>
        s_globalFloatArr.TryGetValue(name, out float[]? value) ? value : null;
    public static Float4[]? GetGlobalVectorArray(string name) =>
        s_globalVector4Arr.TryGetValue(name, out Float4[]? value) ? value : null;
    public static Texture2D? GetGlobalTexture(string name) => s_globalTextures.TryGetValue(name, out Texture2D value) ? value : null;
    public static Texture3D? GetGlobalTexture3D(string name) => s_globalTextures3D.TryGetValue(name, out Texture3D value) ? value : null;
    public static Texture2DArray? GetGlobalTexture2DArray(string name) => s_globalTextures2DArray.TryGetValue(name, out Texture2DArray value) ? value : null;
    public static Cubemap? GetGlobalTextureCube(string name) => s_globalTexturesCube.TryGetValue(name, out Cubemap value) ? value : null;
    public static GraphicsBuffer GetGlobalBuffer(string name) => s_globalBuffers.TryGetValue(name, out GraphicsBuffer value) ? value : null;
    public static uint GetGlobalBufferBinding(string name) => s_globalBufferBindings.TryGetValue(name, out uint value) ? value : 0;

    public static void ClearGlobals()
    {
        using var cmd = Graphics.GetCommandBuffer("ClearAllGlobals");
        cmd.ClearAllGlobals();
        Graphics.Submit(cmd);
    }
}
