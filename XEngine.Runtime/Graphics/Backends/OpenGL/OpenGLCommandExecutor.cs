// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Silk.NET.OpenGL;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>
/// Walks the byte stream of a <see cref="CommandBuffer"/> and issues real GL calls.
/// One instance lives on <see cref="OpenGLGraphicsDevice"/>
/// and is reused across submits, so its mirror of GL state is preserved between buffers
/// (redundant binds are skipped).
///
/// <para>
/// The executor and helpers under <c>Backends/OpenGL</c> own Silk.NET.OpenGL calls.
/// Adding a new command type means adding a switch case here.
/// </para>
/// </summary>
internal sealed partial class OpenGLCommandExecutor
{
    private readonly GL _gl;
    private readonly bool _isWebGL2;
    // Desktop WebGL2 preview compiles Slang std140 blocks too, while retaining
    // desktop readback, raster state and texture operations.
    private readonly bool _useSlangBlocks;
    private float _maxTextureAnisotropy;
    private float _maxTextureLodBias;
    private readonly Dictionary<uint, OpenGLTextureSamplerRecord> _textureSamplers = new();
    private Rendering.QualitySettings.AnisotropicFilteringMode _appliedAnisoMode = Rendering.QualitySettings.AnisotropicFilteringMode.Enable;

    private struct OpenGLTextureSamplerRecord
    {
        public TextureTarget Target;
        public TextureMin Min;
        public TextureMag Mag;
        public float MipBias;
        public int AnisoLevel;
        public bool HasMipBias;
    }

    private void EnsureAnisotropyCapsQueried()
    {
        if (_maxTextureAnisotropy != 0f)
            return;

        if (!_isWebGL2)
            _gl.GetFloat((GLEnum)0x84FD, out _maxTextureLodBias); // GL_MAX_TEXTURE_LOD_BIAS (desktop only)
        _maxTextureAnisotropy = 1f;
        if (_gl.IsExtensionPresent("GL_EXT_texture_filter_anisotropic") ||
            _gl.IsExtensionPresent("EXT_texture_filter_anisotropic") ||
            _gl.IsExtensionPresent("GL_ARB_texture_filter_anisotropic"))
            _gl.GetFloat((GLEnum)0x84FF, out _maxTextureAnisotropy); // GL_MAX_TEXTURE_MAX_ANISOTROPY
    }

    private void ApplyTextureAnisotropy(TextureTarget target, uint handle, TextureMin min, TextureMag mag, int authoredAniso)
    {
        EnsureAnisotropyCapsQueried();
        if (_maxTextureAnisotropy <= 1f || handle == 0)
            return;

        int effective = Rendering.QualitySettings.ResolveEffectiveAnisotropy(
            authoredAniso,
            min,
            mag,
            Math.Min(8, (int)_maxTextureAnisotropy),
            (int)_maxTextureAnisotropy);
        _gl.BindTexture(target, handle);
        _gl.TexParameter(target, (GLEnum)0x84FE, (float)effective); // GL_TEXTURE_MAX_ANISOTROPY
    }

    private void RefreshOpenGLAnisotropyIfChanged()
    {
        var current = Rendering.QualitySettings.AnisotropicFiltering;
        if (current == _appliedAnisoMode)
            return;

        _appliedAnisoMode = current;
        EnsureAnisotropyCapsQueried();
        if (_maxTextureAnisotropy <= 1f || _textureSamplers.Count == 0)
            return;

        foreach (var kv in _textureSamplers)
        {
            OpenGLTextureSamplerRecord rec = kv.Value;
            ApplyTextureAnisotropy(rec.Target, kv.Key, rec.Min, rec.Mag, rec.AnisoLevel);
        }
        InvalidateTextureUnitCache();
        _glTextureUnitStateVersion++;
    }

    private void SetTextureSamplerParameters(GraphicsTexture texture, float mipBias, int anisoLevel)
    {
        EnsureAnisotropyCapsQueried();

        TextureTarget target = OpenGLTextureOperations.GetTarget(texture.Type);
        OpenGLTextureOperations.Bind(_gl, texture);
        // GL_TEXTURE_LOD_BIAS does not exist in WebGL2 / OpenGL ES 3.0.
        if (!_isWebGL2)
            _gl.TexParameter(target, (GLEnum)0x8501, Math.Clamp(mipBias, -_maxTextureLodBias, _maxTextureLodBias)); // GL_TEXTURE_LOD_BIAS

        _textureSamplers.TryGetValue(texture.Handle, out OpenGLTextureSamplerRecord rec);
        if (rec.Target == 0)
        {
            rec.Target = target;
            rec.Min = TextureMin.Linear;
            rec.Mag = TextureMag.Linear;
        }
        rec.MipBias = mipBias;
        rec.AnisoLevel = anisoLevel;
        rec.HasMipBias = true;
        _textureSamplers[texture.Handle] = rec;

        _appliedAnisoMode = Rendering.QualitySettings.AnisotropicFiltering;
        ApplyTextureAnisotropy(target, texture.Handle, rec.Min, rec.Mag, anisoLevel);
    }
    private readonly OpenGLPropertyApply _propertyApply;
    private readonly OpenGLRasterStateApply _rasterStateApply;

    public OpenGLCommandExecutor(GL gl, Action<GraphicsFrameBuffer>? deleteFramebuffer = null,
        Action<GraphicsVertexArray>? deleteVertexArray = null, OpenGLContainerLifetime? containerLifetime = null,
        bool isWebGL2 = false, bool useSlangBlocks = false)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _isWebGL2 = isWebGL2;
        _useSlangBlocks = useSlangBlocks || isWebGL2;
        _deleteFramebuffer = deleteFramebuffer;
        _deleteVertexArray = deleteVertexArray;
        _containerLifetime = containerLifetime ?? new OpenGLContainerLifetime();
        _propertyApply = new OpenGLPropertyApply(gl);
        _rasterStateApply = new OpenGLRasterStateApply(gl, isWebGL2);
    }

    public void Dispose()
    {
        DisposeWebGL2Ubos();
        ReleaseContextContainers();
        _propertyApply.Dispose();
    }

    // ─────────────────────── Mirror state ───────────────────────
    //
    // GL state mirrors used to skip redundant binds. The executor is the sole GL
    // writer (all mutations route through CB opcodes), so these stay in sync as
    // long as we invalidate them when resources are disposed and when external
    // backend helpers that bypass the cache mutate the corresponding state (currently
    // only OpenGLBufferOperations for the ELEMENT_ARRAY_BUFFER / VAO 0 workaround).

    private GraphicsProgram? _boundProgram;

    // Cached GL handles 0 means "default" (backbuffer / no VAO).
    private uint _lastDrawFb;
    private uint _lastReadFb;
    private uint _lastBoundVAO;

    /// <summary>Invalidate the VAO bind cache. Called by OpenGLBufferOperations when
    /// it forces VAO 0 to safely manipulate ELEMENT_ARRAY_BUFFER state.</summary>
    internal void InvalidateBoundVAO() => _lastBoundVAO = 0;

    private RasterizerState _raster;
    private bool _rasterInitialized;

    // Sticky property bindings applied per-draw onto the bound program.
    private PropertyState? _boundProperties;
    private PropertyState? _boundInstanceProperties;

    // When set, the executor also fills in shader defaults for any property the
    // material doesn't override. Set via SetMaterialProperties; cleared when
    // SetProperties or ClearProperties is encoded. We only need the Shader (not the
    // full Material) since the snapshotted properties already capture the overrides.
    private Resources.Shader? _boundShader;

    // Globals walk runs per draw GraphicsProgram.uniformCache dedupes the actual
    // uniform uploads, so the cost is just dictionary enumeration.

    // No cross-draw texture-unit cache. Slot assignment in PrepareDraw is dynamic
    // (depends on how many globals + material props are bound this draw), so a
    // cached "unit X = texture Y" mapping would desync within a single frame.

    // Direct textures remain bound until SetShader, just like scalar uniforms.
    // Rebind the complete set after the bulk property walks on every draw: slot
    // allocation restarts each draw, so rebinding only changed samplers aliases
    // unchanged samplers to unrelated textures. Replace by name to bound storage.
    private readonly List<(string name, GraphicsTexture tex, float decode)> _pendingDirectTextures = new(8);

    // Dirty-tracking state for PrepareDraw: skips redundant FillShaderDefaults / ApplyGlobals /
    // ApplyMaterial / ApplyInstance / texture-unit walks across draws sharing the same program and
    // immutable PropertyState snapshots (Node 3 SRP-Batcher state dedup).
    private long _glGlobalsVersion;
    private int _glTextureUnitStateVersion;
    private int _directTexVersion;
    private bool _hasDirectUniformOverrides;
    private GraphicsProgram? _lastPreparedProgram;
    private uint _lastPreparedProgramHandle;
    private uint _lastPreparedGlobalBufHandle;
    private long _lastPreparedGlobalsVersion = -1;
    private int _lastPreparedTexUnitStateVersion = -1;
    private PropertyState? _lastPreparedMaterialProps;
    private long _lastPreparedMaterialSnapshotId;
    private Resources.Shader? _lastPreparedMaterialShader;
    private int _lastPreparedMaterialTexSlotEnd;
    private PropertyState? _lastPreparedInstanceProps;
    private long _lastPreparedInstanceSnapshotId;
    private int _lastPreparedDirectTexVersion = -1;
    private int _lastPreparedDirectTexCount = -1;
    private bool _lastPreparedHadDirectUniforms;

    // ─────────────────────── Entry point ───────────────────────

    [HotPath]
    public void Execute(CommandBuffer cmd)
    {
        var stream = cmd._stream.AsSpan(0, cmd._streamPos);
        var objects = cmd._objects;
        var store = cmd._store;
        var fdScope = cmd._fdScopeKind;
        int pos = 0;

        while (pos < stream.Length)
        {
            CommandOpcode op = ReadOpcode(stream, ref pos);
            switch (op)
            {
                case CommandOpcode.SetRenderTarget:
                {
                    var fb = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    ApplyRenderTarget(fb, fb);
                    break;
                }
                case CommandOpcode.SetRenderTargets:
                {
                    var draw = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    var read = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    ApplyRenderTarget(draw, read);
                    break;
                }
                case CommandOpcode.SetViewport:
                {
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    _gl.Viewport(x, y, w, h);
                    break;
                }
                case CommandOpcode.SetScissor:
                {
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    _gl.Enable(EnableCap.ScissorTest);
                    _gl.Scissor(x, y, w, h);
                    break;
                }
                case CommandOpcode.DisableScissor:
                {
                    _gl.Disable(EnableCap.ScissorTest);
                    break;
                }
                case CommandOpcode.ClearRenderTarget:
                {
                    ClearFlags flags = (ClearFlags)ReadU8(stream, ref pos);
                    float r = ReadF32(stream, ref pos);
                    float g = ReadF32(stream, ref pos);
                    float b = ReadF32(stream, ref pos);
                    float a = ReadF32(stream, ref pos);
                    float depth = ReadF32(stream, ref pos);
                    int stencil = ReadI32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoClear(flags, r, g, b, a, depth, stencil);
                    break;
                }
                case CommandOpcode.BlitFramebuffer:
                {
                    int sx = ReadI32(stream, ref pos);
                    int sy = ReadI32(stream, ref pos);
                    int sw = ReadI32(stream, ref pos);
                    int sh = ReadI32(stream, ref pos);
                    int dx = ReadI32(stream, ref pos);
                    int dy = ReadI32(stream, ref pos);
                    int dw = ReadI32(stream, ref pos);
                    int dh = ReadI32(stream, ref pos);
                    ClearFlags mask = (ClearFlags)ReadU8(stream, ref pos);
                    BlitFilter filter = (BlitFilter)ReadU8(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoBlit(sx, sy, sw, sh, dx, dy, dw, dh, mask, filter);
                    break;
                }
                case CommandOpcode.SetRasterState:
                {
                    // Eager apply: old Graphics.SetState pushed to GL synchronously,
                    // so a Clear after it saw the correct DepthMask. Lazy-apply would
                    // let Clear run with stale DepthMask between frames and silently
                    // skip the depth clear.
                    var next = ReadStruct<RasterizerState>(stream, ref pos);
                    _rasterStateApply.Apply(in next);
                    _raster = next;
                    _rasterInitialized = true;
                    break;
                }
                case CommandOpcode.SetShader:
                {
                    object? shader = objects[ReadU16(stream, ref pos)];
                    GraphicsProgram? prog = shader switch
                    {
                        null => null,
                        GraphicsProgram program => program,
                        ShaderVariant variant => variant.GlProgram ?? ThrowNonOpenGlVariant(),
                        _ => ThrowInvalidShaderObject(shader),
                    };
                    BindProgram(prog);
                    // Pending per-uniform texture binds were meant for the previous
                    // shader's uniform layout drop them so they don't get applied to
                    // a different program at the next draw.
                    if (_pendingDirectTextures.Count > 0)
                    {
                        _pendingDirectTextures.Clear();
                        _directTexVersion++;
                    }
                    _hasDirectUniformOverrides = false;
                    break;
                }
                case CommandOpcode.SetProperties:
                {
                    _boundProperties = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    _boundShader = null;
                    break;
                }
                case CommandOpcode.SetMaterialProperties:
                {
                    _boundProperties = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    _boundShader = (Resources.Shader?)objects[ReadU16(stream, ref pos)];
                    break;
                }
                case CommandOpcode.ClearProperties:
                {
                    _boundProperties = null;
                    _boundShader = null;
                    break;
                }
                case CommandOpcode.SetInstanceProperties:
                {
                    _boundInstanceProperties = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    break;
                }
                case CommandOpcode.ClearInstanceProperties:
                {
                    _boundInstanceProperties = null;
                    break;
                }
                case CommandOpcode.SetGlobalTexture:
                {
                    // Direct dict write public PropertyState.SetGlobalTexture
                    // would recursively submit a CB from inside the executor.
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex = (Texture2D?)objects[ReadU16(stream, ref pos)];
                    if (tex != null) PropertyState.s_globalTextures[name] = tex;
                    else PropertyState.s_globalTextures.TryRemove(name, out _);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.ClearGlobalTexture:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalTextures.TryRemove(name, out _);
                    PropertyState.s_globalTextures3D.TryRemove(name, out _);
                    PropertyState.s_globalTextures2DArray.TryRemove(name, out _);
                    PropertyState.s_globalTexturesCube.TryRemove(name, out _);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalInt:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalInts[name] = ReadI32(stream, ref pos);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalFloat:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalFloats[name] = ReadF32(stream, ref pos);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalVec2:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalVectors2[name] = ReadStruct<Float2>(stream, ref pos);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalVec3:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalVectors3[name] = ReadStruct<Float3>(stream, ref pos);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalVec4:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalVector4Internal(name, ReadStruct<Float4>(stream, ref pos));
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalColor:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalColorInternal(name, ReadStruct<Color>(stream, ref pos));
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalMatrix:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalMatrices[name] = ReadStruct<Float4x4>(stream, ref pos);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalMatrices:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (Float4x4[])objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalMatricesInternal(name, values);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalBuffer:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var buf = (GraphicsBuffer)objects[ReadU16(stream, ref pos)]!;
                    uint binding = ReadU32(stream, ref pos);
                    PropertyState.s_globalBuffers[name] = buf;
                    PropertyState.s_globalBufferBindings[name] = binding;
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalTexture3D:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex = (Texture3D?)objects[ReadU16(stream, ref pos)];
                    if (tex != null) PropertyState.s_globalTextures3D[name] = tex;
                    else PropertyState.s_globalTextures3D.TryRemove(name, out _);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalTextureCube:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex = (Cubemap?)objects[ReadU16(stream, ref pos)];
                    if (tex != null) PropertyState.s_globalTexturesCube[name] = tex;
                    else PropertyState.s_globalTexturesCube.TryRemove(name, out _);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalTexture2DArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex = (Texture2DArray?)objects[ReadU16(stream, ref pos)];
                    if (tex != null) PropertyState.s_globalTextures2DArray[name] = tex;
                    else PropertyState.s_globalTextures2DArray.TryRemove(name, out _);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalFloatArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (float[]?)objects[ReadU16(stream, ref pos)];
                    PropertyState.SetGlobalFloatArrayInternal(name, values);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetGlobalVectorArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (Float4[]?)objects[ReadU16(stream, ref pos)];
                    PropertyState.SetGlobalVectorArrayInternal(name, values);
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.ClearAllGlobals:
                {
                    PropertyState.ClearGlobalsInternal();
                    _glGlobalsVersion++;
                    break;
                }
                case CommandOpcode.SetUniformFloat:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    float v = ReadF32(stream, ref pos);
                    if (_boundProgram == null) break;
                    _propertyApply.SetFloatCached(_boundProgram, name, v);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformInt:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    int v = ReadI32(stream, ref pos);
                    if (_boundProgram == null) break;
                    _propertyApply.SetIntCached(_boundProgram, name, v);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformVec2:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Float2 v = new(ReadF32(stream, ref pos), ReadF32(stream, ref pos));
                    if (_boundProgram == null) break;
                    _propertyApply.SetVec2Cached(_boundProgram, name, v);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformVec3:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Float3 v = new(ReadF32(stream, ref pos), ReadF32(stream, ref pos), ReadF32(stream, ref pos));
                    if (_boundProgram == null) break;
                    _propertyApply.SetVec3Cached(_boundProgram, name, v);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformVec4:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Float4 v = new(ReadF32(stream, ref pos), ReadF32(stream, ref pos), ReadF32(stream, ref pos), ReadF32(stream, ref pos));
                    if (_boundProgram == null) break;
                    _propertyApply.SetVec4Cached(_boundProgram, name, v);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformMatrix:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Float4x4 m = ReadStruct<Float4x4>(stream, ref pos);
                    if (_boundProgram == null) break;
                    if (_useSlangBlocks)
                    {
                        UpdateWebGL2ObjectMatrix(name, in m);
                        if (!GetWebGL2ProgramLayout(_boundProgram).HasAnySlangBlock)
                            _propertyApply.SetMatrixCached(_boundProgram, name, in m);
                    }
                    else
                    {
                        _propertyApply.SetMatrixCached(_boundProgram, name, in m);
                    }
                    if (name is not ("xengine_ObjectToWorld" or "xengine_WorldToObject" or "xengine_PrevObjectToWorld"))
                        _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformMatrixArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    uint count = ReadU32(stream, ref pos);
                    var blob = ReadBlob<Float4x4>(stream, ref pos, store);
                    if (_boundProgram == null) break;
                    _propertyApply.SetMatrixArray(_boundProgram, name, (uint)count, blob);
                    _hasDirectUniformOverrides = true;
                    break;
                }
                case CommandOpcode.SetUniformTexture:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex = (GraphicsTexture?)objects[ReadU16(stream, ref pos)];
                    float decode = ReadU8(stream, ref pos);
                    if (tex == null) break;
                    // Defer binding to PrepareDraw so the slot allocation happens
                    // after globals/material/instance have consumed their slots.
                    int index = 0;
                    for (; index < _pendingDirectTextures.Count; index++)
                        if (_pendingDirectTextures[index].name == name) break;
                    if (index < _pendingDirectTextures.Count)
                        _pendingDirectTextures[index] = (name, tex, decode);
                    else
                        _pendingDirectTextures.Add((name, tex, decode));
                    _directTexVersion++;
                    break;
                }
                case CommandOpcode.SetUniformBuffer:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var buf = (GraphicsBuffer?)objects[ReadU16(stream, ref pos)];
                    uint binding = ReadU32(stream, ref pos);
                    if (_boundProgram == null || buf == null) break;
                    _propertyApply.BindUniformBuffer(_boundProgram, name, buf, binding, this);
                    break;
                }
                case CommandOpcode.UpdateBuffer:
                {
                    var buf = (GraphicsBuffer?)objects[ReadU16(stream, ref pos)];
                    uint dstOffset = ReadU32(stream, ref pos);
                    var blob = ReadBlob<byte>(stream, ref pos, store);
                    if (buf != null) DoUpdateBuffer(buf, dstOffset, blob);
                    break;
                }
                case CommandOpcode.UpdateTexture:
                {
                    var tex = (GraphicsTexture?)objects[ReadU16(stream, ref pos)];
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    int mip = ReadI32(stream, ref pos);
                    var blob = ReadBlob<byte>(stream, ref pos, store);
                    if (tex != null)
                    {
                        DoUpdateTexture(tex, mip, x, y, w, h, blob);
                        InvalidateTextureUnitCache();
                        _glTextureUnitStateVersion++;
                    }
                    break;
                }
                case CommandOpcode.GenerateMipmap:
                {
                    var tex = (GraphicsTexture?)objects[ReadU16(stream, ref pos)];
                    if (tex != null)
                    {
                        OpenGLTextureOperations.GenerateMipmap(_gl, tex);
                        InvalidateTextureUnitCache();
                        _glTextureUnitStateVersion++;
                    }
                    break;
                }
                case CommandOpcode.DrawIndexed:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topo = (Topology)ReadU8(stream, ref pos);
                    uint indexCount = ReadU32(stream, ref pos);
                    uint startIndex = ReadU32(stream, ref pos);
                    int baseVertex = ReadI32(stream, ref pos);
                    bool i32 = ReadU8(stream, ref pos) != 0;
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoDrawIndexed(vao, topo, indexCount, startIndex, baseVertex, i32);
                    break;
                }
                case CommandOpcode.DrawIndexedInstanced:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topo = (Topology)ReadU8(stream, ref pos);
                    uint indexCount = ReadU32(stream, ref pos);
                    uint instanceCount = ReadU32(stream, ref pos);
                    uint startIndex = ReadU32(stream, ref pos);
                    int baseVertex = ReadI32(stream, ref pos);
                    bool i32 = ReadU8(stream, ref pos) != 0;
                    uint firstInstance = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoDrawIndexedInstanced(vao, topo, indexCount, instanceCount, startIndex, baseVertex, i32, firstInstance);
                    break;
                }
                case CommandOpcode.DrawArrays:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topo = (Topology)ReadU8(stream, ref pos);
                    int first = ReadI32(stream, ref pos);
                    uint count = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoDrawArrays(vao, topo, first, count);
                    break;
                }
                case CommandOpcode.CreateBuffer:
                {
                    var buf = (GraphicsBuffer)objects[ReadU16(stream, ref pos)]!;
                    bool dynamic = ReadU8(stream, ref pos) != 0;
                    var data = ReadBlob<byte>(stream, ref pos, store);
                    OpenGLBufferOperations.Create(_gl, this, buf, dynamic, data);
                    break;
                }
                case CommandOpcode.DisposeBuffer:
                {
                    var buf = (GraphicsBuffer)objects[ReadU16(stream, ref pos)]!;
                    if (buf.Handle != 0)
                    {
                        if (_useSlangBlocks)
                            InvalidateWebGL2BufferHandle(buf.Handle);
                        _gl.DeleteBuffer(buf.Handle);
                        buf.Handle = 0;
                    }
                    break;
                }
                case CommandOpcode.CreateTexture:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    OpenGLTextureOperations.Create(_gl, tex);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.DisposeTexture:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    if (tex.Handle != 0)
                    {
                        _textureSamplers.Remove(tex.Handle);
                        _gl.DeleteTexture(tex.Handle);
                        tex.Handle = 0;
                        InvalidateTextureUnitCache();
                        _glTextureUnitStateVersion++;
                    }
                    break;
                }
                case CommandOpcode.AllocateTexture2D:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    int border = ReadI32(stream, ref pos);
                    var data = ReadBlob<byte>(stream, ref pos, store);
                    OpenGLTextureOperations.Allocate2D(_gl, tex, -1, mip, w, h, border, data);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.AllocateTextureCubeFace:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int face = ReadI32(stream, ref pos);
                    int mip = ReadI32(stream, ref pos);
                    uint size = ReadU32(stream, ref pos);
                    var data = ReadBlob<byte>(stream, ref pos, store);
                    OpenGLTextureOperations.Allocate2D(_gl, tex, face, mip, size, size, 0, data);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.AllocateTexture3D:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    uint d = ReadU32(stream, ref pos);
                    var data = ReadBlob<byte>(stream, ref pos, store);
                    OpenGLTextureOperations.Allocate3D(_gl, tex, mip, w, h, d, data);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.UpdateTexture3D:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    int z = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    uint d = ReadU32(stream, ref pos);
                    var data = ReadBlob<byte>(stream, ref pos, store);
                    OpenGLTextureOperations.Update3D(_gl, tex, mip, x, y, z, w, h, d, data);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.SetTextureWrap:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    byte axis = ReadU8(stream, ref pos);
                    var mode = (TextureWrap)ReadU8(stream, ref pos);
                    OpenGLTextureOperations.SetWrap(_gl, tex, axis, mode, _isWebGL2);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.SetTextureSamplerParametersOp:
                {
                    var texture = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    float mipBias = ReadF32(stream, ref pos);
                    int anisoLevel = ReadI32(stream, ref pos);
                    SetTextureSamplerParameters(texture, mipBias, anisoLevel);
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.SetTextureFiltersOp:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    var min = (TextureMin)ReadU8(stream, ref pos);
                    var mag = (TextureMag)ReadU8(stream, ref pos);
                    OpenGLTextureOperations.SetFilters(_gl, tex, min, mag);
                    if (tex.Handle != 0)
                    {
                        TextureTarget target = OpenGLTextureOperations.GetTarget(tex.Type);
                        _textureSamplers.TryGetValue(tex.Handle, out OpenGLTextureSamplerRecord rec);
                        rec.Target = target;
                        rec.Min = min;
                        rec.Mag = mag;
                        _textureSamplers[tex.Handle] = rec;
                        _appliedAnisoMode = Rendering.QualitySettings.AnisotropicFiltering;
                        ApplyTextureAnisotropy(target, tex.Handle, min, mag, rec.AnisoLevel);
                    }
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.SetTextureCompareMode:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    bool enabled = ReadU8(stream, ref pos) != 0;
                    // WebGL2 executes Slang-compiled HLSL shaders that sample _ShadowAtlas via
                    // sampler2D + explicit depth comparison; enabling GL_TEXTURE_COMPARE_MODE
                    // on a non-shadow sampler2D triggers GL_INVALID_OPERATION (GLES 3.0 §3.8.13).
                    if (!_isWebGL2)
                    {
                        OpenGLTextureOperations.SetCompareMode(_gl, tex, enabled);
                        InvalidateTextureUnitCache();
                    }
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.GetTextureData:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    var destination = (byte[])objects[ReadU16(stream, ref pos)]!;
                    unsafe
                    {
                        fixed (byte* p = destination)
                            OpenGLTextureOperations.Read(_gl, tex, -1, mip, p, _isWebGL2);
                    }
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.GetTextureCubeFaceData:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int face = ReadI32(stream, ref pos);
                    int mip = ReadI32(stream, ref pos);
                    var destination = (byte[])objects[ReadU16(stream, ref pos)]!;
                    unsafe
                    {
                        fixed (byte* p = destination)
                            OpenGLTextureOperations.Read(_gl, tex, face, mip, p, _isWebGL2);
                    }
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.GetTextureDataPtr:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    long raw = ReadStruct<long>(stream, ref pos);
                    unsafe { OpenGLTextureOperations.Read(_gl, tex, -1, mip, (void*)(nint)raw, _isWebGL2); }
                    InvalidateTextureUnitCache();
                    _glTextureUnitStateVersion++;
                    break;
                }
                case CommandOpcode.CreateVertexArrayOp:
                {
                    var vao = (GraphicsVertexArray)objects[ReadU16(stream, ref pos)]!;
                    _ = GetVertexArray(vao);
                    break;
                }
                case CommandOpcode.DisposeVertexArray:
                {
                    var vao = (GraphicsVertexArray)objects[ReadU16(stream, ref pos)]!;
                    if (_deleteVertexArray != null) _deleteVertexArray(vao);
                    else DeleteLocalVertexArray(vao);
                    _containerLifetime.Retire(vao);
                    vao.Handle = 0;
                    break;
                }
                case CommandOpcode.CreateFramebufferOp:
                {
                    var fb = (GraphicsFrameBuffer)objects[ReadU16(stream, ref pos)]!;
                    _ = GetFramebuffer(fb);
                    break;
                }
                case CommandOpcode.DisposeFramebuffer:
                {
                    var fb = (GraphicsFrameBuffer)objects[ReadU16(stream, ref pos)]!;
                    if (_deleteFramebuffer != null) _deleteFramebuffer(fb);
                    else DeleteLocalFramebuffer(fb);
                    _containerLifetime.Retire(fb);
                    fb.Handle = 0;
                    break;
                }
                case CommandOpcode.CompileShader:
                {
                    var program = (GraphicsProgram)objects[ReadU16(stream, ref pos)]!;
                    OpenGLProgramOperations.Compile(_gl, program);
                    break;
                }
                case CommandOpcode.DisposeShader:
                {
                    var program = (GraphicsProgram)objects[ReadU16(stream, ref pos)]!;
                    if (_useSlangBlocks)
                        InvalidateWebGL2ProgramLayout(program.Handle);
                    OpenGLProgramOperations.Delete(_gl, program);
                    break;
                }
                case CommandOpcode.BeginSample:
                {
                    string label = (string)objects[ReadU16(stream, ref pos)]!;
                    DoBeginSample(label);
                    break;
                }
                case CommandOpcode.EndSample:
                {
                    DoEndSample();
                    break;
                }
                case CommandOpcode.SetComputeShader:
                case CommandOpcode.DispatchCompute:
                case CommandOpcode.DispatchIndirect:
                case CommandOpcode.DrawIndexedIndirect:
                case CommandOpcode.ResourceBarrier:
                    if (!ComputeCommandLayout.TrySkip(op, stream, ref pos, objects))
                        ThrowUnknownOpcode(op);
                    // GL doesn't execute these ops (payload skipped above), but the Frame
                    // Debugger leaf counter must still advance to stay index-aligned with
                    // the tree and the other backends.
                    if (FrameDebuggerOpClassifier.IsLeafGpuOp(op))
                        _ = FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope);
                    break;
                case CommandOpcode.ResolveTexture:
                {
                    // GL reports a single-sample-only capability mask, so the pipeline clamps MSAA
                    // to 1x and never records this. The payload is still consumed so an explicitly
                    // recorded resolve fails with a clear message instead of desyncing the stream.
                    _ = objects[ReadU16(stream, ref pos)];
                    _ = objects[ReadU16(stream, ref pos)];
                    ThrowResolveUnsupported();
                    break;
                }
                case CommandOpcode.BeginOcclusionQuery:
                case CommandOpcode.EndOcclusionQuery:
                    // B7b — occlusion pairs are only recorded on devices that report support
                    // (Vulkan 1.2+ / D3D12). GL reports no occlusion capability; consume the
                    // payload so an explicitly recorded pair desyncs nothing but stays a no-op.
                    pos += sizeof(long);
                    break;
                default:
                    ThrowUnknownOpcode(op);
                    break;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowResolveUnsupported() =>
        throw new NotSupportedException(
            "OpenGL multisample resolve is not implemented; this device reports single-sample targets only.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUnknownOpcode(CommandOpcode op) =>
        throw new InvalidOperationException($"Unknown command opcode: {op}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GraphicsProgram ThrowNonOpenGlVariant() =>
        throw new InvalidOperationException("OpenGL command execution requires a ShaderVariant containing a GraphicsProgram.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GraphicsProgram ThrowInvalidShaderObject(object shader) =>
        throw new InvalidOperationException($"Unsupported shader command object: {shader.GetType().FullName}");

    // ─────────────────────── Apply helpers ───────────────────────

    private void ApplyRenderTarget(GraphicsFrameBuffer? draw, GraphicsFrameBuffer? read)
    {
        uint dh = draw == null ? 0 : GetFramebuffer(draw);
        uint rh = read == null ? 0 : GetFramebuffer(read);
        if (ReferenceEquals(draw, read))
        {
            if (dh != _lastDrawFb || dh != _lastReadFb)
            {
                _gl.BindFramebuffer(FramebufferTarget.Framebuffer, dh);
                _lastDrawFb = dh;
                _lastReadFb = dh;
            }
        }
        else
        {
            if (dh != _lastDrawFb)
            {
                _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, dh);
                _lastDrawFb = dh;
            }
            if (rh != _lastReadFb)
            {
                _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, rh);
                _lastReadFb = rh;
            }
        }

        // Setting a new render target implicitly resizes the viewport to the FB's
        // full size, otherwise a leftover viewport (e.g. a shadow atlas tile) would
        // clip draws into the new RT. cmd.SetViewport still overrides afterwards.
        if (draw != null)
            _gl.Viewport(0, 0, draw.Width, draw.Height);
    }

    private void BindProgram(GraphicsProgram? prog)
    {
        _boundProgram = prog;
        OpenGLProgramOperations.Use(_gl, prog);
    }

    private void BindVAO(GraphicsVertexArray? vao)
    {
        uint h = vao == null ? 0 : GetVertexArray(vao);
        if (h == _lastBoundVAO) return;
        _gl.BindVertexArray(h);
        _lastBoundVAO = h;
    }

    private void DoClear(ClearFlags flags, float r, float g, float b, float a, float depth, int stencil)
    {
        _gl.ClearColor(r, g, b, a);
        // OpenGL ES 3.0 / WebGL2 only provides glClearDepthf(float); desktop Core also supports it (GL 4.1+).
        if (_isWebGL2)
            _gl.ClearDepth(depth);
        else
            _gl.ClearDepth((double)depth);
        _gl.ClearStencil(stencil);

        ClearBufferMask mask = 0;
        if (flags.HasFlag(ClearFlags.Color)) mask |= ClearBufferMask.ColorBufferBit;
        if (flags.HasFlag(ClearFlags.Depth)) mask |= ClearBufferMask.DepthBufferBit;
        if (flags.HasFlag(ClearFlags.Stencil)) mask |= ClearBufferMask.StencilBufferBit;
        if (mask == 0) return;

        // glClear(DEPTH/STENCIL) is gated by the depth-write mask / stencil-write mask. If a
        // prior pass left writes disabled, the clear is silently skipped. Force the masks on
        // for the clear, then restore the cached raster state.
        bool clearDepth = flags.HasFlag(ClearFlags.Depth);
        bool clearStencil = flags.HasFlag(ClearFlags.Stencil);
        bool clearColor = flags.HasFlag(ClearFlags.Color);
        if (clearDepth) _gl.DepthMask(true);
        if (clearStencil) _gl.StencilMask(0xFF);
        if (clearColor) _gl.ColorMask(true, true, true, true);

        _gl.Clear(mask);

        if (clearDepth) _gl.DepthMask(_raster.DepthWrite);
        if (clearStencil) _gl.StencilMask((uint)_raster.StencilWriteMask);
        if (clearColor) _rasterStateApply.ApplyColorMask(_raster.ColorMask);
    }

    private void DoBlit(int sx, int sy, int sw, int sh, int dx, int dy, int dw, int dh,
                        ClearFlags mask, BlitFilter filter)
    {
        ClearBufferMask m = 0;
        if (mask.HasFlag(ClearFlags.Color)) m |= ClearBufferMask.ColorBufferBit;
        if (mask.HasFlag(ClearFlags.Depth)) m |= ClearBufferMask.DepthBufferBit;
        if (mask.HasFlag(ClearFlags.Stencil)) m |= ClearBufferMask.StencilBufferBit;

        BlitFramebufferFilter f = filter switch
        {
            BlitFilter.Linear => BlitFramebufferFilter.Linear,
            _ => BlitFramebufferFilter.Nearest,
        };
        _gl.BlitFramebuffer(sx, sy, sw, sh, dx, dy, dw, dh, m, f);
    }

    private void DoUpdateBuffer(GraphicsBuffer buf, uint dstOffset, ReadOnlySpan<byte> data)
    {
        OpenGLBufferOperations.Update(_gl, this, buf, dstOffset, data);
    }

    private void DoUpdateTexture(GraphicsTexture tex, int mip, int x, int y, uint w, uint h, ReadOnlySpan<byte> data)
    {
        OpenGLTextureOperations.Update2D(_gl, tex, mip, x, y, w, h, data);
    }

    private void DoDrawIndexed(GraphicsVertexArray? vao, Topology topo, uint indexCount,
                                uint startIndex, int baseVertex, bool i32)
    {
        if (vao == null) return;
        PrepareDraw();
        BindVAO(vao);

        PrimitiveType mode = ToGL(topo);
        DrawElementsType fmt = i32 ? DrawElementsType.UnsignedInt : DrawElementsType.UnsignedShort;
        int indexSize = i32 ? sizeof(uint) : sizeof(ushort);

        unsafe
        {
            if (baseVertex == 0)
                _gl.DrawElements(mode, indexCount, fmt, (void*)(startIndex * indexSize));
            else if (_isWebGL2)
                ThrowWebGL2BaseVertexUnsupported();
            else
                _gl.DrawElementsBaseVertex(mode, indexCount, fmt, (void*)(startIndex * indexSize), baseVertex);
        }
    }

    private void DoDrawIndexedInstanced(GraphicsVertexArray? vao, Topology topo, uint indexCount,
                                         uint instanceCount, uint startIndex, int baseVertex, bool i32, uint firstInstance)
    {
        if (vao == null) return;
        PrepareDraw();
        BindVAO(vao);

        PrimitiveType mode = ToGL(topo);
        DrawElementsType fmt = i32 ? DrawElementsType.UnsignedInt : DrawElementsType.UnsignedShort;
        int indexSize = i32 ? sizeof(uint) : sizeof(ushort);

        unsafe
        {
            if (firstInstance == 0 && baseVertex == 0)
                _gl.DrawElementsInstanced(mode, indexCount, fmt,
                    (void*)(startIndex * indexSize), instanceCount);
            else if (_isWebGL2)
                ThrowWebGL2BaseVertexUnsupported();
            else
                _gl.DrawElementsInstancedBaseVertexBaseInstance(mode, indexCount, fmt,
                    (void*)(startIndex * indexSize), instanceCount, baseVertex, firstInstance);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWebGL2BaseVertexUnsupported() =>
        throw new NotSupportedException("WebGL2 core does not support non-zero baseVertex or firstInstance draw calls.");

    private void DoDrawArrays(GraphicsVertexArray? vao, Topology topo, int first, uint count)
    {
        if (vao == null) return;
        PrepareDraw();
        BindVAO(vao);
        _gl.DrawArrays(ToGL(topo), first, count);
    }

    /// <summary>Applies all pending state required to issue a draw call:
    /// raster state, global properties, material properties, instance properties.
    /// Texture slot counter resets each call.</summary>
    private void PrepareDraw()
    {
        if (!_rasterInitialized)
        {
            _rasterStateApply.Apply(in _raster);
            _rasterInitialized = true;
        }

        if (_boundProgram == null) return;

        var globalBuf = Rendering.GlobalUniforms.GetBuffer();
        uint globalBufHandle = globalBuf?.Handle ?? 0;
        long matSnapId = _boundProperties?.SnapshotId ?? 0;
        long instSnapId = _boundInstanceProperties?.SnapshotId ?? 0;

        bool materialStable = ReferenceEquals(_lastPreparedProgram, _boundProgram)
            && _lastPreparedProgramHandle == _boundProgram.Handle
            && _lastPreparedGlobalBufHandle == globalBufHandle
            && _lastPreparedGlobalsVersion == _glGlobalsVersion
            && _lastPreparedTexUnitStateVersion == _glTextureUnitStateVersion
            && !_hasDirectUniformOverrides
            && !_lastPreparedHadDirectUniforms
            && ReferenceEquals(_lastPreparedMaterialShader, _boundShader)
            && ((_boundProperties == null && _lastPreparedMaterialProps == null)
                || (_boundProperties != null && matSnapId > 0
                    && ReferenceEquals(_lastPreparedMaterialProps, _boundProperties)
                    && _lastPreparedMaterialSnapshotId == matSnapId));

        bool instanceStable = (_boundInstanceProperties == null && _lastPreparedInstanceProps == null)
            || (_boundInstanceProperties != null && instSnapId > 0
                && ReferenceEquals(_lastPreparedInstanceProps, _boundInstanceProperties)
                && _lastPreparedInstanceSnapshotId == instSnapId);

        bool directTexStable = _lastPreparedDirectTexVersion == _directTexVersion
            && _lastPreparedDirectTexCount == _pendingDirectTextures.Count;

        WebGL2ProgramUboLayout webGL2Layout = _useSlangBlocks ? GetWebGL2ProgramLayout(_boundProgram) : default;
        bool webGL2SlangFastPath = _useSlangBlocks && webGL2Layout.HasAnySlangBlock;

        if (materialStable && instanceStable && directTexStable)
        {
            if (_useSlangBlocks)
                BindWebGL2ObjectBlockOnly(in webGL2Layout);
            return;
        }

        if (materialStable
            && (_lastPreparedInstanceProps == null
                || (_lastPreparedInstanceProps._textures.Count == 0
                    && !MaterialUniformPacking.HasMaterialBlockOverrides(_lastPreparedInstanceProps))))
        {
            // Program, globals, shader defaults, and material uniforms/textures are unchanged:
            // re-apply only the instance slice and direct textures starting after material units.
            _texSlotCounter = _lastPreparedMaterialTexSlotEnd;
            if (_boundInstanceProperties != null)
            {
                if (webGL2SlangFastPath)
                    _propertyApply.ApplyMaterialTexturesAndBuffers(_boundInstanceProperties, _boundProgram, this);
                else
                    _propertyApply.ApplyInstance(_boundInstanceProperties, _boundProgram, this);
            }
            for (int i = 0; i < _pendingDirectTextures.Count; i++)
            {
                var (name, tex, _) = _pendingDirectTextures[i];
                if (_propertyApply.LocationOf(_boundProgram, name) < 0) continue;
                int slot = AllocateTextureSlot();
                BindTextureToUnit(slot, tex);
                _propertyApply.SetSamplerSlot(_boundProgram, name, slot);
            }
            if (_boundProgram.textureSamplingUniforms.Length > 0)
                _propertyApply.ApplyTextureSampling(_boundProgram, _boundProperties, _boundShader,
                    _boundInstanceProperties, _pendingDirectTextures);
            if (_useSlangBlocks)
            {
                _propertyApply.BindUnboundWebGL2CubemapFallback(_boundProgram, this);
                BindWebGL2SlangUniformBlocks(in webGL2Layout);
            }

            _lastPreparedInstanceProps = _boundInstanceProperties;
            _lastPreparedInstanceSnapshotId = instSnapId;
            _lastPreparedDirectTexVersion = _directTexVersion;
            _lastPreparedDirectTexCount = _pendingDirectTextures.Count;
            return;
        }

        _texSlotCounter = 0;
        _propertyApply.BoundSpecCube0 = false;

        if (globalBuf != null)
        {
            if (webGL2SlangFastPath && webGL2Layout.HasGlobalUniforms)
                BindWebGL2UboSlot(0u, globalBuf.Handle);
            else
                _propertyApply.BindUniformBuffer(_boundProgram, "GlobalUniforms", globalBuf, 0, this);
        }
        if (_useSlangBlocks)
            BindWebGL2SlangUniformBlocks(in webGL2Layout);

        if (webGL2SlangFastPath)
        {
            if (_boundShader != null && _boundShader.IsValid())
                _propertyApply.FillShaderDefaultTextures(_boundShader, _boundProperties, _boundProgram, this);

            _propertyApply.ApplyGlobalTexturesAndBuffers(_boundProgram, this);

            if (_boundProperties != null)
                _propertyApply.ApplyMaterialTexturesAndBuffers(_boundProperties, _boundProgram, this);
        }
        else
        {
            if (_boundShader != null && _boundShader.IsValid())
                _propertyApply.FillShaderDefaults(_boundShader, _boundProperties, _boundProgram, this);

            _propertyApply.ApplyGlobals(_boundProgram, this);

            if (_boundProperties != null)
                _propertyApply.ApplyMaterial(_boundProperties, _boundProgram, this);
        }

        int materialTexSlotEnd = _texSlotCounter;

        if (_boundInstanceProperties != null)
        {
            if (webGL2SlangFastPath)
                _propertyApply.ApplyMaterialTexturesAndBuffers(_boundInstanceProperties, _boundProgram, this);
            else
                _propertyApply.ApplyInstance(_boundInstanceProperties, _boundProgram, this);
        }

        for (int i = 0; i < _pendingDirectTextures.Count; i++)
        {
            var (name, tex, _) = _pendingDirectTextures[i];
            if (_propertyApply.LocationOf(_boundProgram, name) < 0) continue;
            int slot = AllocateTextureSlot();
            BindTextureToUnit(slot, tex);
            _propertyApply.SetSamplerSlot(_boundProgram, name, slot);
        }
        if (_boundProgram.textureSamplingUniforms.Length > 0)
            _propertyApply.ApplyTextureSampling(_boundProgram, _boundProperties, _boundShader,
                _boundInstanceProperties, _pendingDirectTextures);
        if (_useSlangBlocks)
            _propertyApply.BindUnboundWebGL2CubemapFallback(_boundProgram, this);

        _lastPreparedProgram = _boundProgram;
        _lastPreparedProgramHandle = _boundProgram.Handle;
        _lastPreparedGlobalBufHandle = globalBufHandle;
        _lastPreparedGlobalsVersion = _glGlobalsVersion;
        _lastPreparedTexUnitStateVersion = _glTextureUnitStateVersion;
        _lastPreparedMaterialProps = _boundProperties;
        _lastPreparedMaterialSnapshotId = matSnapId;
        _lastPreparedMaterialShader = _boundShader;
        _lastPreparedMaterialTexSlotEnd = materialTexSlotEnd;
        _lastPreparedInstanceProps = _boundInstanceProperties;
        _lastPreparedInstanceSnapshotId = instSnapId;
        _lastPreparedDirectTexVersion = _directTexVersion;
        _lastPreparedDirectTexCount = _pendingDirectTextures.Count;
        _lastPreparedHadDirectUniforms = _hasDirectUniformOverrides;
        _hasDirectUniformOverrides = false;
    }

    // ─────────────────────── Texture slot management ───────────────────────

    private int _texSlotCounter;
    private int _activeTexUnit = -1;
    private readonly uint[] _boundTexHandles = new uint[32];
    private readonly TextureTarget[] _boundTexTargets = new TextureTarget[32];

    /// <summary>Allocate the next texture unit for a texture binding within a single draw.
    /// Reset to 0 at the start of <see cref="PrepareDraw"/>.</summary>
    internal int AllocateTextureSlot() => _texSlotCounter++;

    internal void InvalidateTextureUnitCache()
    {
        _activeTexUnit = -1;
        Array.Clear(_boundTexHandles);
    }

    internal void BindTextureToUnit(int unit, GraphicsTexture tex)
    {
        RefreshOpenGLAnisotropyIfChanged();
        BindRawTextureToUnit(unit, OpenGLTextureOperations.GetTarget(tex.Type), tex.Handle);
    }

    internal void BindRawTextureToUnit(int unit, TextureTarget target, uint handle)
    {
        if ((uint)unit < (uint)_boundTexHandles.Length
            && _boundTexHandles[unit] == handle
            && _boundTexTargets[unit] == target
            && handle != 0)
        {
            return;
        }
        if (_activeTexUnit != unit)
        {
            _gl.ActiveTexture((TextureUnit)((uint)TextureUnit.Texture0 + unit));
            _activeTexUnit = unit;
        }
        _gl.BindTexture(target, handle);
        if ((uint)unit < (uint)_boundTexHandles.Length)
        {
            _boundTexHandles[unit] = handle;
            _boundTexTargets[unit] = target;
        }
    }

    // Debug markers. Compiled out in release builds the per-call overhead
    // adds up across many CBs per frame. WebGL2 has no glPushDebugGroup/glPopDebugGroup.
    [System.Diagnostics.Conditional("DEBUG")]
    private void DoBeginSample(string label)
    {
        if (_isWebGL2) return;
        try { _gl.PushDebugGroup(DebugSource.DebugSourceApplication, 0, (uint)label.Length, label); } catch { }
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private void DoEndSample()
    {
        if (_isWebGL2) return;
        try { _gl.PopDebugGroup(); } catch { }
    }

    // ─────────────────────── Stream readers ───────────────────────

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CommandOpcode ReadOpcode(ReadOnlySpan<byte> s, ref int pos)
    {
        var v = MemoryMarshal.Read<CommandOpcode>(s.Slice(pos));
        pos += sizeof(ushort);
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ReadU8(ReadOnlySpan<byte> s, ref int pos) { byte v = s[pos]; pos += 1; return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort ReadU16(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<ushort>(s.Slice(pos)); pos += sizeof(ushort); return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadI32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<int>(s.Slice(pos)); pos += sizeof(int); return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadU32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<uint>(s.Slice(pos)); pos += sizeof(uint); return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ReadF32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<float>(s.Slice(pos)); pos += sizeof(float); return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T ReadStruct<T>(ReadOnlySpan<byte> s, ref int pos) where T : unmanaged
    {
        var v = MemoryMarshal.Read<T>(s.Slice(pos));
        pos += Unsafe.SizeOf<T>();
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<T> ReadBlob<T>(ReadOnlySpan<byte> s, ref int pos, TransientStore store) where T : unmanaged
    {
        var r = ReadStruct<TransientStore.Ref>(s, ref pos);
        return store.Read<T>(r);
    }

    // ─────────────────────── Topology mapping ───────────────────────

    private static PrimitiveType ToGL(Topology t) => t switch
    {
        Topology.Points => PrimitiveType.Points,
        Topology.Lines => PrimitiveType.Lines,
        Topology.LineLoop => PrimitiveType.LineLoop,
        Topology.LineStrip => PrimitiveType.LineStrip,
        Topology.Triangles => PrimitiveType.Triangles,
        Topology.TriangleStrip => PrimitiveType.TriangleStrip,
        Topology.TriangleFan => PrimitiveType.TriangleFan,
        _ => PrimitiveType.Triangles,
    };
}
