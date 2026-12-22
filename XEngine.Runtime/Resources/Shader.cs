// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>
/// The Shader class itself doesnt do much, It stores the properties of the shader and the shader code and Keywords.
/// This is used in conjunction with the Material class to create shader variants with the correct keywords and to render things
/// </summary>
public sealed class Shader : EngineObject, ISerializationCallbackReceiver
{
    [SerializeField]
    private ShaderProperty[] _properties;
    public IEnumerable<ShaderProperty> Properties { get { EnsureNotDisposed(); return _properties; } }
    internal ShaderProperty[] PropertyArray => _properties;

    // Derived from immutable declarations, never from bytecode (which can be shared by
    // shaders with different authoring metadata). Rebuilt on deserialize/reload.
    [SerializeIgnore]
    private ShaderProperty[] _srgbMaterialProperties = [];
    internal ShaderProperty[] SrgbMaterialProperties => _srgbMaterialProperties;


    [SerializeField]
    private ShaderPass[] _passes;
    public IEnumerable<ShaderPass> Passes { get { EnsureNotDisposed(); return _passes; } }

    /// <summary>Allocation-free view for per-frame iteration: foreach over the
    /// <see cref="Passes"/> interface boxes the array enumerator on every call, which the
    /// batch builder pays per material per pass per frame.</summary>
    internal ShaderPass[] PassArray { get { EnsureNotDisposed(); return _passes; } }

    [SerializeField]
    private string[] _offlineVariantKeys = [];

    [SerializeField]
    private string[] _offlineVariantKeywords = [];

    [SerializeField]
    private bool _hasOfflineVariantManifest;

    [SerializeField]
    private string _artifactName = "";

    [SerializeIgnore]
    private HashSet<string>? _offlineVariantKeywordSet;

    [SerializeIgnore]
    private bool _hasGBufferPass;

    [SerializeIgnore]
    private bool _hasPrepassPass;

    [SerializeIgnore]
    private bool _hasOpaquePass;

    [SerializeIgnore]
    private bool _hasTransparentPass;

    [SerializeIgnore]
    private bool _requiresOpaqueTexture;

    [SerializeIgnore]
    private bool _supportsSkinnedPaletteAtlas;

    private static int s_opaqueTextureShaderCount;

    /// <summary>True when any pass is tagged <c>LightMode=GBuffer</c> (Deferred path).</summary>
    public bool HasGBufferPass
    {
        get
        {
            EnsureNotDisposed();
            return _hasGBufferPass;
        }
    }

    /// <summary>True when any pass is tagged <c>LightMode=Prepass</c> (eligible for Depth Priming).</summary>
    internal bool HasPrepassPass => _hasPrepassPass;

    /// <summary>True when any pass tags <c>"RequireOpaqueTexture" = "True"</c> (water refraction / screen distortion),
    /// requesting a shared single-copy <c>_CameraOpaqueTexture</c> before transparent rendering.</summary>
    public bool RequiresOpaqueTexture
    {
        get
        {
            EnsureNotDisposed();
            return _requiresOpaqueTexture;
        }
    }

    /// <summary>True when any pass tags <c>"SkinnedInstancing" = "True"</c> or
    /// <c>"SkinnedPaletteAtlas" = "True"</c>, opting custom character shaders into
    /// <see cref="SkinnedPaletteAtlas"/> and <see cref="SkinnedInstanceBatch"/>.</summary>
    public bool SupportsSkinnedPaletteAtlas
    {
        get
        {
            EnsureNotDisposed();
            return _supportsSkinnedPaletteAtlas;
        }
    }

    internal static bool HasAnyOpaqueTextureShader => System.Threading.Volatile.Read(ref s_opaqueTextureShaderCount) > 0;

    /// <summary>True when the shader explicitly authors both an Opaque and a Transparent pass
    /// (for example 3-pass character hair with an opaque cutout core plus transparent alpha shells).
    /// Such shaders keep each pass in its authored bucket even when a material sets a custom render queue.</summary>
    internal bool HasMixedRenderOrders => _hasOpaquePass && _hasTransparentPass;

    /// <summary>
    /// Stable logical name used by offline shader artifacts. This remains the authored shader
    /// name even when a built-in asset registry assigns a shorter display name to <see cref="EngineObject.Name"/>.
    /// </summary>
    internal string ArtifactName => _artifactName;

    internal IReadOnlyList<string> OfflineVariantKeys => _offlineVariantKeys;
    internal bool HasOfflineVariantManifest => _hasOfflineVariantManifest;
    // Replaced when a deserialized manifest is rebuilt, including on an existing Shader instance.
    // Material uses identity only; it does not mutate or retain the set's contents independently.
    internal object? KeywordSetIdentity => _offlineVariantKeywordSet;


    private Dictionary<string, int> _nameIndexLookup = [];
    private Dictionary<string, List<int>> _tagIndexLookup = [];


    internal Shader() : base("New Shader") { }

    public Shader(
        string name,
        ShaderProperty[] properties,
        ShaderPass[] passes,
        string[]? offlineVariantKeys = null,
        string[]? offlineVariantKeywords = null) : base(name)
    {
        _properties = properties;
        _passes = passes;
        _offlineVariantKeys = offlineVariantKeys ?? [];
        _offlineVariantKeywords = offlineVariantKeywords ?? [];
        _hasOfflineVariantManifest = offlineVariantKeys != null || offlineVariantKeywords != null;
        _artifactName = name;

        OnAfterDeserialize();
    }

    private void RegisterPass(ShaderPass pass, int index)
    {
        pass.SetShaderName(_artifactName);
        pass.SetOfflineVariantKeywords(_offlineVariantKeywords, _hasOfflineVariantManifest);

        if (!string.IsNullOrWhiteSpace(pass.Name))
        {
            if (!_nameIndexLookup.TryAdd(pass.Name, index))
                throw new InvalidOperationException($"Pass with name {pass.Name} conflicts with existing pass at index {_nameIndexLookup[pass.Name]}. Ensure no two passes have equal names.");
        }

        foreach (KeyValuePair<string, string> pair in pass.Tags)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;

            if (!_tagIndexLookup.TryGetValue(pair.Key, out _))
                _tagIndexLookup.Add(pair.Key, []);

            _tagIndexLookup[pair.Key].Add(index);
        }

        if (pass.HasTag("LightMode", "GBuffer"))
            _hasGBufferPass = true;
        if (pass.HasTag("LightMode", "Prepass"))
            _hasPrepassPass = true;
        if (pass.HasTag("RenderOrder", "Opaque"))
            _hasOpaquePass = true;
        if (pass.HasTag("RenderOrder", "Transparent"))
            _hasTransparentPass = true;
        if (pass.HasTag("RequireOpaqueTexture", "True") || pass.HasTag("RequiresOpaqueTexture", "True"))
            _requiresOpaqueTexture = true;
        if (pass.HasTag("SkinnedInstancing", "True") || pass.HasTag("SkinnedPaletteAtlas", "True"))
            _supportsSkinnedPaletteAtlas = true;
    }

    public ShaderPass GetPass(int passIndex)
    {
        EnsureNotDisposed();
        passIndex = Maths.Clamp(passIndex, 0, _passes.Length - 1);
        return _passes[passIndex];
    }

    public ShaderPass GetPass(string passName)
    {
        EnsureNotDisposed();
        return _passes[GetPassIndex(passName)];
    }

    public int GetPassIndex(string passName)
    {
        EnsureNotDisposed();
        return _nameIndexLookup.GetValueOrDefault(passName, -1);
    }

    public int? GetPassWithTag(string tag, string? tagValue = null)
    {
        EnsureNotDisposed();
        List<int> passes = GetPassesWithTag(tag, tagValue);
        return passes.Count > 0 ? passes[0] : null;
    }

    public List<int> GetPassesWithTag(string tag, string? tagValue = null)
    {
        EnsureNotDisposed();
        List<int> passes = [];

        if (_tagIndexLookup.TryGetValue(tag, out List<int> passesWithTag))
        {
            foreach (int index in passesWithTag)
            {
                ShaderPass pass = _passes[index];

                if (pass.HasTag(tag, tagValue))
                    passes.Add(index);
            }
        }

        return passes;
    }

    /// <summary>
    /// Loads a shader from a file path
    /// </summary>
    public static Shader LoadFromFile(string filePath)
    {
        if (!System.IO.File.Exists(filePath))
            throw new System.IO.FileNotFoundException($"Shader file not found: {filePath}");

        string shaderCode = System.IO.File.ReadAllText(filePath);

        if (!AssetImporting.ShaderParser.ParseShader(filePath, shaderCode, path =>
        {
            // Include resolver for #include directives
            string? absolutePath = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(filePath)!, path));
            if (System.IO.File.Exists(absolutePath))
                return System.IO.File.ReadAllText(absolutePath);

            // Then try embedded resources (for default includes like VertexAttributes, Fragment, etc.)
            try
            {
                return EmbeddedResources.ReadAllText(path);
            }
            catch
            {
                // Also try with Assets/Defaults/ prefix
                try
                {
                    return EmbeddedResources.ReadAllText($"Assets/Defaults/{path}");
                }
                catch
                {
                    return null;
                }
            }
        }, out Shader? shader))
        {
            throw new System.Exception($"Failed to parse shader: {filePath}");
        }

        if (shader.IsNotValid())
            throw new System.Exception($"Shader parsing returned null: {filePath}");

        shader.AssetPath = filePath;
        return shader;
    }

    /// <summary>
    /// Get the shared instance of a default embedded shader. Returns the same instance
    /// across the whole app so ShaderPass variant caches aren't defeated by repeated
    /// re-parsing the parse happens exactly once per shader enum value.
    /// </summary>
    public static Shader LoadDefault(DefaultShader shader)
    {
        if (BuiltInAssets.Get(BuiltInAssets.GuidFor(shader)) is Shader cached)
            return cached;
        // BuiltInAssets.Initialize() hasn't run, or the loader errored parse directly
        // as a last resort so this method never silently returns null.
        return ParseDefault(shader);
    }

    /// <summary>
    /// Raw parse of a default embedded shader invoked by <see cref="BuiltInAssets"/>
    /// on the first cache miss. Public callers should use <see cref="LoadDefault"/>.
    /// </summary>
    internal static Shader ParseDefault(DefaultShader shader)
    {
        string fileName = shader.ToString();

        string resourcePath = $"Assets/Defaults/{fileName}.shader";
        string shaderCode = EmbeddedResources.ReadAllText(resourcePath);

        if (!AssetImporting.ShaderParser.ParseShader(resourcePath, shaderCode, path =>
        {
            // Include resolver for embedded resources
            try
            {
                return EmbeddedResources.ReadAllText(path);
            }
            catch
            {
                return null;
            }
        }, out Shader? result))
        {
            throw new System.Exception($"Failed to parse default shader: {shader}");
        }

        if (result.IsNotValid())
            throw new System.Exception($"Default shader parsing returned null: {shader}");

        // AssetID/AssetPath/Name are set by BuiltInAssets.Get after the loader returns,
        // so we don't set them here keeping the raw parse free of registry coupling.
        return result;
    }

    /// <summary>
    /// Loads a default shader include file (for use by shader parser)
    /// </summary>
    internal static string LoadDefaultInclude(DefaultShaderInclude include)
    {
        string fileName = include.ToString();

        return EmbeddedResources.ReadAllText($"Assets/Defaults/{fileName}.glsl");
    }

    public void OnBeforeSerialize() { }

    public void OnAfterDeserialize()
    {
        // Callbacks can refresh an existing Shader. Rebuild indexes from this
        // declaration set so old names and tag entries cannot survive the reload.
        _nameIndexLookup.Clear();
        _tagIndexLookup.Clear();
        int colorCount = 0;
        for (int i = 0; i < _properties.Length; i++)
            if (_properties[i].PropertyType == ShaderPropertyType.Color &&
                _properties[i].ColorEncoding == ShaderColorEncoding.Srgb)
                colorCount++;
        _srgbMaterialProperties = colorCount == 0 ? [] : new ShaderProperty[colorCount];
        int colorIndex = 0;
        for (int i = 0; i < _properties.Length && colorIndex < colorCount; i++)
            if (_properties[i].PropertyType == ShaderPropertyType.Color &&
                _properties[i].ColorEncoding == ShaderColorEncoding.Srgb)
                _srgbMaterialProperties[colorIndex++] = _properties[i];

        _offlineVariantKeys ??= [];
        _offlineVariantKeywords ??= [];
        if (_offlineVariantKeys.Length > 0 || _offlineVariantKeywords.Length > 0)
            _hasOfflineVariantManifest = true;
        if (string.IsNullOrWhiteSpace(_artifactName))
            _artifactName = Name;
        _offlineVariantKeywordSet = _hasOfflineVariantManifest
            ? new HashSet<string>(_offlineVariantKeywords, StringComparer.Ordinal)
            : null;
        bool wasOpaqueTexture = _requiresOpaqueTexture;
        _hasGBufferPass = false;
        _hasPrepassPass = false;
        _hasOpaquePass = false;
        _hasTransparentPass = false;
        _requiresOpaqueTexture = false;
        _supportsSkinnedPaletteAtlas = false;
        for (int i = 0; i < _passes.Length; i++)
            RegisterPass(_passes[i], i);
        if (_requiresOpaqueTexture && !wasOpaqueTexture)
            System.Threading.Interlocked.Increment(ref s_opaqueTextureShaderCount);
        else if (!_requiresOpaqueTexture && wasOpaqueTexture)
            System.Threading.Interlocked.Decrement(ref s_opaqueTextureShaderCount);
    }

    internal string BuildKeywordKey(Dictionary<string, bool>? keywords) =>
        ShaderPass.BuildKeywordKey(keywords, _offlineVariantKeywordSet);

    internal bool SupportsKeyword(string keyword) =>
        _offlineVariantKeywordSet != null && _offlineVariantKeywordSet.Contains(keyword);

    #region Global Shader Keywords & Properties

    private static readonly Lock s_globalKeywordLock = new();
    private static readonly HashSet<string> s_globalEnabledKeywords = new(StringComparer.Ordinal);
    private static volatile string[] s_globalEnabledKeywordsSnapshot = [];
    private static long s_globalKeywordVersion;

    /// <summary>Monotonically incremented whenever global shader keywords change.</summary>
    internal static long GlobalKeywordVersion => Volatile.Read(ref s_globalKeywordVersion);

    /// <summary>Lock-free immutable sorted snapshot of enabled global shader keywords.</summary>
    internal static string[] GlobalEnabledKeywordsSnapshot => s_globalEnabledKeywordsSnapshot;

    /// <summary>Enable a global shader keyword across all materials and passes.</summary>
    public static void EnableKeyword(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        lock (s_globalKeywordLock)
        {
            if (!s_globalEnabledKeywords.Add(keyword))
                return;

            RebuildGlobalKeywordSnapshotLocked();
        }
    }

    /// <summary>Disable a previously enabled global shader keyword.</summary>
    public static void DisableKeyword(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        lock (s_globalKeywordLock)
        {
            if (!s_globalEnabledKeywords.Remove(keyword))
                return;

            RebuildGlobalKeywordSnapshotLocked();
        }
    }

    /// <summary>Returns true if <paramref name="keyword"/> is globally enabled.</summary>
    public static bool IsKeywordEnabled(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return false;

        string[] snapshot = s_globalEnabledKeywordsSnapshot;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (string.Equals(snapshot[i], keyword, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>Clear all globally enabled shader keywords.</summary>
    public static void ClearGlobalKeywords()
    {
        lock (s_globalKeywordLock)
        {
            if (s_globalEnabledKeywords.Count == 0)
                return;

            s_globalEnabledKeywords.Clear();
            s_globalEnabledKeywordsSnapshot = [];
            Interlocked.Increment(ref s_globalKeywordVersion);
        }
    }

    private static void RebuildGlobalKeywordSnapshotLocked()
    {
        if (s_globalEnabledKeywords.Count == 0)
        {
            s_globalEnabledKeywordsSnapshot = [];
        }
        else
        {
            var next = new string[s_globalEnabledKeywords.Count];
            s_globalEnabledKeywords.CopyTo(next);
            Array.Sort(next, StringComparer.Ordinal);
            s_globalEnabledKeywordsSnapshot = next;
        }
        Interlocked.Increment(ref s_globalKeywordVersion);
    }

    public static void SetGlobalColor(string name, Color value) => PropertyState.SetGlobalColor(name, value);
    public static void SetGlobalVector(string name, Float2 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalVector(string name, Float3 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalVector(string name, Float4 value) => PropertyState.SetGlobalVector(name, value);
    public static void SetGlobalFloat(string name, float value) => PropertyState.SetGlobalFloat(name, value);
    public static void SetGlobalInt(string name, int value) => PropertyState.SetGlobalInt(name, value);
    public static void SetGlobalMatrix(string name, Float4x4 value) => PropertyState.SetGlobalMatrix(name, value);
    public static void SetGlobalMatrices(string name, Float4x4[] value) => PropertyState.SetGlobalMatrices(name, value);
    public static void SetGlobalMatrixArray(string name, Float4x4[] value) => PropertyState.SetGlobalMatrices(name, value);
    public static void SetGlobalFloatArray(string name, float[]? value) => PropertyState.SetGlobalFloatArray(name, value);
    public static void SetGlobalVectorArray(string name, Float4[]? value) => PropertyState.SetGlobalVectorArray(name, value);
    public static void SetGlobalTexture(string name, Texture2D? value) => PropertyState.SetGlobalTexture(name, value!);
    public static void SetGlobalTexture3D(string name, Texture3D? value) => PropertyState.SetGlobalTexture3D(name, value!);
    public static void SetGlobalTexture2DArray(string name, Texture2DArray? value) => PropertyState.SetGlobalTexture2DArray(name, value);
    public static void SetGlobalTextureCube(string name, Cubemap? value) => PropertyState.SetGlobalTextureCube(name, value);
    public static void SetGlobalBuffer(string name, GraphicsBuffer value, uint bindingPoint = 0) => PropertyState.SetGlobalBuffer(name, value, bindingPoint);
    public static void ClearGlobals() => PropertyState.ClearGlobals();

    public static Color GetGlobalColor(string name) => PropertyState.GetGlobalColor(name);
    public static Float2 GetGlobalVector2(string name) => PropertyState.GetGlobalVector2(name);
    public static Float3 GetGlobalVector3(string name) => PropertyState.GetGlobalVector3(name);
    public static Float4 GetGlobalVector4(string name) => PropertyState.GetGlobalVector4(name);
    public static float GetGlobalFloat(string name) => PropertyState.GetGlobalFloat(name);
    public static int GetGlobalInt(string name) => PropertyState.GetGlobalInt(name);
    public static Float4x4 GetGlobalMatrix(string name) => PropertyState.GetGlobalMatrix(name);
    public static float[]? GetGlobalFloatArray(string name) => PropertyState.GetGlobalFloatArray(name);
    public static Float4[]? GetGlobalVectorArray(string name) => PropertyState.GetGlobalVectorArray(name);
    public static Texture2D? GetGlobalTexture(string name) => PropertyState.GetGlobalTexture(name);
    public static Texture3D? GetGlobalTexture3D(string name) => PropertyState.GetGlobalTexture3D(name);
    public static Texture2DArray? GetGlobalTexture2DArray(string name) => PropertyState.GetGlobalTexture2DArray(name);
    public static Cubemap? GetGlobalTextureCube(string name) => PropertyState.GetGlobalTextureCube(name);

    #endregion

    public override void OnDispose()
    {
        if (_requiresOpaqueTexture)
        {
            _requiresOpaqueTexture = false;
            System.Threading.Interlocked.Decrement(ref s_opaqueTextureShaderCount);
        }
        foreach (var pass in _passes)
            pass.Dispose();
    }

}
