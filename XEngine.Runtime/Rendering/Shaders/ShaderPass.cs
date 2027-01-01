// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
#if XENGINE_BACKEND_WEBGL2
using XEngine.Runtime.Backends.WebGL2;
#endif

namespace XEngine.Runtime.Rendering.Shaders;

/// <summary>A render-state key of a shader pass that can be bound to a material property.</summary>
public enum ShaderPassStateKey
{
    Cull,
    DepthWrite,
    DepthTest,
    BlendSrc,
    BlendDst,
    BlendSrcAlpha,
    BlendDstAlpha,
    BlendOp,
    BlendOpAlpha,
    StencilRef,
    StencilComp,
    StencilPassOp,
    StencilFailOp,
    StencilZFailOp,
    StencilReadMask,
    StencilWriteMask,
    ColorMask,
}

public enum ShaderModernSourceKind
{
    None,
    LegacyHlsl,
    Slang,
}

public sealed class ShaderPass
{
    [SerializeField] private string _name;

    [SerializeField] private Dictionary<string, string> _tags;
    [SerializeField] private Dictionary<string, int> _tagSortOffsets;
    [SerializeField] private RasterizerState _rasterizerState;

    [SerializeField] private string _vertexSource;
    [SerializeField] private string _fragmentSource;
    [SerializeField] private string _hlslVertexSource;
    [SerializeField] private string _hlslFragmentSource;
    [SerializeField] private string _hlslComputeSource;
    [SerializeField] private ShaderModernSourceKind _modernSourceKind;
    [SerializeField] private string _fallbackAsset;

    [SerializeIgnore] private string _shaderName = "";

    [SerializeIgnore] private HashSet<string>? _offlineVariantKeywords;

    [SerializeField] private string _grabTextureName; // If not empty, captures screen before rendering
    [SerializeField] private string _grabDepthTextureName; // If not empty, also captures the depth buffer

    [SerializeIgnore]
    private Dictionary<string, ShaderVariant> _variants = [];

    [SerializeIgnore]
    private Dictionary<string, IGraphicsDevice?> _variantDevices = [];

    // Render-state keys bound to material properties: Cull [_Cull], Blend [_SrcBlend] [_DstBlend],
    // ZWrite [_ZWrite], ZTest [_ZTest], the Stencil block's Ref/Comp/Pass/Fail/ZFail/ReadMask/WriteMask and
    // ColorMask [_ColorMask]. _stateProperties holds a property name per key or "" when the pass states a
    // literal; _stateDefaults holds that property's default from the Properties block.
    // New keys append: the list is serialized by index.
    [SerializeField, SerializeIf(nameof(HasStateBindings))] private List<string> _stateProperties = [];
    [SerializeField, SerializeIf(nameof(HasStateBindings))] private List<float> _stateDefaults = [];
    // ResolveState keeps one entry per pass, keyed by the material's uniform-state hash.
    [SerializeIgnore] private ulong _resolvedStateHash;
    [SerializeIgnore] private RasterizerState _resolvedState;
    [SerializeIgnore] private bool _hasResolvedState;
    private bool HasStateBindings() => _stateProperties.Count != 0;

    // 1 or 0 once decided, -1 before: see OpaqueOnly.
    [SerializeIgnore] private int _opaqueOnly = -1;
    [SerializeIgnore] private int _supportsGpuInstancing = -1;
    [SerializeIgnore] private int _disableBatching = -1;
    [SerializeIgnore] private int _supportsDirectionalOnly = -1;

    /// <summary>
    /// True when this pass consumes the <c>DIRECTIONAL_ONLY</c> keyword to strip local-light BVH
    /// traversal when a scene has zero point/spot lights (Default/Standard or any custom shader
    /// that opts in via <c>#ifdef DIRECTIONAL_ONLY</c> / <c>#ifndef DIRECTIONAL_ONLY</c>).
    /// </summary>
    internal bool SupportsDirectionalOnly
    {
        get
        {
            if (_supportsDirectionalOnly >= 0)
                return _supportsDirectionalOnly == 1;
            bool supported = (_shaderName == "Default/Standard" && Name == "Standard")
                || (!string.IsNullOrEmpty(_hlslFragmentSource) && _hlslFragmentSource.Contains("DIRECTIONAL_ONLY", StringComparison.Ordinal))
                || (!string.IsNullOrEmpty(_fragmentSource) && _fragmentSource.Contains("DIRECTIONAL_ONLY", StringComparison.Ordinal));
            _supportsDirectionalOnly = supported ? 1 : 0;
            return supported;
        }
    }

    /// <summary>
    /// True when this pass declares <c>"DisableBatching" = "True"</c> (Unity convention for shaders
    /// that depend on object-space vertex positions, e.g. local-space foliage sway or billboards).
    /// Static mesh combining skips these passes so vertices stay in local space (GPU instancing remains eligible).
    /// </summary>
    internal bool DisableBatching
    {
        get
        {
            if (_disableBatching >= 0)
                return _disableBatching == 1;
            bool disabled = _tags.TryGetValue("DisableBatching", out string? value)
                && value.Equals("True", StringComparison.OrdinalIgnoreCase);
            _disableBatching = disabled ? 1 : 0;
            return disabled;
        }
    }

    /// <summary>
    /// True when this pass's vertex shader declares GPU instancing attributes or hooks
    /// (<c>XENGINE_INSTANCE_ATTRIBUTES</c> / <c>GPU_INSTANCING</c>), so instanced promotion
    /// will read per-instance model matrices instead of a single <c>xengine_ObjectToWorld</c>.
    /// </summary>
    internal bool SupportsGpuInstancing
    {
        get
        {
            if (_supportsGpuInstancing >= 0)
                return _supportsGpuInstancing == 1;
            // _hlslVertexSource has #include "XEngineCG" already expanded, and XEngineCG.hlsl
            // itself mentions GPU_INSTANCING and XENGINE_INSTANCE_ATTRIBUTES inside its macro
            // guard. Check for an actual per-shader opt-in (#define XENGINE_STANDARD_INSTANCE_VERTEX
            // or explicit per-instance vertex attributes like instanceModelRow0).
            bool hlslOk = !string.IsNullOrEmpty(_hlslVertexSource)
                && (_hlslVertexSource.Contains("#define XENGINE_STANDARD_INSTANCE_VERTEX", StringComparison.Ordinal)
                    || _hlslVertexSource.Contains("instanceModelRow0", StringComparison.Ordinal));
            bool glslOk = !string.IsNullOrEmpty(_vertexSource)
                && (_vertexSource.Contains("GPU_INSTANCING", StringComparison.Ordinal)
                    || _vertexSource.Contains("XENGINE_INSTANCE", StringComparison.Ordinal)
                    || _vertexSource.Contains("VertexAttributes", StringComparison.Ordinal));
            // Require every authored graphics backend stage on this pass to support instancing so
            // promoting a transparent/custom shader works uniformly on D3D12, Vulkan, and OpenGL.
            bool supported = (!HasHlslGraphics || hlslOk) && (!HasGlsl || glslOk) && (HasHlslGraphics || HasGlsl);
            _supportsGpuInstancing = supported ? 1 : 0;
            return supported;
        }
    }


    /// <summary>
    /// The name to identify this <see cref="ShaderPass"/>
    /// </summary>
    public string Name => _name;

    /// <summary>
    /// The tags to identify this <see cref="ShaderPass"/>
    /// </summary>
    public IEnumerable<KeyValuePair<string, string>> Tags => _tags;

    /// <summary>
    /// The sort offsets for tags (e.g., "Transparent+1000" has offset 1000)
    /// </summary>
    public IReadOnlyDictionary<string, int> TagSortOffsets => _tagSortOffsets;

    /// <summary>
    /// The blending options to use when rendering this <see cref="ShaderPass"/>
    /// </summary>
    public RasterizerState State => _rasterizerState;

    /// <summary>
    /// The name of the texture uniform to bind the grabbed colour texture to. Empty if this pass doesn't grab.
    /// </summary>
    public string GrabTextureName => _grabTextureName;

    /// <summary>
    /// The name of the texture uniform to bind the grabbed depth texture to. Empty if depth isn't grabbed.
    /// </summary>
    public string GrabDepthTextureName => _grabDepthTextureName;

    /// <summary>
    /// Whether this pass captures the screen colour before rendering
    /// </summary>
    public bool HasGrabTexture => !string.IsNullOrEmpty(_grabTextureName);

    /// <summary>
    /// Whether this pass also captures the depth buffer alongside colour. Implies <see cref="HasGrabTexture"/>.
    /// </summary>
    public bool HasGrabDepth => !string.IsNullOrEmpty(_grabDepthTextureName);

    /// <summary>True when this pass has GLSL vertex/fragment sources.</summary>
    public bool HasGlsl => !string.IsNullOrEmpty(_vertexSource) && !string.IsNullOrEmpty(_fragmentSource);

    /// <summary>True when this pass has HLSL vertex/fragment sources.</summary>
    public bool HasHlslGraphics => !string.IsNullOrEmpty(_hlslVertexSource) && !string.IsNullOrEmpty(_hlslFragmentSource);

    /// <summary>True when this pass has an HLSL compute stage.</summary>
    public bool HasCompute => !string.IsNullOrEmpty(_hlslComputeSource);

    /// <summary>True when this pass has HLSL graphics or compute sources.</summary>
    public bool HasHlsl => HasHlslGraphics || HasCompute;

    // Offline desktop builds retain the authored program kind, but skip expansion
    // of stage sources. Keep source inspection and artifact eligibility separate.
    internal bool CanResolveHlsl => HasHlsl ||
        (OperatingSystem.IsWindows() && ModernSourceKind != ShaderModernSourceKind.None &&
         ShaderArtifactRuntimeLibrary.IsConfigured);

    /// <summary>Authoring marker used for this pass's modern-backend sources.</summary>
    public ShaderModernSourceKind ModernSourceKind => _modernSourceKind == ShaderModernSourceKind.None && HasHlsl
        ? ShaderModernSourceKind.LegacyHlsl
        : _modernSourceKind;

    /// <summary>True when this pass was authored with a SLANGPROGRAM block.</summary>
    public bool HasSlang => HasHlsl && ModernSourceKind == ShaderModernSourceKind.Slang;

    /// <summary>Read-only access to the pass's GLSL vertex source for Inspector code inspection.</summary>
    public string GlslVertexSource => _vertexSource ?? string.Empty;

    /// <summary>Read-only access to the pass's GLSL fragment source for Inspector code inspection.</summary>
    public string GlslFragmentSource => _fragmentSource ?? string.Empty;

    /// <summary>Read-only access to the pass's Slang/HLSL vertex source for Inspector code inspection.</summary>
    public string HlslVertexSource => _hlslVertexSource ?? string.Empty;

    /// <summary>Read-only access to the pass's Slang/HLSL fragment source for Inspector code inspection.</summary>
    public string HlslFragmentSource => _hlslFragmentSource ?? string.Empty;

    /// <summary>Read-only access to the pass's Slang/HLSL compute source for Inspector code inspection.</summary>
    public string HlslComputeSource => _hlslComputeSource ?? string.Empty;

    internal string ShaderName => _shaderName;

    public IEnumerable<KeyValuePair<string, ShaderVariant>> Variants => _variants;


    private ShaderPass() { }

    internal void SetShaderName(string shaderName) => _shaderName = shaderName ?? "";

    internal void SetOfflineVariantKeywords(IReadOnlyList<string> keywords, bool hasManifest)
    {
        _offlineVariantKeywords = hasManifest
            ? new HashSet<string>(keywords, StringComparer.Ordinal)
            : null;
    }

    public ShaderPass(
        string name,
        Dictionary<string, string>? tags,
        Dictionary<string, int>? tagSortOffsets,
        RasterizerState state,
        string vertexSource,
        string fragmentSource,
        string fallbackAsset,
        string grabTextureName = "",
        string grabDepthTextureName = "",
        string hlslVertexSource = "",
        string hlslFragmentSource = "",
        ShaderModernSourceKind modernSourceKind = ShaderModernSourceKind.None,
        string hlslComputeSource = "")
    {
        _name = name;

        _tags = tags ?? [];
        _tagSortOffsets = tagSortOffsets ?? [];
        _rasterizerState = state;

        _vertexSource = vertexSource ?? "";
        _fragmentSource = fragmentSource ?? "";
        _hlslVertexSource = hlslVertexSource ?? "";
        _hlslFragmentSource = hlslFragmentSource ?? "";
        _hlslComputeSource = hlslComputeSource ?? "";
        _modernSourceKind = modernSourceKind == ShaderModernSourceKind.None && HasHlsl
            ? ShaderModernSourceKind.LegacyHlsl
            : modernSourceKind;
        _fallbackAsset = fallbackAsset;

        _grabTextureName = grabTextureName;
        _grabDepthTextureName = grabDepthTextureName;

        _variants = [];
        _variantDevices = [];
    }

    /// <summary>
    /// OpenGL-compatible API: returns the linked <see cref="GraphicsProgram"/> for the
    /// variant. On Vulkan/D3D12 this fails if only bytecode is available — prefer
    /// <see cref="TryGetVariant"/>.
    /// </summary>
    public bool TryGetVariantProgram(Dictionary<string, bool>? keywordID, out GraphicsProgram variant)
    {
        if (!TryGetVariant(keywordID, out ShaderVariant? shaderVariant) || shaderVariant == null)
        {
            variant = null!;
            return false;
        }

        if (shaderVariant.GlProgram != null)
        {
            variant = shaderVariant.GlProgram;
            return true;
        }

        Debug.LogWarning(
            $"Shader pass '{Name}' compiled to bytecode for the active backend; GraphicsProgram is unavailable. Use TryGetVariant.");
        variant = null!;
        return false;
    }

    /// <summary>
    /// Compile (or fetch cached) a <see cref="ShaderVariant"/> for the active graphics backend.
    /// OpenGL / Null: GLSL → <see cref="GraphicsProgram"/>.
    /// Vulkan / D3D12: Slang-compatible source → <see cref="CompiledShaderBytecode"/> via the selected modern compiler.
    /// </summary>
    public bool TryGetVariant(Dictionary<string, bool>? keywordID, out ShaderVariant variant)
    {
        string keywords = BuildKeywordKey(keywordID, _offlineVariantKeywords);
        return ResolveVariant(keywordID, keywords, out variant);
    }

    internal bool TryGetMaterialVariant(Resources.Material material, out ShaderVariant variant)
    {
        UpdateLightingVariant(material, Graphics.Device?.Backend ?? GraphicsBackend.OpenGL);
        return ResolveVariant(material._localKeywords, material.KeywordKey, out variant);
    }

    internal void UpdateLightingVariant(Resources.Material material, GraphicsBackend backend)
    {
        if (!SupportsDirectionalOnly)
            return;
        // Lock-free ConcurrentDictionary read so main-thread draw encoding never races with
        // render-thread global uniform mutations or ClearAllGlobals().
        // Enabled on all backends (D3D12, Vulkan, OpenGL, Metal, WebGPU) so directional-only
        // scenes skip clustered/BVH local-light traversal everywhere.
        bool directionalOnly = PropertyState.AreBothLightRootsNegative();
        material.SetKeyword("DIRECTIONAL_ONLY", directionalOnly);
    }

    private bool ResolveVariant(Dictionary<string, bool>? keywordID, string keywords, out ShaderVariant variant)
    {
        IGraphicsDevice? device = Graphics.Device;
        GraphicsBackend backend = device?.Backend ?? GraphicsBackend.OpenGL;

        if (_variants.TryGetValue(keywords, out variant!))
        {
            if (_variantDevices.TryGetValue(keywords, out IGraphicsDevice? variantDevice) &&
                ReferenceEquals(variantDevice, device))
                return true;

            variant.Dispose();
            _variants.Remove(keywords);
            _variantDevices.Remove(keywords);
        }

        IReadOnlyDictionary<string, bool>? effectiveKeywords = MergeGlobalKeywords(keywordID);

        try
        {
#if XENGINE_WEB
            if (backend == GraphicsBackend.WebGL2 &&
                !ShaderArtifactRuntimeLibrary.IsConfigured &&
                HasGlsl)
            {
                variant = CompileGlslVariant(effectiveKeywords, keywords);
            }
            else
#endif
            if (ShaderCompilerFactory.RequiresHlsl(backend))
            {
                variant = CompileHlslVariant(backend, effectiveKeywords, keywords);
            }
            else
            {
                variant = CompileGlslVariant(effectiveKeywords, keywords);
            }
        }
        catch (ShaderArtifactUnavailableException)
        {
            throw;
        }
        catch (Exception e)
        {
            Debug.LogError($"Failed to compile shader pass of {Name}. Exception: {e.Message}");

            if (string.Equals(Name, "Invalid", StringComparison.Ordinal))
                throw;

            var fallbackShader = Resources.Shader.LoadDefault(Resources.DefaultShader.Invalid);
            if (fallbackShader.IsValid())
            {
                if (!fallbackShader.GetPass(0).TryGetVariant(null, out variant!))
                    throw new Exception($"Failed to compile shader pass of {Name}. Fallback shader also failed to compile.");
            }
            else
            {
                throw new Exception($"Failed to compile shader pass of {Name}. Fallback shader is null.");
            }
        }

        variant.SetDebugSource(this, keywords);
        _variants[keywords] = variant;
        _variantDevices[keywords] = device;
        return true;
    }

    private ShaderVariant CompileGlslVariant(
        IReadOnlyDictionary<string, bool>? keywordID,
        string keywords)
    {
        if (!HasGlsl)
            throw new Exception($"Failed to compile shader pass of {Name}. GLSL Vertex/Fragment sources are missing.");

        IShaderCompiler compiler = ShaderCompilerFactory.GetCompiler(GraphicsBackend.OpenGL);
        ShaderCompileResult result = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = GraphicsBackend.OpenGL,
            Language = ShaderLanguage.Glsl,
            VertexSource = _vertexSource,
            FragmentSource = _fragmentSource,
            Keywords = FilterKeywords(keywordID),
        });

        if (!result.Success)
            throw new Exception(result.ErrorMessage ?? "GLSL compile failed.");

        Debug.Log("Compiling shader pass " + Name + " with keywords: " + keywords);

        string vertexSource = result.GlslVertexSource!;
        string fragmentSource = result.GlslFragmentSource!;
        string? geometrySource = result.GlslGeometrySource;
#if XENGINE_BACKEND_WEBGL2
        if ((Graphics.Device?.Backend ?? GraphicsBackend.OpenGL) == GraphicsBackend.WebGL2)
        {
            WebGL2GlslHost host = OperatingSystem.IsBrowser()
                ? WebGL2GlslHost.Browser
                : WebGL2GlslHost.DesktopCore;
            vertexSource = WebGL2Glsl.Prepare(vertexSource, WebGL2GlslStage.Vertex, host);
            fragmentSource = WebGL2Glsl.Prepare(fragmentSource, WebGL2GlslStage.Fragment, host);
        }
#endif

        GraphicsProgram program = Graphics.CompileProgram(
            fragmentSource,
            vertexSource,
            geometrySource ?? string.Empty);

        return new ShaderVariant(program);
    }

    private ShaderVariant CompileHlslVariant(
        GraphicsBackend backend,
        IReadOnlyDictionary<string, bool>? keywordID,
        string keywords)
    {
        if (!CanResolveHlsl)
        {
            Debug.LogWarning(
                $"Shader pass '{Name}' has no SLANGPROGRAM or legacy HLSLPROGRAM for backend {backend}. " +
                "Falling back to Invalid shader. Add a SLANGPROGRAM block for Vulkan/D3D12.");

            var fallbackShader = Resources.Shader.LoadDefault(Resources.DefaultShader.Invalid);
            if (fallbackShader.IsValid() && fallbackShader.GetPass(0).CanResolveHlsl)
            {
                if (fallbackShader.GetPass(0).TryGetVariant(null, out ShaderVariant? fb) && fb != null)
                    return fb;
            }

            throw new Exception(
                $"Failed to compile shader pass of {Name}: HLSL source missing for {backend} and Invalid fallback has no HLSL.");
        }

#if XENGINE_BACKEND_WEBGL2
        if (backend == GraphicsBackend.WebGL2)
            return CompileWebGL2Variant(ResolveHlslBytecode(backend, keywordID, keywords));
#endif
        return new ShaderVariant(ResolveHlslBytecode(backend, keywordID, keywords));
    }

#if XENGINE_BACKEND_WEBGL2
    private static ShaderVariant CompileWebGL2Variant(CompiledShaderBytecode bytecode)
    {
        if (bytecode.Format != ShaderBytecodeFormat.GlslEs300)
        {
            throw new Exception(
                $"WebGL2 variants require GLSL ES 3.00 artifacts (got {bytecode.Format}).");
        }

        string vertex = Encoding.UTF8.GetString(bytecode.VertexBytecode);
        string fragment = Encoding.UTF8.GetString(bytecode.FragmentBytecode);
        WebGL2GlslHost host = OperatingSystem.IsBrowser()
            ? WebGL2GlslHost.Browser
            : WebGL2GlslHost.DesktopCore;
        vertex = WebGL2Glsl.Prepare(vertex, WebGL2GlslStage.Vertex, host);
        vertex = WebGL2Glsl.RemapVertexInputLocations(vertex, bytecode.VertexInputLayout);
        fragment = WebGL2Glsl.Prepare(fragment, WebGL2GlslStage.Fragment, host);
        GraphicsProgram program = Graphics.CompileProgram(fragment, vertex, string.Empty);
        program.SetWebGL2MaterialBlock(bytecode);
        return new ShaderVariant(program);
    }
#endif

    /// <summary>
    /// Editor-only disk cache for on-demand variant compiles. The offline artifact pipeline
    /// (ShaderImporter) only precompiles declared variants; draw-time keyword combinations
    /// (SKINNED, HAS_UV2, …) compiled here previously re-ran the full Slang compile on every
    /// editor session — the dominant cost of pressing Play. The editor points this at the
    /// project's artifact store (Library/cache/shaders); keys hash the resolved sources,
    /// keywords, compiler identity and target profile, so shader or compiler changes
    /// invalidate automatically.
    /// </summary>
    internal static Runtime.RHI.Shaders.ShaderArtifactStore? EditorArtifactStore;

    internal CompiledShaderBytecode ResolveHlslBytecode(
        GraphicsBackend backend,
        IReadOnlyDictionary<string, bool>? keywordID,
        string keywords)
    {
        if (ShaderArtifactRuntimeLibrary.IsConfigured)
        {
            ShaderArtifact artifact = ShaderArtifactRuntimeLibrary.GetRequiredArtifact(
                _shaderName,
                Name,
                backend,
                keywords);
            Debug.Log(
                "Loading offline HLSL shader " + _shaderName + "/" + Name + " for " + backend +
                " using " + artifact.CompilerKind + " with keywords: " + keywords);
            return artifact.Bytecode;
        }

#if !XENGINE_MOBILE && !XENGINE_OFFLINE_SHADERS_ONLY
        ShaderCompileRequest request = CreateHlslCompileRequest(backend, keywordID, keywords);
        // The persistent editor cache is versioned by Slang's build identity. DXC is an
        // explicit compatibility path with no equivalent versioned cache identity here;
        // it must neither consume nor overwrite Slang artifacts (including their ABI).
        if (ShaderCompilerFactory.GetSelectedCompilerKind(backend, _shaderName) != ShaderCompilerKind.Slang)
            return CompileHlslBytecodeUncached(backend, keywordID, keywords, request);

        string compilerIdentity = RuntimeSlangShaderCompiler.CompilerIdentity;
        string targetProfile = RuntimeSlangShaderCompiler.GetTargetProfile(
            backend,
            RuntimeSlangShaderCompiler.RequiresRayQuery(request));
        ShaderArtifactStore? editorStore = EditorArtifactStore;
        if (editorStore != null)
        {
            var cacheKey = Runtime.RHI.Shaders.ShaderArtifactKey.Create(
                request, compilerIdentity, targetProfile, null, RuntimeSlangShaderCompiler.MatrixLayout);
            if (editorStore.TryGet(cacheKey, out ShaderArtifact? cached) &&
                cached.CompilerKind == ShaderCompilerKind.Slang)
            {
                Debug.Log(
                    "Loading cached HLSL shader " + _shaderName + "/" + Name + " for " + backend +
                    " with keywords: " + keywords);
                return cached.Bytecode;
            }

            CompiledShaderBytecode cacheMissResult = compilerCacheMiss(backend, keywordID, keywords, request, compilerIdentity, targetProfile, editorStore, cacheKey);
            return cacheMissResult;
        }

        return CompileHlslBytecodeUncached(backend, keywordID, keywords, request);

        CompiledShaderBytecode compilerCacheMiss(
            GraphicsBackend backend,
            IReadOnlyDictionary<string, bool>? keywordID,
            string keywords,
            ShaderCompileRequest request,
            string compilerIdentity,
            string targetProfile,
            Runtime.RHI.Shaders.ShaderArtifactStore store,
            Runtime.RHI.Shaders.ShaderArtifactKey cacheKey)
        {
            IShaderCompiler compiler = ShaderCompilerFactory.GetCompiler(backend, _shaderName);
            ShaderCompileResult result = compiler.Compile(request);

            if (!result.Success)
                throw new Exception(result.ErrorMessage ?? "HLSL compile failed.");

            if (result.FallbackFrom.HasValue)
                Debug.LogWarning(result.FallbackReason ?? "Shader compiler fallback was used.");

            ShaderCompilerKind compilerKind = result.CompilerKind != ShaderCompilerKind.Unknown
                ? result.CompilerKind
                : ShaderCompilerFactory.GetSelectedCompilerKind(backend, _shaderName);
            Debug.Log(
                "Compiling HLSL shader " + _shaderName + "/" + Name + " for " + backend +
                " using " + compilerKind + " with keywords: " + keywords);

            var bytecode = new CompiledShaderBytecode(
                ShaderLanguage.Hlsl,
                result.Format,
                result.VertexBytecode ?? [],
                result.FragmentBytecode ?? [],
                result.BindingLayout,
                result.VertexInputLayout,
                result.ComputeBytecode,
                result.ComputeThreadsX, result.ComputeThreadsY, result.ComputeThreadsZ);
            store.Put(cacheKey, new ShaderArtifact(
                backend,
                compilerKind,
                compilerIdentity,
                Runtime.RHI.Shaders.ShaderArtifactKey.ComputeSourceHash(request),
                targetProfile,
                RuntimeSlangShaderCompiler.MatrixLayout,
                _shaderName,
                Name,
                request.VariantKey ?? string.Empty,
                request.VertexEntryPoint ?? string.Empty,
                request.FragmentEntryPoint ?? string.Empty,
                null,
                null,
                bytecode));
            return bytecode;
        }
#else
        throw new Exception(
            $"Offline shader artifact is required for {_shaderName}/{Name} [{backend}, variant={keywords}]; runtime HLSL compilation is unavailable on this platform.");
#endif
    }

    private CompiledShaderBytecode CompileHlslBytecodeUncached(
        GraphicsBackend backend,
        IReadOnlyDictionary<string, bool>? keywordID,
        string keywords,
        ShaderCompileRequest request)
    {
        IShaderCompiler compiler = ShaderCompilerFactory.GetCompiler(backend, _shaderName);
        ShaderCompileResult result = compiler.Compile(request);

        if (!result.Success)
            throw new Exception(result.ErrorMessage ?? "HLSL compile failed.");

        if (result.FallbackFrom.HasValue)
            Debug.LogWarning(result.FallbackReason ?? "Shader compiler fallback was used.");

        ShaderCompilerKind compilerKind = result.CompilerKind != ShaderCompilerKind.Unknown
            ? result.CompilerKind
            : ShaderCompilerFactory.GetSelectedCompilerKind(backend, _shaderName);
        Debug.Log(
            "Compiling HLSL shader " + _shaderName + "/" + Name + " for " + backend +
            " using " + compilerKind + " with keywords: " + keywords);

        return new CompiledShaderBytecode(
            ShaderLanguage.Hlsl,
            result.Format,
            result.VertexBytecode ?? [],
            result.FragmentBytecode ?? [],
            result.BindingLayout,
            result.VertexInputLayout,
            result.ComputeBytecode,
            result.ComputeThreadsX, result.ComputeThreadsY, result.ComputeThreadsZ);
    }

    internal ShaderCompileRequest CreateHlslCompileRequest(
        GraphicsBackend backend,
        IReadOnlyDictionary<string, bool>? keywords,
        string variantKey,
        ShaderTargetEnvironment targetEnvironment = ShaderTargetEnvironment.Default) => new()
    {
        TargetBackend = backend,
        TargetEnvironment = targetEnvironment,
        Language = ShaderLanguage.Hlsl,
        VertexSource = _hlslVertexSource,
        FragmentSource = _hlslFragmentSource,
        ComputeSource = string.IsNullOrEmpty(_hlslComputeSource) ? null : _hlslComputeSource,
        Keywords = FilterKeywords(keywords),
        ShaderName = _shaderName,
        PassName = Name,
        VariantKey = variantKey,
    };

    private IReadOnlyDictionary<string, bool>? FilterKeywords(
        IReadOnlyDictionary<string, bool>? keywords)
    {
        if (_offlineVariantKeywords == null || keywords == null || keywords.Count == 0)
            return keywords;

        var filtered = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, bool> entry in keywords)
        {
            if (entry.Value && _offlineVariantKeywords.Contains(entry.Key))
                filtered.Add(entry.Key, true);
        }
        return filtered.Count == 0 ? null : filtered;
    }

    private static IReadOnlyDictionary<string, bool>? MergeGlobalKeywords(
        Dictionary<string, bool>? localKeywords)
    {
        string[] globalKeywords = Resources.Shader.GlobalEnabledKeywordsSnapshot;
        if (globalKeywords.Length == 0)
            return localKeywords;

        var merged = localKeywords != null && localKeywords.Count > 0
            ? new Dictionary<string, bool>(localKeywords, StringComparer.Ordinal)
            : new Dictionary<string, bool>(globalKeywords.Length, StringComparer.Ordinal);

        for (int i = 0; i < globalKeywords.Length; i++)
        {
            string kw = globalKeywords[i];
            // Local explicit false overrides global; unset materials inherit the global keyword.
            if (!merged.ContainsKey(kw))
                merged[kw] = true;
        }
        return merged;
    }

    internal static string BuildKeywordKey(
        Dictionary<string, bool>? keywordID,
        HashSet<string>? allowedKeywords = null)
    {
        string[] globalKeywords = Resources.Shader.GlobalEnabledKeywordsSnapshot;
        if ((keywordID == null || keywordID.Count == 0) && globalKeywords.Length == 0)
            return string.Empty;

        var enabled = new List<string>();
        if (keywordID != null)
        {
            foreach (KeyValuePair<string, bool> entry in keywordID)
            {
                if (entry.Value && (allowedKeywords == null || allowedKeywords.Contains(entry.Key)))
                    enabled.Add(entry.Key);
            }
        }
        for (int i = 0; i < globalKeywords.Length; i++)
        {
            string kw = globalKeywords[i];
            if (allowedKeywords != null && !allowedKeywords.Contains(kw))
                continue;
            // Skip if already present in local keywords (either already added when true, or explicitly disabled when false).
            if (keywordID != null && keywordID.ContainsKey(kw))
                continue;
            enabled.Add(kw);
        }
        if (enabled.Count == 0)
            return string.Empty;

        enabled.Sort(StringComparer.Ordinal);
        var result = new StringBuilder();
        for (int i = 0; i < enabled.Count; i++)
            result.Append(enabled[i]).Append(';');
        return result.ToString();
    }

    public bool HasTag(string tag, string? tagValue = null)
    {
        if (_tags.TryGetValue(tag, out string value))
            return tagValue == null || value == tagValue;

        return false;
    }

    /// <summary>
    /// Gets the sort offset for a given tag, or 0 if no offset is specified
    /// </summary>
    public int GetTagSortOffset(string tag)
    {
        return _tagSortOffsets.TryGetValue(tag, out int offset) ? offset : 0;
    }

    /// <summary>Whether a draw for <paramref name="tagValue"/> of <paramref name="shaderTag"/> includes this pass
    /// on <paramref name="material"/>. A material's custom render queue moves a pass
    /// between the opaque and transparent buckets; with no queue set, a transparent surface type does. Every
    /// other tag keeps the pass's own value, except that a material in the transparent bucket skips the
    /// passes only opaque geometry draws into (<see cref="OpaqueOnly"/>).</summary>
    internal bool IsDrawnFor(Resources.Material material, string shaderTag, string tagValue, bool hasRenderOrder)
    {
        int queue = material.RenderBucket;
        if (queue >= 0)
        {
            // Mixed multi-pass shaders (e.g. 3-pass Hair: Pass 0 Opaque cutout core + Pass 1/2
            // Transparent alpha shells) keep each pass in its authored RenderOrder bucket even
            // when a material carries a custom render queue (which still orders draws within the bucket).
            bool mixedShader = material.Shader.IsValid() && material.Shader.HasMixedRenderOrders;
            if (!mixedShader && shaderTag == "RenderOrder" && (HasTag(shaderTag, "Opaque") || HasTag(shaderTag, "Transparent")))
                return tagValue == (queue >= Resources.Material.TransparentQueueStart ? "Transparent" : "Opaque");
            // No transparent object draws into the depth-normals or G-buffer passes: their depth would
            // hide what is behind a transparent surface.
            if (!mixedShader && queue >= Resources.Material.TransparentQueueStart && OpaqueOnly) return false;
        }
        return !hasRenderOrder || HasTag(shaderTag, tagValue);
    }

    /// <summary>True for a light-mode pass other than shadow casting (the prepass, the G-buffer, the GI
    /// albedo capture): only opaque geometry draws into it. Decided once from the tags, not per draw.</summary>
    private bool OpaqueOnly
    {
        get
        {
            if (_opaqueOnly < 0)
                _opaqueOnly = _tags.TryGetValue("LightMode", out string? mode) && mode != "ShadowCaster" ? 1 : 0;
            return _opaqueOnly == 1;
        }
    }

    /// <summary>The material property a render-state key is bound to, or null when the pass states a literal.</summary>
    public string? GetStateProperty(ShaderPassStateKey key)
        => (int)key < _stateProperties.Count ? _stateProperties[(int)key] : null;

    /// <summary>True when any render-state key comes from a material property.</summary>
    public bool HasBoundState => _stateProperties.Count != 0;

    /// <summary>Bind a render-state key to a material property; <paramref name="shaderDefault"/> is the property's
    /// default from the Properties block, used by materials that never set it.</summary>
    internal void BindStateProperty(ShaderPassStateKey key, string property, float shaderDefault)
    {
        while (_stateProperties.Count <= (int)key)
        {
            _stateProperties.Add("");
            _stateDefaults.Add(0f);
        }
        _stateProperties[(int)key] = property;
        _stateDefaults[(int)key] = shaderDefault;
        // Until a material resolves it, the literal state stands in for one, so it carries the shader default:
        // `Cull [_Cull]` on a shader whose render face defaults to Both must not cull as a written `Cull Back`.
        ApplyStateKey(ref _rasterizerState, key, shaderDefault);
        _hasResolvedState = false;
    }

    /// <summary>The pass's render state with its bound keys read from <paramref name="material"/>: the material's
    /// value when it set the property, otherwise the shader default. Numbers follow the render-state
    /// enum numbering (CullMode,
    /// BlendMode, CompareFunction, StencilOp, ColorMask). A pass without bound keys returns <see cref="State"/>
    /// without looking at the material; the resolved state is cached against the material's uniform-state hash.</summary>
    public RasterizerState ResolveState(Resources.Material material)
    {
        if (_stateProperties.Count == 0) return _rasterizerState;

        ulong hash = material.GetStateHash();
        if (_hasResolvedState && _resolvedStateHash == hash) return _resolvedState;

        RasterizerState state = _rasterizerState;
        PropertyState properties = material._properties;
        // The lists stop at the highest bound key, so a key past their end is a literal; "" is one too.
        for (int key = 0; key < _stateProperties.Count; key++)
        {
            string property = _stateProperties[key];
            if (property.Length == 0) continue;
            ApplyStateKey(ref state, (ShaderPassStateKey)key, properties.GetFloat(property, _stateDefaults[key]));
        }

        _resolvedState = state;
        _resolvedStateHash = hash;
        _hasResolvedState = true;
        return state;
    }

    /// <summary>Writes one render-state key's property number (CullMode, BlendMode, BlendOp, CompareFunction)
    /// into <paramref name="state"/>.</summary>
    private static void ApplyStateKey(ref RasterizerState state, ShaderPassStateKey key, float value)
    {
        switch (key)
        {
            case ShaderPassStateKey.Cull:
                state.CullFace = (RasterizerState.PolyFace)Math.Clamp((int)MathF.Round(value), 0, 3);
                break;
            case ShaderPassStateKey.DepthWrite:
                state.DepthWrite = value >= .5f;
                break;
            case ShaderPassStateKey.DepthTest:
                // CompareFunction numbering: 0 turns the test off, 1..8 are the test modes in DepthMode order.
                state.DepthTest = value >= 1f;
                if (value >= 1f) state.Depth = (RasterizerState.DepthMode)UnityCompareFunction(value);
                break;
            case ShaderPassStateKey.BlendSrc:
            case ShaderPassStateKey.BlendDst:
                // A bound factor makes the pass blend; an unbound one keeps its written factor.
                state.DoBlend = true;
                if (key == ShaderPassStateKey.BlendSrc) state.BlendSrc = UnityBlendFactor(value);
                else state.BlendDst = UnityBlendFactor(value);
                break;
            case ShaderPassStateKey.BlendSrcAlpha:
                state.DoBlend = true;
                state.BlendSrcAlpha = UnityBlendFactor(value);
                break;
            case ShaderPassStateKey.BlendDstAlpha:
                state.DoBlend = true;
                state.BlendDstAlpha = UnityBlendFactor(value);
                break;
            case ShaderPassStateKey.BlendOp:
                state.Blend = UnityBlendOp(value);
                break;
            case ShaderPassStateKey.BlendOpAlpha:
                state.BlendAlpha = UnityBlendOp(value);
                break;
            case ShaderPassStateKey.StencilRef:
                state.StencilEnabled = true;
                state.StencilRef = Math.Clamp((int)MathF.Round(value), 0, 255);
                break;
            case ShaderPassStateKey.StencilComp:
                state.StencilEnabled = true;
                state.StencilFunc = (RasterizerState.StencilFunction)UnityCompareFunction(value);
                break;
            case ShaderPassStateKey.StencilPassOp:
                state.StencilEnabled = true;
                state.StencilPassOp = UnityStencilOp(value);
                break;
            case ShaderPassStateKey.StencilFailOp:
                state.StencilEnabled = true;
                state.StencilFailOp = UnityStencilOp(value);
                break;
            case ShaderPassStateKey.StencilZFailOp:
                state.StencilEnabled = true;
                state.StencilZFailOp = UnityStencilOp(value);
                break;
            case ShaderPassStateKey.StencilReadMask:
                state.StencilEnabled = true;
                state.StencilReadMask = Math.Clamp((int)MathF.Round(value), 0, 255);
                break;
            case ShaderPassStateKey.StencilWriteMask:
                state.StencilEnabled = true;
                state.StencilWriteMask = Math.Clamp((int)MathF.Round(value), 0, 255);
                break;
            case ShaderPassStateKey.ColorMask:
                // ColorMask bits: R 1, G 2, B 4, A 8, which is the layer's own numbering.
                state.ColorMask = (RasterizerState.ColorChannels)((int)MathF.Round(value) & (int)RasterizerState.ColorChannels.All);
                break;
        }
    }

    /// <summary>Compare-function numbering as the index DepthMode and StencilFunction share:
    /// Never 1, Less 2, Equal 3, LEqual 4, Greater 5, NotEqual 6, GEqual 7, Always 8. Zero (Disabled)
    /// and any other number compare as Always.</summary>
    internal static int UnityCompareFunction(float value)
    {
        int compare = (int)MathF.Round(value);
        return compare >= 1 && compare <= 8 ? compare - 1 : (int)RasterizerState.StencilFunction.Always;
    }

    /// <summary>Stencil-operation values: Keep 0, Zero 1, Replace 2, IncrementSaturate 3,
    /// DecrementSaturate 4, Invert 5, IncrementWrap 6, DecrementWrap 7. The layer's own enum orders these
    /// differently, so they are matched by name here.</summary>
    internal static RasterizerState.StencilOp UnityStencilOp(float value) => (int)MathF.Round(value) switch
    {
        1 => RasterizerState.StencilOp.Zero,
        2 => RasterizerState.StencilOp.Replace,
        3 => RasterizerState.StencilOp.Incr,
        4 => RasterizerState.StencilOp.Decr,
        5 => RasterizerState.StencilOp.Invert,
        6 => RasterizerState.StencilOp.IncrWrap,
        7 => RasterizerState.StencilOp.DecrWrap,
        _ => RasterizerState.StencilOp.Keep,
    };

    /// <summary>Blend-operation numeric values: Add 0, Subtract 1, ReverseSubtract 2, Min 3, Max 4.</summary>
    internal static RasterizerState.BlendMode UnityBlendOp(float value) => (int)MathF.Round(value) switch
    {
        1 => RasterizerState.BlendMode.Subtract,
        2 => RasterizerState.BlendMode.ReverseSubtract,
        3 => RasterizerState.BlendMode.Min,
        4 => RasterizerState.BlendMode.Max,
        _ => RasterizerState.BlendMode.Add,
    };

    /// <summary>Blend-factor values as the graphics layer numbers them: Zero 0, One 1,
    /// DstColor 2, SrcColor 3, OneMinusDstColor 4, SrcAlpha 5, OneMinusSrcColor 6, DstAlpha 7, OneMinusDstAlpha 8,
    /// SrcAlphaSaturate 9. OneMinusSrcAlpha has no member of the public enum; the layer numbers it 10, which
    /// is what authored materials carry for <c>_DstBlend</c>.</summary>
    internal static RasterizerState.Blending UnityBlendFactor(float value) => (int)MathF.Round(value) switch
    {
        0 => RasterizerState.Blending.Zero,
        1 => RasterizerState.Blending.One,
        2 => RasterizerState.Blending.DstColor,
        3 => RasterizerState.Blending.SrcColor,
        4 => RasterizerState.Blending.OneMinusDstColor,
        5 => RasterizerState.Blending.SrcAlpha,
        6 => RasterizerState.Blending.OneMinusSrcColor,
        7 => RasterizerState.Blending.DstAlpha,
        8 => RasterizerState.Blending.OneMinusDstAlpha,
        9 => RasterizerState.Blending.SrcAlphaSaturate,
        _ => RasterizerState.Blending.OneMinusSrcAlpha,
    };

    /// <summary>Disposes every compiled variant program. The pass itself keeps its source/tags so it
    /// can still recompile fresh variants on next use if the owning Shader isn't actually disposed.</summary>
    public void Dispose()
    {
        foreach (var variant in _variants.Values)
            variant.Dispose();
        _variants.Clear();
        _variantDevices.Clear();
    }
}
