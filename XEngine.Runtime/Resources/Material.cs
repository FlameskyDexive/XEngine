// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

[CreateAssetMenu("Material", Extension = ".mat", Order = 1)]
public sealed class Material : EngineObject, ISerializationCallbackReceiver
{
    private static Shader s_defaultShader;

    /// <summary>
    /// Returns a new instance of a default Standalone Material
    /// </summary>
    public static Material DefaultMaterial
    {
        get
        {
            if (s_defaultShader.IsNotValid())
                s_defaultShader = Shader.LoadDefault(DefaultShader.Standard);
            var mat = new Material();
            mat.SetColor("_MainColor", Color.White);
            return mat;
        } 
    }

    /// <summary>
    /// Load a default embedded material returns a fresh clone every call so callers
    /// can freely mutate (SetTexture, SetFloat, ...) without stepping on each other.
    /// The underlying template is cached in <see cref="BuiltInAssets"/> so the .mat file
    /// is only deserialized once, but the returned instance is always yours to own.
    /// </summary>
    public static Material LoadDefault(DefaultMaterial material)
    {
        // Pull the shared template from the cache, then clone. Clone is a cheap deep-copy
        // of the property dictionaries + a shared shader reference materials are
        // configuration objects, not heavy resources.
        if (BuiltInAssets.Get(BuiltInAssets.GuidFor(material)) is Material template)
            return new Material(template);
        // Fallback if BuiltInAssets isn't initialized ParseDefault already returns a
        // fresh instance, no clone needed.
        return ParseDefault(material);
    }

    /// <summary>
    /// Raw deserialize of a default embedded material invoked by <see cref="BuiltInAssets"/>
    /// on first cache miss. Public callers should use <see cref="LoadDefault"/>.
    /// </summary>
    internal static Material ParseDefault(DefaultMaterial material)
    {
        string fileName = material switch
        {
            XEngine.Runtime.Resources.DefaultMaterial.Standard => "Standard.mat",
            XEngine.Runtime.Resources.DefaultMaterial.Particle => "Particle.mat",
            _ => throw new ArgumentException($"Unknown default material: {material}")
        };

        string resourcePath = $"Assets/Defaults/{fileName}";
        using Stream stream = EmbeddedResources.GetStream(resourcePath);
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd();
        var echo = EchoObject.ReadFromString(text);
        var mat = Serializer.Deserialize<Material>(echo);
        // AssetID/AssetPath/Name are set by BuiltInAssets.Get after this returns.
        return mat;
    }

    [SerializeField]
    private AssetRef<Shader> _shader;

    public Shader? Shader
    {
        get { EnsureNotDisposed(); return _shader.Res; }
        set { EnsureNotDisposed(); SetShader(value); }
    }

    /// <summary>The shader as an <see cref="AssetRef{Shader}"/>, for asset-reference editing.
    /// A material must always have a shader, so assigning an empty ref is ignored.</summary>
    public AssetRef<Shader> ShaderRef
    {
        get { EnsureNotDisposed(); return _shader; }
        set { EnsureNotDisposed(); if (value.Res != null) SetShader(value.Res); }
    }

    [SerializeField]
    public PropertyState _properties;

    /// <summary>Names of properties the user has explicitly set (vs auto-filled
    /// shader defaults). When the shader's defaults change, only NON-overridden
    /// entries get refreshed user customizations are preserved. Without this,
    /// stale defaults stick around forever.</summary>
    [SerializeField]
    public HashSet<string> _overrides = new();

    /// <summary>Keywords the user enabled in the inspector (<c>[Toggle(_KW)]</c>, <c>[KeywordEnum]</c>).
    /// Unlike <see cref="_localKeywords"/>, which is not serialized, these survive save and reload
    /// and are re-applied in <see cref="OnAfterDeserialize"/>. Materials without them keep their
    /// previous on-disk text because the list is only written when non-empty.</summary>
    [SerializeField, SerializeIf(nameof(HasUserKeywords))]
    public List<string> _userKeywords = new();

    private bool HasUserKeywords() => _userKeywords != null && _userKeywords.Count != 0;

    /// <summary>The render queue from which a material draws in the transparent bucket.</summary>
    public const int TransparentQueueStart = 2500;

    /// <summary>The material render queue. −1 leaves the bucket to the shader: its passes keep their
    /// own tags, and a material whose <see cref="SurfaceTypeProperty"/> is Transparent draws in the transparent
    /// bucket. Any other value sorts the shader's opaque and transparent passes by that queue instead (0–2499
    /// opaque: Geometry 2000, AlphaTest 2450; 2500 and up transparent: Transparent 3000, Overlay 4000).</summary>
    [SerializeField, SerializeIf(nameof(HasCustomRenderQueue))]
    public int _renderQueue = -1;

    private bool HasCustomRenderQueue() => _renderQueue >= 0;

    public int RenderQueue
    {
        get { EnsureNotDisposed(); return _renderQueue; }
        set { EnsureNotDisposed(); _renderQueue = value >= 0 ? value : -1; MarkDirty(); }
    }

    /// <summary>The shader property holding the material surface type (0 Opaque, 1 Transparent).</summary>
    public const string SurfaceTypeProperty = "_Surface";

    /// <summary>The shader property that turns shadow casting off for a material (the "Cast Shadows" surface option).</summary>
    public const string CastShadowsProperty = "_CastShadows";
    // The two lookups below are cached against the uniform-state hash, so the render loop does not search the
    // property dictionary per object per frame.
    [SerializeIgnore] private ulong _surfaceStateHash;
    [SerializeIgnore] private int _surfaceTransparent = -1;
    [SerializeIgnore] private ulong _castShadowsHash;
    [SerializeIgnore] private int _castShadows = -1;

    /// <summary>True while the material's <see cref="SurfaceTypeProperty"/> selects Transparent.</summary>
    public bool TransparentSurface
    {
        get
        {
            EnsureNotDisposed();
            ulong hash = GetStateHash();
            if (_surfaceTransparent < 0 || _surfaceStateHash != hash)
            {
                _surfaceTransparent = _properties.GetFloat(SurfaceTypeProperty, 0f) >= .5f ? 1 : 0;
                _surfaceStateHash = hash;
            }
            return _surfaceTransparent == 1;
        }
    }

    /// <summary>The queue the pipeline sorts the material by: <see cref="RenderQueue"/> when set, otherwise
    /// the transparent queue for a transparent surface and −1 (the shader's own tags) for everything else.</summary>
    internal int RenderBucket => _renderQueue >= 0 ? _renderQueue : TransparentSurface ? TransparentQueueStart : -1;

    /// <summary>False once the material sets <see cref="CastShadowsProperty"/> to 0. Shaders that never declare
    /// the property always cast.</summary>
    public bool CastShadows
    {
        get
        {
            EnsureNotDisposed();
            ulong hash = GetStateHash();
            if (_castShadows < 0 || _castShadowsHash != hash)
            {
                _castShadows = _properties.HasFloat(CastShadowsProperty) && _properties.GetFloat(CastShadowsProperty) < .5f ? 0 : 1;
                _castShadowsHash = hash;
            }
            return _castShadows == 1;
        }
    }

    [SerializeIgnore]
    internal Dictionary<string, bool> _localKeywords;

    [SerializeIgnore]
    private string? _keywordKey;

    // Static, skinned, and GPU-instanced draws frequently alternate on the same material
    // (Prepass / Opaque / Shadows / Transparent). Keep all four (SKINNED, GPU_INSTANCING)
    // canonical keys cached while every other keyword remains unchanged.
    [SerializeIgnore] private string? _kwKey00; // !SKINNED, !GPU_INSTANCING
    [SerializeIgnore] private string? _kwKey01; // !SKINNED,  GPU_INSTANCING
    [SerializeIgnore] private string? _kwKey10; //  SKINNED, !GPU_INSTANCING
    [SerializeIgnore] private string? _kwKey11; //  SKINNED,  GPU_INSTANCING
    [SerializeIgnore] private Shader? _keywordShader;
    [SerializeIgnore] private object? _keywordSetIdentity;
    [SerializeIgnore] private long _keywordGlobalVersion = -1;
    // The public constructor intentionally keeps the caller's dictionary. External mutation
    // has no notification, so keep the historical rebuild-on-switch behavior for that case.
    [SerializeIgnore] private bool _externallyOwnedKeywords;
    // Packed 12-bit cache of mesh/draw keywords set via ApplyMeshKeywords so consecutive draws
    // with identical mesh vertex layouts skip all 12 Dictionary<string, bool> lookups.
    [SerializeIgnore] private int _meshKeywordMask = -1;
    [SerializeIgnore] private bool _applyingMeshKeywords;

    internal long PropertyMutationVersion => _properties.MutationVersion;

    // Monotonic global counter bumped whenever any Material mutates, plus a filtered counter
    // bumped only by materials tracked inside SurfaceCacheGeometrySynchronizer so per-frame
    // post-processing / GI composite material mutations never defeat the O(1) GI sync check.
    private static long s_globalMutationVersion;
    private static long s_surfaceCacheMaterialMutationVersion;
    internal static long GlobalMutationVersion => System.Threading.Volatile.Read(ref s_globalMutationVersion);
    internal static long SurfaceCacheMaterialMutationVersion => System.Threading.Volatile.Read(ref s_surfaceCacheMaterialMutationVersion);
    [SerializeIgnore] internal bool _isTrackedBySurfaceCache;

    // Version-cached immutable render snapshot (SRP-Batcher-style): unchanged materials share
    // a single pre-resolved PropertyState snapshot across all passes and frames (zero copy,
    // zero PropertyStatePool churn). Materials mutated repeatedly in one frame or on consecutive
    // frames (e.g. Blit / PostFX / SCGI composite helpers) fall back to PropertyStatePool.
    [SerializeIgnore] private PropertyState? _cachedRenderSnapshot;
    [SerializeIgnore] private PropertyState? _cachedSnapshotSource;
    [SerializeIgnore] private long _cachedSnapshotMutationVersion = -1;
    [SerializeIgnore] private Shader? _cachedSnapshotShader;
    [SerializeIgnore] private ShaderProperty[]? _cachedSnapshotShaderProps;
    [SerializeIgnore] private RHI.IGraphicsDevice? _cachedSnapshotDevice;
    [SerializeIgnore] private long _lastObservedMutationVersion = -1;
    [SerializeIgnore] private long _lastMutatedFrame = -2;
    [SerializeIgnore] private int _consecutiveMutationCount;

    // Material batching optimization: materials with identical state (uniforms) are batched together
    // to minimize GPU state changes. The hash represents the current uniform values.
    [SerializeIgnore]
    private ulong _stateHash;
    [SerializeIgnore] private PropertyState? _hashedSource;
    [SerializeIgnore] private long _hashedVersion;

    // Dirty flag tracks when material properties have changed, triggering hash recalculation
    [SerializeIgnore]
    private bool _isDirty = true;


    public Material() : base("New Material")
    {
        _properties = new();
        _localKeywords = [];
        // Default to Standard shader so new materials are immediately usable
        var standard = Shader.LoadDefault(DefaultShader.Standard);
        if (standard != null)
            SetShader(standard);
    }

    public Material(Shader shader, PropertyState? properties = null, Dictionary<string, bool>? keywords = null) : base("New Material")
    {
        ArgumentNullException.ThrowIfNull(shader);

        _properties = new();
        _localKeywords = keywords ?? [];
        _externallyOwnedKeywords = keywords != null;

        Shader = shader;
        if (properties != null)
            _properties.ApplyOverride(properties);
    }

    /// <summary>
    /// Copy constructor deep-clone every property value + a fresh keyword dict. The
    /// <see cref="Shader"/> reference is shared (shaders are immutable after parse).
    /// Use this when you need a mutable material seeded from <see cref="LoadDefault"/>
    /// or any other shared material so your mutations don't leak to other callers.
    /// </summary>
    public Material(Material source) : base(source?.Name ?? "New Material")
    {
        ArgumentNullException.ThrowIfNull(source);

        _shader = source._shader;
        _properties = new PropertyState(source._properties);
        _localKeywords = new Dictionary<string, bool>(source._localKeywords ?? []);
        _userKeywords = new List<string>(source._userKeywords ?? []);
        _renderQueue = source._renderQueue;
    }

    /// <summary>Returns a deep copy of this material (see <see cref="Material(Material)"/>).</summary>
    public Material Clone() { EnsureNotDisposed(); return new Material(this); }

    /// <summary>
    /// Resolve shader and explicitly assigned textures without substituting white masks while
    /// streaming. Returns false until ready. Optional scene ownership keeps prewarmed assets
    /// resident even when the effect using this material is pooled/inactive.
    /// </summary>
    public bool PrepareRenderAssets(Scene? owner = null)
    {
        EnsureNotDisposed();
        if (owner != null) _shader.LockToScene(owner);
        // Ask for every binding on the first pass, even when the shader is still streaming.
        bool shaderReady = _shader.Res != null;
        // Runtime-created immutable bindings are already resolved. Check each
        // source for disposal and incomplete uploads. Always lock assets when
        // requested, and keep GUID-backed references on the streaming path.
        if (owner == null && ReferenceEquals(_cachedSnapshotSource, _properties)
            && _cachedSnapshotMutationVersion == _properties.MutationVersion
            && _cachedRenderSnapshot is { DirectTexturesReady: true })
            return shaderReady;
        return shaderReady & _properties.PrepareTextures(owner);
    }

    private void ClearKeywordKeyCache()
    {
        _keywordKey = null;
        _kwKey00 = null;
        _kwKey01 = null;
        _kwKey10 = null;
        _kwKey11 = null;
        _keywordShader = null;
        _keywordSetIdentity = null;
        _keywordGlobalVersion = -1;
        if (!_applyingMeshKeywords)
            _meshKeywordMask = -1;
    }

    private int GetFastKeywordSlot()
    {
        bool skinned = _localKeywords.TryGetValue("SKINNED", out bool s) && s;
        bool instanced = _localKeywords.TryGetValue("GPU_INSTANCING", out bool i) && i;
        return (skinned ? 2 : 0) | (instanced ? 1 : 0);
    }

    private void StoreFastKeywordSlot(int slot, string key)
    {
        switch (slot)
        {
            case 0: _kwKey00 = key; break;
            case 1: _kwKey01 = key; break;
            case 2: _kwKey10 = key; break;
            default: _kwKey11 = key; break;
        }
    }

    private string? LoadFastKeywordSlot(int slot) => slot switch
    {
        0 => _kwKey00,
        1 => _kwKey01,
        2 => _kwKey10,
        _ => _kwKey11,
    };

    internal string KeywordKey
    {
        get
        {
            Shader? shader = Shader;
            object? keywordSetIdentity = shader?.KeywordSetIdentity;
            long globalVersion = Shader.GlobalKeywordVersion;
            if (!ReferenceEquals(_keywordShader, shader) ||
                !ReferenceEquals(_keywordSetIdentity, keywordSetIdentity) ||
                _keywordGlobalVersion != globalVersion)
            {
                _keywordKey = null;
                _kwKey00 = null;
                _kwKey01 = null;
                _kwKey10 = null;
                _kwKey11 = null;
                _keywordShader = shader;
                _keywordSetIdentity = keywordSetIdentity;
                _keywordGlobalVersion = globalVersion;
            }
            if (_keywordKey != null)
                return _keywordKey;
            string built = shader?.BuildKeywordKey(_localKeywords) ??
                Rendering.Shaders.ShaderPass.BuildKeywordKey(_localKeywords);
            _keywordKey = built;
            if (!_externallyOwnedKeywords)
                StoreFastKeywordSlot(GetFastKeywordSlot(), built);
            return built;
        }
    }

    public void SetKeyword(string keyword, bool value)
    {
        EnsureNotDisposed();
        if (_localKeywords.TryGetValue(keyword, out bool current) && current == value)
            return;
        if (!_applyingMeshKeywords)
            _meshKeywordMask = -1;

        if ((keyword == "SKINNED" || keyword == "GPU_INSTANCING") && !_externallyOwnedKeywords)
        {
            if (_keywordKey != null)
                StoreFastKeywordSlot(GetFastKeywordSlot(), _keywordKey);
            _localKeywords[keyword] = value;
            _keywordKey = LoadFastKeywordSlot(GetFastKeywordSlot());
            return;
        }
        _localKeywords[keyword] = value;
        ClearKeywordKeyCache();
    }

    internal void SetGpuInstancingKeyword(bool value)
    {
        EnsureNotDisposed();
        if (!_externallyOwnedKeywords && _meshKeywordMask >= 0)
        {
            bool cur = (_meshKeywordMask & (1 << 11)) != 0;
            if (cur == value)
                return;
            _applyingMeshKeywords = true;
            try
            {
                SetKeyword("GPU_INSTANCING", value);
                _meshKeywordMask = value ? (_meshKeywordMask | (1 << 11)) : (_meshKeywordMask & ~(1 << 11));
            }
            finally
            {
                _applyingMeshKeywords = false;
            }
            return;
        }
        SetKeyword("GPU_INSTANCING", value);
    }

    /// <summary>
    /// Applies all 12 mesh/draw vertex-layout keywords in a single bitmask-cached step so
    /// consecutive batches sharing the same mesh attribute layout avoid 12 dictionary lookups.
    /// </summary>
    internal void ApplyMeshKeywords(Mesh mesh, bool isSkinned, bool hasBlendShapes, bool gpuInstancing)
    {
        EnsureNotDisposed();
        int mask =
            (mesh.HasNormals ? (1 << 0) : 0) |
            (mesh.HasTangents ? (1 << 1) : 0) |
            (mesh.HasUV ? (1 << 2) : 0) |
            (mesh.HasUV2 ? (1 << 3) : 0) |
            (mesh.HasUV3 ? (1 << 4) : 0) |
            (mesh.HasUV4 ? (1 << 5) : 0) |
            ((mesh.HasColors || mesh.HasColors32) ? (1 << 6) : 0) |
            (mesh.HasBoneIndices ? (1 << 7) : 0) |
            (mesh.HasBoneWeights ? (1 << 8) : 0) |
            (isSkinned ? (1 << 9) : 0) |
            (hasBlendShapes ? (1 << 10) : 0) |
            (gpuInstancing ? (1 << 11) : 0);

        if (!_externallyOwnedKeywords && _meshKeywordMask == mask)
            return;

        int prev = _externallyOwnedKeywords ? -1 : _meshKeywordMask;
        int diff = prev < 0 ? 0xFFF : (prev ^ mask);
        _applyingMeshKeywords = true;
        try
        {
            if ((diff & (1 << 0)) != 0) SetKeyword("HAS_NORMALS", (mask & (1 << 0)) != 0);
            if ((diff & (1 << 1)) != 0) SetKeyword("HAS_TANGENTS", (mask & (1 << 1)) != 0);
            if ((diff & (1 << 2)) != 0) SetKeyword("HAS_UV", (mask & (1 << 2)) != 0);
            if ((diff & (1 << 3)) != 0) SetKeyword("HAS_UV2", (mask & (1 << 3)) != 0);
            if ((diff & (1 << 4)) != 0) SetKeyword("HAS_UV3", (mask & (1 << 4)) != 0);
            if ((diff & (1 << 5)) != 0) SetKeyword("HAS_UV4", (mask & (1 << 5)) != 0);
            if ((diff & (1 << 6)) != 0) SetKeyword("HAS_COLORS", (mask & (1 << 6)) != 0);
            if ((diff & (1 << 7)) != 0) SetKeyword("HAS_BONEINDICES", (mask & (1 << 7)) != 0);
            if ((diff & (1 << 8)) != 0) SetKeyword("HAS_BONEWEIGHTS", (mask & (1 << 8)) != 0);
            if ((diff & (1 << 9)) != 0) SetKeyword("SKINNED", (mask & (1 << 9)) != 0);
            if ((diff & (1 << 10)) != 0) SetKeyword("BLENDSHAPES", (mask & (1 << 10)) != 0);
            if ((diff & (1 << 11)) != 0) SetKeyword("GPU_INSTANCING", (mask & (1 << 11)) != 0);
            if (!_externallyOwnedKeywords)
                _meshKeywordMask = mask;
        }
        finally
        {
            _applyingMeshKeywords = false;
        }
    }

    /// <summary>
    /// Returns a version-cached immutable snapshot of this material's resolved properties and
    /// texture handles (zero dictionary copies, zero pool churn for stable scene materials).
    /// Materials mutated multiple times in one frame fall back to <see cref="PropertyStatePool"/>.
    /// </summary>
    internal PropertyState GetOrRentRenderSnapshot(Shader shader, out bool shouldReturnToPool)
    {
        if (shader == null || _properties.HasMutableArrayOrBufferEntries)
        {
            shouldReturnToPool = true;
            return PropertyStatePool.RentMaterialSnapshot(_properties, shader!);
        }

        RHI.IGraphicsDevice? device = Graphics.Device;
        ShaderProperty[] shaderProps = shader.PropertyArray;
        long mutationVer = _properties.MutationVersion;
        PropertyState? cached = _cachedRenderSnapshot;
        if (cached != null
            && ReferenceEquals(_cachedSnapshotSource, _properties)
            && _cachedSnapshotMutationVersion == mutationVer
            && ReferenceEquals(_cachedSnapshotShader, shader)
            && ReferenceEquals(_cachedSnapshotShaderProps, shaderProps)
            && ReferenceEquals(_cachedSnapshotDevice, device)
            && cached.AreRecordedTexturesCurrent(_properties))
        {
            shouldReturnToPool = false;
            return cached;
        }

        long frame = RenderStats.FrameIndex;
        if (mutationVer != _lastObservedMutationVersion)
        {
            if (frame <= _lastMutatedFrame + 1)
                _consecutiveMutationCount++;
            else
                _consecutiveMutationCount = 1;
            _lastMutatedFrame = frame;
            _lastObservedMutationVersion = mutationVer;
        }
        // A later pass can mutate a material after its first draw. Before that
        // pass runs again, the next frame observes yesterday's version. Keep
        // renting until a whole frame passes with no change, then cache again.
        if (_consecutiveMutationCount >= 2 && frame <= _lastMutatedFrame + 1)
        {
            shouldReturnToPool = true;
            return PropertyStatePool.RentMaterialSnapshot(_properties, shader);
        }

        PropertyState snapshot = new PropertyState();
        snapshot.ApplyOverride(_properties);
        snapshot.ApplyMaterialColorEncoding(shader);
        snapshot.ApplyTextureDefaults(shader);
        snapshot.CaptureTextureHandles();
        snapshot.AssignSnapshotId();

        _cachedRenderSnapshot = snapshot;
        _cachedSnapshotSource = _properties;
        _cachedSnapshotMutationVersion = mutationVer;
        _cachedSnapshotShader = shader;
        _cachedSnapshotShaderProps = shaderProps;
        _cachedSnapshotDevice = device;
        shouldReturnToPool = false;
        return snapshot;
    }

    /// <summary>Enables a keyword as a persistent user setting; see <see cref="_userKeywords"/>.</summary>
    public void EnableKeyword(string keyword) => SetUserKeyword(keyword, true);

    /// <summary>Disables a keyword as a persistent user setting; see <see cref="_userKeywords"/>.</summary>
    public void DisableKeyword(string keyword) => SetUserKeyword(keyword, false);

    private void SetUserKeyword(string keyword, bool value)
    {
        EnsureNotDisposed();
        SetKeyword(keyword, value);
        if (value)
        {
            if (!_userKeywords.Contains(keyword)) _userKeywords.Add(keyword);
        }
        else
        {
            _userKeywords.Remove(keyword);
        }
        MarkDirty();
    }

    /// <summary>True while <paramref name="keyword"/> is enabled, whether by the user or by the pipeline.</summary>
    public bool IsKeywordEnabled(string keyword)
    {
        EnsureNotDisposed();
        return _localKeywords != null && _localKeywords.TryGetValue(keyword, out bool enabled) && enabled;
    }

    // Every public Set marks the property as user-overridden so subsequent shader
    // default-refreshes won't stomp the user's value.
    public void SetColor(string name, Color value)        { EnsureNotDisposed(); _overrides.Add(name); _properties.SetColor(name, value); MarkDirty(); }
    public void SetVector(string name, Float2 value)      { EnsureNotDisposed(); _overrides.Add(name); _properties.SetVector(name, value); MarkDirty(); }
    public void SetVector(string name, Float3 value)      { EnsureNotDisposed(); _overrides.Add(name); _properties.SetVector(name, value); MarkDirty(); }
    public void SetVector(string name, Float4 value)      { EnsureNotDisposed(); _overrides.Add(name); _properties.SetVector(name, value); MarkDirty(); }
    public void SetFloat(string name, float value)        { EnsureNotDisposed(); _overrides.Add(name); _properties.SetFloat(name, value); MarkDirty(); }
    public void SetInt(string name, int value)            { EnsureNotDisposed(); _overrides.Add(name); _properties.SetInt(name, value); MarkDirty(); }
    public void SetMatrix(string name, Float4x4 value)    { EnsureNotDisposed(); _overrides.Add(name); _properties.SetMatrix(name, value); MarkDirty(); }
    public void SetFloatArray(string name, float[]? value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetFloatArray(name, value); MarkDirty(); }
    public void SetVectorArray(string name, Float4[]? value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetVectorArray(name, value); MarkDirty(); }
    public float[]? GetFloatArray(string name)            { EnsureNotDisposed(); return _properties.GetFloatArray(name); }
    public Float4[]? GetVectorArray(string name)          { EnsureNotDisposed(); return _properties.GetVectorArray(name); }
    public void SetTexture(string name, Texture2D value)  { EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture(name, value); MarkDirty(); }
    public void SetTexture(string name, AssetRef<Texture2D> value) { EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture(name, value); MarkDirty(); }
    public void SetTexture3D(string name, Texture3D value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture3D(name, value); MarkDirty(); }
    public void SetTexture3D(string name, AssetRef<Texture3D> value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture3D(name, value); MarkDirty(); }
    public void SetTexture2DArray(string name, Texture2DArray value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture2DArray(name, value); MarkDirty(); }
    public void SetTexture2DArray(string name, AssetRef<Texture2DArray> value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTexture2DArray(name, value); MarkDirty(); }
    public void SetTextureCube(string name, Cubemap value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTextureCube(name, value); MarkDirty(); }
    public void SetTextureCube(string name, AssetRef<Cubemap> value){ EnsureNotDisposed(); _overrides.Add(name); _properties.SetTextureCube(name, value); MarkDirty(); }

    /// <summary>The property-state key holding a texture's tiling/offset (<c>xy</c> tiling,
    /// <c>zw</c> offset), e.g. <c>_MainTex_ST</c>. A shader that declares this uniform samples it
    /// like any other material vector, so tiling needs no per-shader bookkeeping.</summary>
    public static string TextureScaleOffsetKey(string name) =>
        name == "_MainTex" ? "_MainTex" + ShaderProperty.ScaleOffsetSuffix : name + ShaderProperty.ScaleOffsetSuffix;

    // The engine's own shaders (Default/Unlit, Default/Standard, …) keep the main texture's tiling and
    // offset in the float2 pair _Tiling / _Offset rather than in the float4 _MainTex_ST convention. For a shader
    // that declares the pair and not _MainTex_ST, the scale and offset of the main texture read and write
    // the pair, so one API serves both layouts.
    private const string TilingProperty = "_Tiling", OffsetProperty = "_Offset";
    [SerializeIgnore] private Shader? _tilingShader;
    [SerializeIgnore] private int _tilingPair = -1;

    private bool UsesTilingPair(string name)
    {
        if (name != "_MainTex") return false;
        Shader? shader = Shader;
        if (!ReferenceEquals(shader, _tilingShader))
        {
            _tilingShader = shader;
            bool tiling = false, offset = false, scaleOffset = false;
            if (shader != null)
                foreach (ShaderProperty property in shader.Properties)
                {
                    if (property.Name == TilingProperty && property.PropertyType == ShaderPropertyType.Vector2) tiling = true;
                    else if (property.Name == OffsetProperty && property.PropertyType == ShaderPropertyType.Vector2) offset = true;
                    else if (property.Name == "_MainTex_ST" && property.PropertyType == ShaderPropertyType.Vector4) scaleOffset = true;
                }
            _tilingPair = tiling && offset && !scaleOffset ? 1 : 0;
        }
        return _tilingPair == 1;
    }

    private bool StoresTilingPair(string name) => UsesTilingPair(name) && !_properties.HasVector4(TextureScaleOffsetKey(name));

    /// <summary>The property that holds the tiling of the texture property <paramref name="name"/>: the
    /// conventional <c>&lt;name&gt;_ST</c>, or <c>_Tiling</c> for a shader that uses the engine's float2 pair.</summary>
    public string TextureScaleField(string name) => StoresTilingPair(name) ? TilingProperty : TextureScaleOffsetKey(name);

    /// <summary>The property that holds the offset of the texture property <paramref name="name"/>: the
    /// conventional <c>&lt;name&gt;_ST</c>, or <c>_Offset</c> for a shader that uses the engine's float2 pair.</summary>
    public string TextureOffsetField(string name) => StoresTilingPair(name) ? OffsetProperty : TextureScaleOffsetKey(name);

    private Float4 GetScaleOffset(string name)
    {
        if (_properties.HasVector4(TextureScaleOffsetKey(name)))
            return _properties.GetVector4(TextureScaleOffsetKey(name));
        if (StoresTilingPair(name))
            return new Float4(_properties.HasVector2(TilingProperty) ? _properties.GetVector2(TilingProperty) : new Float2(1f, 1f),
                _properties.GetVector2(OffsetProperty));
        return new Float4(1f, 1f, 0f, 0f);
    }

    /// <summary>True once a tiling or offset was stored for this texture property.</summary>
    public bool HasTextureScaleOffset(string name)
    {
        EnsureNotDisposed();
        return _properties.HasVector4(TextureScaleOffsetKey(name))
            || (StoresTilingPair(name) && (_properties.HasVector2(TilingProperty) || _properties.HasVector2(OffsetProperty)));
    }

    public Float2 GetTextureScale(string name)
    {
        EnsureNotDisposed();
        Float4 value = GetScaleOffset(name);
        return new Float2(value.X, value.Y);
    }

    public Float2 GetTextureOffset(string name)
    {
        EnsureNotDisposed();
        Float4 value = GetScaleOffset(name);
        return new Float2(value.Z, value.W);
    }

    public void SetTextureScale(string name, Float2 value)
    {
        EnsureNotDisposed();
        if (StoresTilingPair(name)) { SetVector(TilingProperty, value); return; }
        Float4 current = GetScaleOffset(name);
        SetVector(TextureScaleOffsetKey(name), new Float4(value.X, value.Y, current.Z, current.W));
    }

    public void SetTextureOffset(string name, Float2 value)
    {
        EnsureNotDisposed();
        if (StoresTilingPair(name)) { SetVector(OffsetProperty, value); return; }
        Float4 current = GetScaleOffset(name);
        SetVector(TextureScaleOffsetKey(name), new Float4(current.X, current.Y, value.X, value.Y));
    }

    /// <summary>Forgets the stored tiling/offset so the texture returns to (1,1) / (0,0).</summary>
    public void ResetTextureScaleOffset(string name)
    {
        EnsureNotDisposed();
        _overrides.Remove(TextureScaleOffsetKey(name));
        _properties.RemoveProperty(TextureScaleOffsetKey(name));
        if (StoresTilingPair(name))
        {
            // Both entries go: the tiling and the offset share the one pair.
            _overrides.Remove(TilingProperty); _properties.RemoveProperty(TilingProperty);
            _overrides.Remove(OffsetProperty); _properties.RemoveProperty(OffsetProperty);
        }
        MarkDirty();
    }

    /// <summary>Forget the user override for <paramref name="name"/> next sync
    /// will refill it from the shader's current default. Useful for an inspector
    /// "revert to default" button.</summary>
    /// <remarks>
    /// Removes from BOTH the override set AND the backing <c>_properties</c> dict.
    /// If we only cleared <c>_overrides</c>, <c>ApplyMaterialUniforms</c> would still
    /// see the stale value in <c>_properties</c> and upload it anyway the defaults
    /// fill-in path only runs for keys not already in the property dict. This was a
    /// silent "revert does nothing" bug before.
    /// </remarks>
    public void RevertProperty(string name)
    {
        EnsureNotDisposed();
        _overrides.Remove(name);
        _properties?.RemoveProperty(name);
        MarkDirty();
    }

    /// <summary>True if the user has explicitly set this property (vs holding the
    /// shader's default value). Inspector uses this to highlight overridden fields.</summary>
    public bool IsOverridden(string name) { EnsureNotDisposed(); return _overrides.Contains(name); }

    #region Global Properties

    public static void SetGlobalColor(string name, Color value) => PropertyState.SetGlobalColor(name, value);
    public static void SetGlobalVector(string name, Float2 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalVector(string name, Float3 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalVector(string name, Float4 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalFloat(string name, float value) => PropertyState.SetGlobalFloat(name, value);
    public static void SetGlobalInt(string name, int value) => PropertyState.SetGlobalInt(name, value);
    public static void SetGlobalMatrix(string name, Float4x4 value) => PropertyState.SetGlobalMatrix(name, value);
    public static void SetGlobalTexture(string name, Texture2D value) => PropertyState.SetGlobalTexture(name, value);
    public static void SetGlobalTexture3D(string name, Texture3D value) => PropertyState.SetGlobalTexture3D(name, value);
    public static void SetGlobalTexture2DArray(string name, Texture2DArray? value) => PropertyState.SetGlobalTexture2DArray(name, value);
    public static void SetGlobalTextureCube(string name, Cubemap? value) => PropertyState.SetGlobalTextureCube(name, value);
    public static void SetGlobalFloatArray(string name, float[]? value) => PropertyState.SetGlobalFloatArray(name, value);
    public static void SetGlobalVectorArray(string name, Float4[]? value) => PropertyState.SetGlobalVectorArray(name, value);

    #endregion

    private void UpdatePropertyState(ShaderProperty property)
    {
        switch (property.PropertyType)
        {
            case ShaderPropertyType.Texture2D:
                _properties.SetTexture(property.Name, property.Texture2DValue);
                break;

            case ShaderPropertyType.Texture3D:
                _properties.SetTexture3D(property.Name, property.Texture3DValue);
                break;

            case ShaderPropertyType.Texture2DArray:
                _properties.SetTexture2DArray(property.Name, property.Texture2DArrayValue);
                break;

            case ShaderPropertyType.TextureCube:
                _properties.SetTextureCube(property.Name, property.TextureCubeValue);
                break;

            case ShaderPropertyType.Float:
                _properties.SetFloat(property.Name, (float)property);
                break;

            case ShaderPropertyType.Int:
                _properties.SetInt(property.Name, (int)property);
                break;

            case ShaderPropertyType.Vector2:
                _properties.SetVector(property.Name, (Float2)property);
                break;

            case ShaderPropertyType.Vector3:
                _properties.SetVector(property.Name, (Float3)property);
                break;

            case ShaderPropertyType.Vector4:
                _properties.SetVector(property.Name, (Float4)property);
                break;

            case ShaderPropertyType.Color:
                _properties.SetColor(property.Name, (Color)property);
                break;

            case ShaderPropertyType.Matrix:
                _properties.SetMatrix(property.Name, (Float4x4)property);
                break;
        }
    }


    internal void SetShader(Shader? shader)
    {
        ArgumentNullException.ThrowIfNull(shader);

        if (shader == _shader.Res)
            return;

        RestoreShaderReference(new AssetRef<Shader>(shader));
    }

    // Asset Undo must also restore an originally missing reference without replacing properties.
    internal void RestoreShaderReference(AssetRef<Shader> shader)
    {
        EnsureNotDisposed();
        _shader = shader;
        ClearKeywordKeyCache();
        _cachedRenderSnapshot = null;
        _cachedSnapshotSource = null;
        _hashedSource = null;
        // Intentionally do NOT pre-fill _properties with shader defaults defaults
        // are read live from the shader at access time (see DrawShaderProperty
        // fallback + ApplyMaterialUniformsWithDefaults). Pre-filling would mark
        // every default as an "override" once the material is serialized.
        MarkDirty();
    }

    /// <summary>
    /// Gets a hash representing the current material state (uniform values only, not keywords or shader).
    /// The hash is used by the renderer to batch objects with identical material properties together,
    /// minimizing GPU uniform binding overhead. The hash is cached and only recalculated when dirty.
    /// </summary>
    /// <returns>A 64-bit hash of all material uniform values</returns>
    public ulong GetStateHash()
    {
        EnsureNotDisposed();
        // Editors can replace the entire public property block. Its local
        // mutation count can equal that of an unrelated, older block.
        if (_isDirty || !ReferenceEquals(_hashedSource, _properties) || _hashedVersion != _properties.MutationVersion)
        {
            _stateHash = _properties.ComputeHash();
            _hashedSource = _properties;
            _hashedVersion = _properties.MutationVersion;
            _isDirty = false;
        }
        return _stateHash;
    }

    /// <summary>
    /// Marks the material as dirty, forcing a hash recalculation on next GetStateHash() call.
    /// Called automatically when any material property is modified.
    /// </summary>
    private void MarkDirty()
    {
        _isDirty = true;
        System.Threading.Interlocked.Increment(ref s_globalMutationVersion);
        if (_isTrackedBySurfaceCache)
            System.Threading.Interlocked.Increment(ref s_surfaceCacheMaterialMutationVersion);
    }

    public override void OnDispose()
    {
        _cachedRenderSnapshot = null;
        _cachedSnapshotSource = null;
        _hashedSource = null;
        System.Threading.Interlocked.Increment(ref s_globalMutationVersion);
        if (_isTrackedBySurfaceCache)
            System.Threading.Interlocked.Increment(ref s_surfaceCacheMaterialMutationVersion);
        base.OnDispose();
    }

    public void OnBeforeSerialize() { }

    public void OnAfterDeserialize()
    {
        // DeserializeInto can replace _shader on an existing material without calling SetShader.
        ClearKeywordKeyCache();
        _cachedRenderSnapshot = null;
        _cachedSnapshotSource = null;
        _hashedSource = null;
        MarkDirty();
        _localKeywords ??= [];
        _userKeywords ??= [];
        // User keywords are the only ones on disk; the pipeline re-derives its own on first draw.
        for (int i = 0; i < _userKeywords.Count; i++)
            _localKeywords[_userKeywords[i]] = true;
        // Migration: materials saved before the override-tracking model don't have
        // _overrides populated, but their _properties dictionary holds values the
        // user actually set. Treat every existing entry as an override so saved
        // values are preserved when the override-aware code paths take over.
        if (_overrides == null) _overrides = new HashSet<string>();
        if (_overrides.Count == 0 && _properties != null)
        {
            foreach (var name in _properties.EnumerateNames())
                _overrides.Add(name);
        }
        // No SyncShaderDefaults defaults are read live from the shader at access
        // time (see PropertyState.ApplyMaterialUniformsWithDefaults + the inspector's
        // DrawShaderProperty fallback). Materials only ever store overrides.
    }

    /// <summary>
    /// Refresh non-overridden properties from the shader's CURRENT defaults. Adds
    /// missing entries AND overwrites existing entries that aren't user-overridden,
    /// so changes to a property's default in the shader propagate immediately
    /// without dropping user customizations. Cheap enough to call every frame from
    /// the material inspector.
    /// </summary>
    public void SyncShaderDefaults()
    {
        EnsureNotDisposed();
        var shader = _shader.Res;
        if (shader == null) return;

        foreach (ShaderProperty prop in shader.Properties)
        {
            // User-set values are sacred leave them alone.
            if (_overrides.Contains(prop.Name)) continue;
            UpdatePropertyState(prop);
        }
    }

    /// <summary>True when the material's shader declares a property
    /// named <paramref name="name"/>, whether or not the material ever set it. UI runtimes probe a custom
    /// material this way to learn whether it carries their clip and stencil properties.</summary>
    public bool HasProperty(string name) => FindShaderProperty(name) != null;

    /// <summary>True when the shader declares <paramref name="name"/> with exactly <paramref name="type"/>.</summary>
    public bool HasProperty(string name, ShaderPropertyType type)
    {
        ShaderProperty? property = FindShaderProperty(name);
        return property != null && property.PropertyType == type;
    }

    private ShaderProperty? FindShaderProperty(string name)
    {
        EnsureNotDisposed();
        Shader? shader = Shader;
        if (shader == null) return null;
        foreach (ShaderProperty property in shader.PropertyArray)
            if (property.Name == name)
                return property;
        return null;
    }
}
