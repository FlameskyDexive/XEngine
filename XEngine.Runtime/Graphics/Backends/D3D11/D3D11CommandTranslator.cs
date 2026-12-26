// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

using CommandBuffer = XEngine.Runtime.CommandBuffer;

namespace XEngine.Runtime.Backends.D3D11;

/// <summary>
/// Translates engine <see cref="CommandBuffer"/> recordings into Direct3D 11 immediate-context
/// commands, supporting graphics draws, MRT, depth/stencil, MSAA resolve, color/depth blits,
/// native mip generation, compute dispatch, structured/indirect buffers, and occlusion queries.
/// </summary>
internal sealed unsafe class D3D11CommandTranslator
{
    private const int MaxTrackedSrvSlots = 64;
    private const int MaxTrackedUavSlots = 8;

    private readonly D3D11GraphicsDevice _device;
    private readonly HashSet<CommandOpcode> _warnedOpcodes = new();
    private bool _warnedDrawNoShader;

    private GraphicsFrameBuffer? _pendingRenderTarget;
    private GraphicsFrameBuffer? _pendingReadTarget;
    private bool _scissorEnabled;
    private RectI _viewportRect = new(0, 0, 16384, 16384);
    private RectI _scissorRect = new(0, 0, 16384, 16384);
    private ShaderVariant? _currentShader;
    private ShaderVariant? _currentComputeShader;
    private RasterizerState _currentRaster = new();

    private readonly Dictionary<string, GraphicsBuffer> _uniformBuffers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, D3D11TransientUniformBinding> _transientUniformBuffers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GraphicsTexture> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _textureDecodeOverrides = new(StringComparer.Ordinal);
    private bool _usesTextureSampling;
    private readonly Dictionary<string, GraphicsTexture> _materialTextures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _objectTextureNames = new(StringComparer.Ordinal);

    private ObjectUniformsData _objectUniforms;
    private bool _objectUniformsDirty;
    private UIVertexUniformsData _uiVertexUniforms;
    private bool _uiVertexUniformsDirty;
    private UIFragmentUniformsData _uiFragmentUniforms;
    private bool _uiFragmentUniformsDirty;

    private PropertyState? _materialProperties;
    private Resources.Shader? _materialShader;
    private PropertyState? _instanceMaterialOverrides;
    private readonly PropertyState _mergedMaterialProperties = new();
    private bool _materialUniformsDirty;
    private bool _standardLightingDirty;
    private bool _standardShadowsDirty;
    private bool _standardReflectionProbesDirty;
    private bool _standardLightCookiesDirty;
    private bool _hasDirectTextureOverrides;
    private bool _hasObjectSamplingOverride;

    // Per-frame SRP-Batcher Material CB cache keyed by immutable (SnapshotId, VariantId, BlockName).
    // Only active when the device supports D3D11.1 ConstantBufferOffsetting and stays valid until
    // the dynamic ring wraps or global uniforms mutate.
    private readonly Dictionary<(long SnapshotId, int VariantId, string BlockName), D3D11TransientUniformBinding> _frameMaterialCbCache = new(128);
    private D3D11TransientUniformBinding _cachedLightingCb;
    private bool _cachedLightingValid;
    private D3D11TransientUniformBinding _cachedShadowsCb;
    private bool _cachedShadowsValid;
    private D3D11TransientUniformBinding _cachedReflectionProbesCb;
    private bool _cachedReflectionProbesValid;
    private D3D11TransientUniformBinding _cachedLightCookiesCb;
    private bool _cachedLightCookiesValid;
    private uint _cachedRingGeneration;

    private byte[]? _genericUniformScratch;
    private Texture2D? _whiteTextureFallbackRef;
    private Texture2D? _blackTextureFallbackRef;

    // Tracked immediate-context state to eliminate redundant calls and prevent RTV/DSV/SRV/UAV hazards.
    private D3D11FramebufferResource? _boundFramebuffer;
    private bool _boundBackbuffer;
    private ID3D11VertexShader? _lastVs;
    private ID3D11PixelShader? _lastPs;
    private ID3D11ComputeShader? _lastCs;
    private ID3D11InputLayout? _lastInputLayout;
    private ID3D11RasterizerState? _lastRasterizer;
    private ID3D11DepthStencilState? _lastDepthStencil;
    private int _lastStencilRef = -1;
    private ID3D11BlendState? _lastBlend;
    private PrimitiveTopology _lastTopology = (PrimitiveTopology)(-1);
    private uint _lastBoundVaoHandle;
    private bool _lastBoundVaoIncludeInstance;
    private ID3D11Buffer? _lastIndexBuffer;
    private bool _lastIndexBuffer32;

    // Bound SRV resource tracking (per stage) to clear overlapping slots before OMSetRenderTargets.
    private readonly ID3D11Resource?[] _boundVsSrvs = new ID3D11Resource?[MaxTrackedSrvSlots];
    private readonly ID3D11Resource?[] _boundPsSrvs = new ID3D11Resource?[MaxTrackedSrvSlots];
    private readonly ID3D11Resource?[] _boundCsSrvs = new ID3D11Resource?[MaxTrackedSrvSlots];
    private int _maxBoundVsSrv = -1;
    private int _maxBoundPsSrv = -1;
    private int _maxBoundCsSrv = -1;
    private int _maxBoundCsUav = -1;

    // Zero-alloc reusable call scratch arrays.
    private readonly ID3D11Buffer[] _cb1Buffer = new ID3D11Buffer[1];
    private readonly uint[] _cb1First = new uint[1];
    private readonly uint[] _cb1Num = new uint[1];
    private ID3D11Buffer[] _vbBuffersScratch = new ID3D11Buffer[8];
    private uint[] _vbStridesScratch = new uint[8];
    private uint[] _vbOffsetsScratch = new uint[8];
    private readonly ID3D11UnorderedAccessView?[] _nullUavs = new ID3D11UnorderedAccessView?[MaxTrackedUavSlots];

    private static readonly ConcurrentDictionary<string, byte> s_degradedDraws = new();

    public D3D11CommandTranslator(D3D11GraphicsDevice device)
    {
        _device = device;
    }

    internal void BeginFrameReset()
    {
        InvalidateUniformCaches();
        ResetTrackedContextState();
    }

    internal void InvalidateTrackedTargets()
    {
        _boundFramebuffer = null;
        _boundBackbuffer = false;
        _lastStencilRef = -1;
    }

    private void InvalidateUniformCaches()
    {
        _frameMaterialCbCache.Clear();
        _cachedLightingValid = false;
        _cachedShadowsValid = false;
        _cachedReflectionProbesValid = false;
        _cachedLightCookiesValid = false;
        _cachedRingGeneration = _device.UniformRingGeneration;
    }

    private void ResetTrackedContextState()
    {
        _boundFramebuffer = null;
        _boundBackbuffer = false;
        _lastVs = null;
        _lastPs = null;
        _lastCs = null;
        _lastInputLayout = null;
        _lastRasterizer = null;
        _lastDepthStencil = null;
        _lastStencilRef = -1;
        _lastBlend = null;
        _lastTopology = (PrimitiveTopology)(-1);
        InvalidateTrackedInputAssembly();
        Array.Clear(_boundVsSrvs);
        Array.Clear(_boundPsSrvs);
        Array.Clear(_boundCsSrvs);
        _maxBoundVsSrv = -1;
        _maxBoundPsSrv = -1;
        _maxBoundCsSrv = -1;
        _maxBoundCsUav = -1;
    }

    private void InvalidateTrackedInputAssembly()
    {
        _lastBoundVaoHandle = 0;
        _lastBoundVaoIncludeInstance = false;
        _lastIndexBuffer = null;
        _lastIndexBuffer32 = false;
    }

    private void MarkGlobalsDirty()
    {
        _standardLightingDirty = true;
        _standardShadowsDirty = true;
        _standardReflectionProbesDirty = true;
        _standardLightCookiesDirty = true;
        _cachedLightingValid = false;
        _cachedShadowsValid = false;
        _cachedReflectionProbesValid = false;
        _cachedLightCookiesValid = false;
        _materialUniformsDirty = true;
        _frameMaterialCbCache.Clear();
    }

    public void Translate(CommandBuffer commandBuffer, ID3D11DeviceContext context, bool preserveUniformArena = false)
    {
        var stream = commandBuffer._stream.AsSpan(0, commandBuffer._streamPos);
        var objects = commandBuffer._objects;
        var store = commandBuffer._store;
        var fdScope = commandBuffer._fdScopeKind;
        int pos = 0;

        _uniformBuffers.Clear();
        _transientUniformBuffers.Clear();
        _textures.Clear();
        _textureDecodeOverrides.Clear();
        _materialTextures.Clear();
        _objectTextureNames.Clear();
        _objectUniforms = ObjectUniformsData.Identity;
        _objectUniformsDirty = true;
        _uiVertexUniforms = default;
        _uiVertexUniformsDirty = true;
        _uiFragmentUniforms = default;
        _uiFragmentUniformsDirty = true;
        _materialProperties = null;
        _materialShader = null;
        _instanceMaterialOverrides = null;
        _materialUniformsDirty = true;
        _hasDirectTextureOverrides = false;
        _hasObjectSamplingOverride = false;

        if (!preserveUniformArena || _cachedRingGeneration != _device.UniformRingGeneration)
        {
            if (!preserveUniformArena)
                _device.ResetTransientUniformArena();
            InvalidateUniformCaches();
        }

        bool canReuseSystemCbs = preserveUniformArena
            && _device.SupportsConstantBufferOffsetting
            && _cachedRingGeneration == _device.UniformRingGeneration;

        if (canReuseSystemCbs && _cachedLightingValid)
        {
            _transientUniformBuffers["StandardLighting"] = _cachedLightingCb;
            _standardLightingDirty = false;
        }
        else _standardLightingDirty = true;

        if (canReuseSystemCbs && _cachedShadowsValid)
        {
            _transientUniformBuffers["StandardShadows"] = _cachedShadowsCb;
            _standardShadowsDirty = false;
        }
        else _standardShadowsDirty = true;

        if (canReuseSystemCbs && _cachedReflectionProbesValid)
        {
            _transientUniformBuffers["StandardReflectionProbes"] = _cachedReflectionProbesCb;
            _standardReflectionProbesDirty = false;
        }
        else _standardReflectionProbesDirty = true;

        if (canReuseSystemCbs && _cachedLightCookiesValid)
        {
            _transientUniformBuffers["StandardLightCookies"] = _cachedLightCookiesCb;
            _standardLightCookiesDirty = false;
        }
        else _standardLightCookiesDirty = true;

        _currentComputeShader = null;
        GraphicsBuffer? globalUniforms = GlobalUniforms.GetBuffer();
        if (globalUniforms is { Handle: not 0 })
            _uniformBuffers["GlobalUniforms"] = globalUniforms;

        while (pos < stream.Length)
        {
            CommandOpcode op = ReadOpcode(stream, ref pos);
            switch (op)
            {
                case CommandOpcode.SetRenderTarget:
                {
                    var framebuffer = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    SetRenderTarget(context, framebuffer);
                    _pendingReadTarget = framebuffer;
                    break;
                }
                case CommandOpcode.SetRenderTargets:
                {
                    var draw = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    var read = (GraphicsFrameBuffer?)objects[ReadU16(stream, ref pos)];
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    SetRenderTarget(context, draw);
                    _pendingReadTarget = read;
                    break;
                }
                case CommandOpcode.SetViewport:
                {
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    context.RSSetViewport(x, y, w, h, 0f, 1f);
                    _viewportRect = new RectI(x, y, checked((int)w), checked((int)h));
                    break;
                }
                case CommandOpcode.SetScissor:
                {
                    int x = ReadI32(stream, ref pos);
                    int y = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    _scissorEnabled = true;
                    _scissorRect = new RectI(x, y, checked((int)w), checked((int)h));
                    ApplyCurrentScissor(context);
                    break;
                }
                case CommandOpcode.DisableScissor:
                {
                    _scissorEnabled = false;
                    ApplyCurrentScissor(context);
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
                    DoClear(context, flags, r, g, b, a, depth, stencil);
                    break;
                }
                case CommandOpcode.BlitFramebuffer:
                {
                    int srcX = ReadI32(stream, ref pos);
                    int srcY = ReadI32(stream, ref pos);
                    int srcWidth = ReadI32(stream, ref pos);
                    int srcHeight = ReadI32(stream, ref pos);
                    int dstX = ReadI32(stream, ref pos);
                    int dstY = ReadI32(stream, ref pos);
                    int dstWidth = ReadI32(stream, ref pos);
                    int dstHeight = ReadI32(stream, ref pos);
                    ClearFlags mask = (ClearFlags)ReadU8(stream, ref pos);
                    BlitFilter filter = (BlitFilter)ReadU8(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoBlit(context, srcX, srcY, srcWidth, srcHeight, dstX, dstY, dstWidth, dstHeight, mask, filter);
                    break;
                }
                case CommandOpcode.ResolveTexture:
                {
                    var source = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    var destination = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DoResolveTexture(context, source, destination);
                    break;
                }
                case CommandOpcode.GetTextureData:
                {
                    var texture = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    int mip = ReadI32(stream, ref pos);
                    var destination = objects[ReadU16(stream, ref pos)] as byte[];
                    ReadTextureData(texture, mip, destination);
                    break;
                }
                case CommandOpcode.GetTextureDataPtr:
                {
                    var texture = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    int mip = ReadI32(stream, ref pos);
                    nint destination = (nint)ReadI64(stream, ref pos);
                    ReadTextureData(texture, mip, destination);
                    break;
                }
                case CommandOpcode.GetTextureCubeFaceData:
                {
                    var texture = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    int face = ReadI32(stream, ref pos);
                    int mip = ReadI32(stream, ref pos);
                    var destination = objects[ReadU16(stream, ref pos)] as byte[];
                    ReadTextureCubeFaceData(texture, face, mip, destination);
                    break;
                }
                case CommandOpcode.SetShader:
                {
                    var nextShader = objects[ReadU16(stream, ref pos)] as ShaderVariant;
                    if (ReferenceEquals(_currentShader, nextShader))
                        break;
                    _currentShader = nextShader;
                    _usesTextureSampling = TextureSamplingMetadata.HasUniforms(_currentShader?.Bytecode);
                    _materialUniformsDirty = true;
                    if (_currentShader?.Bytecode?.Format != ShaderBytecodeFormat.Dxbc)
                        WarnOnce(CommandOpcode.SetShader, "D3D11 shader bind skipped: expected a DXBC ShaderVariant.");
                    else
                        _device.GetOrCreateShader(_currentShader);
                    break;
                }
                case CommandOpcode.SetInstanceProperties:
                {
                    var properties = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    ApplyObjectProperties(properties);
                    PropertyState? overrides =
                        properties != null && (MaterialUniformPacking.HasMaterialBlockOverrides(properties)
                            || (_usesTextureSampling && TextureSamplingMetadata.HasCompanionTextureOverride(_currentShader?.Bytecode, properties)))
                            ? properties
                            : null;
                    if (overrides != null || _instanceMaterialOverrides != null)
                    {
                        _instanceMaterialOverrides = overrides;
                        _materialUniformsDirty = true;
                    }
                    break;
                }
                case CommandOpcode.SetProperties:
                {
                    var nextProps = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    if (ReferenceEquals(_materialProperties, nextProps)
                        && _materialShader == null
                        && _instanceMaterialOverrides == null
                        && !_hasObjectSamplingOverride
                        && !_hasDirectTextureOverrides
                        && nextProps is { SnapshotId: > 0 })
                    {
                        ClearObjectTextureBindings();
                        break;
                    }
                    _materialProperties = nextProps;
                    _materialShader = null;
                    _instanceMaterialOverrides = null;
                    _hasDirectTextureOverrides = false;
                    _hasObjectSamplingOverride = false;
                    _materialUniformsDirty = true;
                    ApplyMaterialTextureBindings();
                    break;
                }
                case CommandOpcode.SetMaterialProperties:
                {
                    var nextProps = (PropertyState?)objects[ReadU16(stream, ref pos)];
                    var nextShader = (Resources.Shader?)objects[ReadU16(stream, ref pos)];
                    if (ReferenceEquals(_materialProperties, nextProps)
                        && ReferenceEquals(_materialShader, nextShader)
                        && _instanceMaterialOverrides == null
                        && !_hasObjectSamplingOverride
                        && !_hasDirectTextureOverrides
                        && nextProps is { SnapshotId: > 0 })
                    {
                        ClearObjectTextureBindings();
                        break;
                    }
                    _materialProperties = nextProps;
                    _materialShader = nextShader;
                    _instanceMaterialOverrides = null;
                    _hasDirectTextureOverrides = false;
                    _hasObjectSamplingOverride = false;
                    _materialUniformsDirty = true;
                    ApplyMaterialTextureBindings();
                    break;
                }
                case CommandOpcode.ClearProperties:
                {
                    _materialProperties = null;
                    _materialShader = null;
                    _instanceMaterialOverrides = null;
                    _hasDirectTextureOverrides = false;
                    _materialUniformsDirty = true;
                    ClearObjectTextureBindings();
                    MaterialUniformPacking.ClearTextureBindings(_textures);
                    MaterialUniformPacking.ClearTextureBindings(_materialTextures);
                    _textureDecodeOverrides.Clear();
                    break;
                }
                case CommandOpcode.SetGlobalTexture:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var texture = (Texture2D?)objects[ReadU16(stream, ref pos)];
                    _textureDecodeOverrides[name] = TextureSamplingMetadata.GetDecode(texture);
                    if (_usesTextureSampling) { _materialUniformsDirty = true; _frameMaterialCbCache.Clear(); }
                    if (texture != null)
                    {
                        _textures[name] = texture.Handle;
                        PropertyState.s_globalTextures[name] = texture;
                    }
                    else
                    {
                        _textures.Remove(name);
                        PropertyState.s_globalTextures.TryRemove(name, out _);
                    }
                    break;
                }
                case CommandOpcode.SetGlobalTexture3D:
                {
                    string tex3DName = (string)objects[ReadU16(stream, ref pos)]!;
                    var tex3D = (Texture3D?)objects[ReadU16(stream, ref pos)];
                    if (tex3D != null && tex3D.IsValid())
                    {
                        _textures[tex3DName] = tex3D.Handle;
                        PropertyState.s_globalTextures3D[tex3DName] = tex3D;
                    }
                    else
                    {
                        _textures.Remove(tex3DName);
                        PropertyState.s_globalTextures3D.TryRemove(tex3DName, out _);
                    }
                    break;
                }
                case CommandOpcode.SetGlobalTexture2DArray:
                {
                    string arrName = (string)objects[ReadU16(stream, ref pos)]!;
                    var arrTex = (Texture2DArray?)objects[ReadU16(stream, ref pos)];
                    if (arrTex != null && arrTex.IsValid())
                    {
                        _textures[arrName] = arrTex.Handle;
                        PropertyState.s_globalTextures2DArray[arrName] = arrTex;
                    }
                    else
                    {
                        _textures.Remove(arrName);
                        PropertyState.s_globalTextures2DArray.TryRemove(arrName, out _);
                    }
                    break;
                }
                case CommandOpcode.SetGlobalTextureCube:
                {
                    string cubeName = (string)objects[ReadU16(stream, ref pos)]!;
                    var cube = (Cubemap?)objects[ReadU16(stream, ref pos)];
                    if (cube != null && cube.IsValid())
                    {
                        _textures[cubeName] = cube.Handle;
                        PropertyState.s_globalTexturesCube[cubeName] = cube;
                    }
                    else
                    {
                        _textures.Remove(cubeName);
                        PropertyState.s_globalTexturesCube.TryRemove(cubeName, out _);
                    }
                    break;
                }
                case CommandOpcode.ClearGlobalTexture:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    _textures.Remove(name);
                    _textureDecodeOverrides[name] = 0f;
                    if (_usesTextureSampling) { _materialUniformsDirty = true; _frameMaterialCbCache.Clear(); }
                    PropertyState.s_globalTextures.TryRemove(name, out _);
                    PropertyState.s_globalTextures3D.TryRemove(name, out _);
                    PropertyState.s_globalTextures2DArray.TryRemove(name, out _);
                    PropertyState.s_globalTexturesCube.TryRemove(name, out _);
                    break;
                }
                case CommandOpcode.SetGlobalInt:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalInts[name] = ReadI32(stream, ref pos);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalFloat:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalFloats[name] = ReadF32(stream, ref pos);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalVec2:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalVectors2[name] = ReadStruct<Vector.Float2>(stream, ref pos);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalVec3:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalVectors3[name] = ReadStruct<Vector.Float3>(stream, ref pos);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalVec4:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalVector4Internal(name, ReadStruct<Vector.Float4>(stream, ref pos));
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalColor:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalColorInternal(name, ReadStruct<XEngine.Vector.Color>(stream, ref pos));
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalMatrix:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    PropertyState.s_globalMatrices[name] = ReadStruct<Vector.Float4x4>(stream, ref pos);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalMatrices:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (Vector.Float4x4[])objects[ReadU16(stream, ref pos)]!;
                    PropertyState.SetGlobalMatricesInternal(name, values);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalFloatArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (float[]?)objects[ReadU16(stream, ref pos)];
                    PropertyState.SetGlobalFloatArrayInternal(name, values);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.SetGlobalVectorArray:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    var values = (Vector.Float4[]?)objects[ReadU16(stream, ref pos)];
                    PropertyState.SetGlobalVectorArrayInternal(name, values);
                    MarkGlobalsDirty();
                    break;
                }
                case CommandOpcode.ClearAllGlobals:
                    PropertyState.ClearGlobalsInternal();
                    foreach (string name in _textures.Keys)
                        _textureDecodeOverrides[name] = 0f;
                    _textures.Clear();
                    MarkGlobalsDirty();
                    break;
                case CommandOpcode.ClearInstanceProperties:
                {
                    ClearObjectTextureBindings();
                    _objectUniforms = ObjectUniformsData.Identity;
                    _objectUniformsDirty = true;
                    if (_instanceMaterialOverrides != null)
                    {
                        _instanceMaterialOverrides = null;
                        _materialUniformsDirty = true;
                    }
                    break;
                }
                case CommandOpcode.SetUniformBuffer:
                {
                    string? name = (string?)objects[ReadU16(stream, ref pos)];
                    var buffer = (GraphicsBuffer?)objects[ReadU16(stream, ref pos)];
                    _ = ReadU32(stream, ref pos);
                    if (name != null && buffer != null)
                        _uniformBuffers[name] = buffer;
                    break;
                }
                case CommandOpcode.SetUniformFloat:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    float value = ReadF32(stream, ref pos);
                    if (UIUniformPacking.TrySetFloat(ref _uiFragmentUniforms, name, value))
                        _uiFragmentUniformsDirty = true;
                    else
                        WarnOnce(CommandOpcode.SetUniformFloat, $"D3D11CommandTranslator: uniform '{name}' is not packable.");
                    break;
                }
                case CommandOpcode.SetUniformInt:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    int value = ReadI32(stream, ref pos);
                    if (name == "_ObjectID")
                    {
                        _objectUniforms._ObjectID = value;
                        _objectUniformsDirty = true;
                    }
                    else if (UIUniformPacking.TrySetInt(ref _uiFragmentUniforms, name, value))
                        _uiFragmentUniformsDirty = true;
                    else
                        WarnOnce(CommandOpcode.SetUniformInt, $"D3D11CommandTranslator: uniform '{name}' is not packable.");
                    break;
                }
                case CommandOpcode.SetUniformVec2:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Vector.Float2 value = ReadStruct<Vector.Float2>(stream, ref pos);
                    if (UIUniformPacking.TrySetVector2(ref _uiFragmentUniforms, name, value))
                        _uiFragmentUniformsDirty = true;
                    else
                        WarnOnce(CommandOpcode.SetUniformVec2, $"D3D11CommandTranslator: uniform '{name}' is not packable.");
                    break;
                }
                case CommandOpcode.SetUniformVec4:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Vector.Float4 value = ReadStruct<Vector.Float4>(stream, ref pos);
                    if (UIUniformPacking.TrySetVector4(ref _uiFragmentUniforms, name, value))
                        _uiFragmentUniformsDirty = true;
                    else
                        WarnOnce(CommandOpcode.SetUniformVec4, $"D3D11CommandTranslator: uniform '{name}' is not packable.");
                    break;
                }
                case CommandOpcode.SetUniformMatrix:
                {
                    string name = (string)objects[ReadU16(stream, ref pos)]!;
                    Vector.Float4x4 value = ReadStruct<Vector.Float4x4>(stream, ref pos);
                    if (name == "projection")
                    {
                        _uiVertexUniforms.projection = value;
                        _uiVertexUniformsDirty = true;
                    }
                    else if (name == "xengine_ObjectToWorld")
                    {
                        _objectUniforms.xengine_ObjectToWorld = value;
                        _objectUniformsDirty = true;
                    }
                    else if (name == "xengine_WorldToObject")
                    {
                        _objectUniforms.xengine_WorldToObject = value;
                        _objectUniformsDirty = true;
                    }
                    else if (name == "xengine_PrevObjectToWorld")
                    {
                        _objectUniforms.xengine_PrevObjectToWorld = value;
                        _objectUniformsDirty = true;
                    }
                    else if (UIUniformPacking.TrySetMatrix(ref _uiFragmentUniforms, name, value))
                        _uiFragmentUniformsDirty = true;
                    else
                        WarnOnce(CommandOpcode.SetUniformMatrix, $"D3D11CommandTranslator: uniform '{name}' is not packable.");
                    break;
                }
                case CommandOpcode.SetUniformTexture:
                {
                    string? name = (string?)objects[ReadU16(stream, ref pos)];
                    var texture = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    float decode = ReadU8(stream, ref pos);
                    if (name != null && texture != null)
                    {
                        _textures[name] = texture;
                        _textureDecodeOverrides[name] = decode;
                        _hasDirectTextureOverrides = true;
                        if (_usesTextureSampling) _materialUniformsDirty = true;
                    }
                    break;
                }
                case CommandOpcode.SetTextureWrap:
                {
                    var texture = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    byte axis = ReadU8(stream, ref pos);
                    var wrap = (TextureWrap)ReadU8(stream, ref pos);
                    SetTextureWrap(texture, axis, wrap);
                    break;
                }
                case CommandOpcode.SetTextureSamplerParametersOp:
                {
                    var texture = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    float mipBias = ReadF32(stream, ref pos);
                    int anisoLevel = ReadI32(stream, ref pos);
                    SetTextureSamplerParameters(texture, mipBias, anisoLevel);
                    break;
                }
                case CommandOpcode.SetTextureFiltersOp:
                {
                    var texture = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    var min = (TextureMin)ReadU8(stream, ref pos);
                    var mag = (TextureMag)ReadU8(stream, ref pos);
                    SetTextureFilters(texture, min, mag);
                    break;
                }
                case CommandOpcode.SetRasterState:
                {
                    _currentRaster = ReadStruct<RasterizerState>(stream, ref pos);
                    break;
                }
                case CommandOpcode.DrawIndexed:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topology = (Topology)ReadU8(stream, ref pos);
                    uint indexCount = ReadU32(stream, ref pos);
                    uint startIndex = ReadU32(stream, ref pos);
                    int baseVertex = ReadI32(stream, ref pos);
                    bool index32Bit = ReadU8(stream, ref pos) != 0;
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DrawIndexed(context, vao, topology, indexCount, startIndex, baseVertex, index32Bit);
                    break;
                }
                case CommandOpcode.DrawIndexedInstanced:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topology = (Topology)ReadU8(stream, ref pos);
                    uint indexCount = ReadU32(stream, ref pos);
                    uint instanceCount = ReadU32(stream, ref pos);
                    uint startIndex = ReadU32(stream, ref pos);
                    int baseVertex = ReadI32(stream, ref pos);
                    bool index32Bit = ReadU8(stream, ref pos) != 0;
                    uint firstInstance = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DrawIndexedInstanced(context, vao, topology, indexCount, instanceCount, startIndex, baseVertex, index32Bit, firstInstance);
                    break;
                }
                case CommandOpcode.DrawArrays:
                {
                    var vao = (GraphicsVertexArray?)objects[ReadU16(stream, ref pos)];
                    Topology topology = (Topology)ReadU8(stream, ref pos);
                    int first = ReadI32(stream, ref pos);
                    uint count = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DrawArrays(context, vao, topology, first, count);
                    break;
                }
                case CommandOpcode.SetComputeShader:
                {
                    _currentComputeShader = objects[ReadU16(stream, ref pos)] as ShaderVariant;
                    if (_currentComputeShader?.Bytecode?.Format == ShaderBytecodeFormat.Dxbc
                        && _currentComputeShader.Bytecode.HasCompute)
                    {
                        _device.GetOrCreateShader(_currentComputeShader);
                    }
                    break;
                }
                case CommandOpcode.DispatchCompute:
                {
                    uint groupCountX = ReadU32(stream, ref pos);
                    uint groupCountY = ReadU32(stream, ref pos);
                    uint groupCountZ = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DispatchCompute(context, groupCountX, groupCountY, groupCountZ);
                    break;
                }
                case CommandOpcode.DispatchIndirect:
                {
                    var args = objects[ReadU16(stream, ref pos)] as GraphicsBuffer;
                    uint offset = ReadU32(stream, ref pos);
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DispatchIndirect(context, args, offset);
                    break;
                }
                case CommandOpcode.DrawIndexedIndirect:
                {
                    var vao = objects[ReadU16(stream, ref pos)] as GraphicsVertexArray;
                    Topology topology = (Topology)ReadU8(stream, ref pos);
                    var args = objects[ReadU16(stream, ref pos)] as GraphicsBuffer;
                    uint offset = ReadU32(stream, ref pos);
                    bool index32Bit = ReadU8(stream, ref pos) != 0;
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    DrawIndexedIndirect(context, vao, topology, args, offset, index32Bit);
                    break;
                }
                case CommandOpcode.ResourceBarrier:
                {
                    _ = (GpuBarrierKind)ReadU8(stream, ref pos);
                    _ = objects[ReadU16(stream, ref pos)];
                    // D3D11 immediate context tracks resource dependencies implicitly; UAV/SRV
                    // hazards are handled explicitly at bind/dispatch boundaries.
                    break;
                }
                case CommandOpcode.BeginOcclusionQuery:
                {
                    ulong queryId = unchecked((ulong)ReadI64(stream, ref pos));
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    _device.BeginOcclusionQuery(queryId);
                    break;
                }
                case CommandOpcode.EndOcclusionQuery:
                {
                    ulong queryId = unchecked((ulong)ReadI64(stream, ref pos));
                    if (FrameDebugger.NoteLeafGpuOpAndShouldSkip(fdScope)) break;
                    _device.EndOcclusionQuery(queryId);
                    break;
                }
                case CommandOpcode.CreateBuffer:
                {
                    var buf = (GraphicsBuffer)objects[ReadU16(stream, ref pos)]!;
                    bool dynamic = ReadU8(stream, ref pos) != 0;
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    CreateBuffer(buf, dynamic, data);
                    break;
                }
                case CommandOpcode.DisposeBuffer:
                {
                    var buf = (GraphicsBuffer)objects[ReadU16(stream, ref pos)]!;
                    DisposeBuffer(buf);
                    break;
                }
                case CommandOpcode.UpdateBuffer:
                {
                    var buf = (GraphicsBuffer?)objects[ReadU16(stream, ref pos)];
                    uint dstOffset = ReadU32(stream, ref pos);
                    ReadOnlySpan<byte> blob = ReadBlob<byte>(stream, ref pos, store);
                    UpdateBuffer(context, buf, dstOffset, blob);
                    break;
                }
                case CommandOpcode.CreateTexture:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    uint handle = _device.AllocateHandle();
                    tex.Handle = handle;
                    _device.Textures[handle] = new D3D11TextureResource
                    {
                        EngineFormat = tex.ImageFormat,
                        Format = D3D11Formats.ToDxgiFormat(tex.ImageFormat),
                        ResourceFormat = D3D11Formats.ToDxgiResourceFormat(tex.ImageFormat),
                        Type = tex.Type,
                    };
                    break;
                }
                case CommandOpcode.DisposeTexture:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    if (tex.Handle != 0 && _device.Textures.Remove(tex.Handle, out D3D11TextureResource? res))
                    {
                        UnbindResourceIfBound(context, res.Resource);
                        res.Dispose();
                        tex.Handle = 0;
                    }
                    break;
                }
                case CommandOpcode.AllocateTexture2D:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    _ = ReadI32(stream, ref pos); // border
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    AllocateTexture2D(context, tex, mip, w, h, data);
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
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    if (tex != null)
                        UpdateTexture2D(context, tex, mip, x, y, w, h, data);
                    break;
                }
                case CommandOpcode.AllocateTexture3D:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int mip = ReadI32(stream, ref pos);
                    uint w = ReadU32(stream, ref pos);
                    uint h = ReadU32(stream, ref pos);
                    uint d = ReadU32(stream, ref pos);
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    AllocateTexture3D(context, tex, mip, w, h, d, data);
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
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    UpdateTexture3D(context, tex, mip, x, y, z, w, h, d, data);
                    break;
                }
                case CommandOpcode.AllocateTextureCubeFace:
                {
                    var tex = (GraphicsTexture)objects[ReadU16(stream, ref pos)]!;
                    int face = ReadI32(stream, ref pos);
                    int mip = ReadI32(stream, ref pos);
                    uint size = ReadU32(stream, ref pos);
                    ReadOnlySpan<byte> data = ReadBlob<byte>(stream, ref pos, store);
                    AllocateTextureCubeFace(context, tex, face, mip, size, data);
                    break;
                }
                case CommandOpcode.GenerateMipmap:
                {
                    var texture = objects[ReadU16(stream, ref pos)] as GraphicsTexture;
                    if (texture != null)
                        GenerateMipmaps(context, texture);
                    break;
                }
                case CommandOpcode.CreateVertexArrayOp:
                {
                    var vao = (GraphicsVertexArray)objects[ReadU16(stream, ref pos)]!;
                    CreateVertexArray(vao);
                    break;
                }
                case CommandOpcode.DisposeVertexArray:
                {
                    var vao = (GraphicsVertexArray)objects[ReadU16(stream, ref pos)]!;
                    DisposeVertexArray(vao);
                    break;
                }
                case CommandOpcode.CreateFramebufferOp:
                {
                    var framebuffer = (GraphicsFrameBuffer)objects[ReadU16(stream, ref pos)]!;
                    CreateFramebuffer(framebuffer);
                    break;
                }
                case CommandOpcode.DisposeFramebuffer:
                {
                    var framebuffer = (GraphicsFrameBuffer)objects[ReadU16(stream, ref pos)]!;
                    DisposeFramebuffer(context, framebuffer);
                    break;
                }
                case CommandOpcode.BeginSample:
                {
                    _ = objects[ReadU16(stream, ref pos)];
                    break;
                }
                case CommandOpcode.EndSample:
                    break;

                default:
                    SkipOpcode(op, stream, ref pos, objects, store);
                    break;
            }
        }

        // Unbind render targets at submission end so the next submission can immediately sample
        // any rendered FBO attachment as an SRV without hitting a D3D11 RTV/SRV hazard.
        UnbindRenderTargets(context);
    }

    // ─────────────────────── Render Target / Clear / Blit / Resolve ───────────────────────

    private void SetRenderTarget(ID3D11DeviceContext context, GraphicsFrameBuffer? framebuffer)
    {
        if (ReferenceEquals(_pendingRenderTarget, framebuffer))
            return;
        UnbindRenderTargets(context);
        _pendingRenderTarget = framebuffer;
    }

    private void UnbindRenderTargets(ID3D11DeviceContext context)
    {
        if (_boundFramebuffer == null && !_boundBackbuffer)
            return;
        context.OMSetRenderTargets((ID3D11RenderTargetView?)null, null);
        _boundFramebuffer = null;
        _boundBackbuffer = false;
    }

    private void UnbindResourceIfBound(ID3D11DeviceContext context, ID3D11Resource? resource)
    {
        if (resource == null)
            return;
        for (int i = 0; i <= _maxBoundVsSrv; i++)
        {
            if (ReferenceEquals(_boundVsSrvs[i], resource))
            {
                context.VSSetShaderResource((uint)i, null);
                _boundVsSrvs[i] = null;
            }
        }
        for (int i = 0; i <= _maxBoundPsSrv; i++)
        {
            if (ReferenceEquals(_boundPsSrvs[i], resource))
            {
                context.PSSetShaderResource((uint)i, null);
                _boundPsSrvs[i] = null;
            }
        }
        for (int i = 0; i <= _maxBoundCsSrv; i++)
        {
            if (ReferenceEquals(_boundCsSrvs[i], resource))
            {
                context.CSSetShaderResource((uint)i, null);
                _boundCsSrvs[i] = null;
            }
        }
    }

    private void UnbindSrvsConflictingWithFramebuffer(ID3D11DeviceContext context, D3D11FramebufferResource? fb)
    {
        if (fb == null)
        {
            UnbindResourceIfBound(context, _device.CurrentRenderTargetTexture);
            return;
        }
        for (int i = 0; i < fb.ColorHandles.Length; i++)
        {
            if (_device.Textures.TryGetValue(fb.ColorHandles[i], out D3D11TextureResource? tex))
                UnbindResourceIfBound(context, tex.Resource);
        }
        if (fb.DepthHandle != 0 && _device.Textures.TryGetValue(fb.DepthHandle, out D3D11TextureResource? depthTex))
            UnbindResourceIfBound(context, depthTex.Resource);
    }

    private void ClearComputeUavs(ID3D11DeviceContext context)
    {
        if (_maxBoundCsUav < 0)
            return;
        uint count = (uint)(_maxBoundCsUav + 1);
        context.CSSetUnorderedAccessViews(0, count, _nullUavs);
        _maxBoundCsUav = -1;
    }

    private void BindCurrentRenderTargets(ID3D11DeviceContext context)
    {
        D3D11FramebufferResource? fb = GetPendingFramebuffer();
        if (fb == null)
        {
            if (!_boundBackbuffer)
            {
                UnbindSrvsConflictingWithFramebuffer(context, null);
                context.OMSetRenderTargets(_device.CurrentRtv, null);
                _boundBackbuffer = true;
                _boundFramebuffer = null;
            }
            return;
        }

        if (!ReferenceEquals(_boundFramebuffer, fb))
        {
            UnbindSrvsConflictingWithFramebuffer(context, fb);
            if (fb.Rtvs.Length == 0)
                context.OMSetRenderTargets((ID3D11RenderTargetView?)null, fb.Dsv);
            else if (fb.Rtvs.Length == 1)
                context.OMSetRenderTargets(fb.Rtvs[0], fb.Dsv);
            else
                context.OMSetRenderTargets((uint)fb.Rtvs.Length, fb.Rtvs, fb.Dsv);
            _boundFramebuffer = fb;
            _boundBackbuffer = false;
        }
    }

    private void DoClear(
        ID3D11DeviceContext context,
        ClearFlags flags,
        float r, float g, float b, float a,
        float depth,
        int stencil)
    {
        D3D11FramebufferResource? fb = GetPendingFramebuffer();
        if ((flags & ClearFlags.Color) != 0)
        {
            var color = new Color4(r, g, b, a);
            if (fb == null)
            {
                context.ClearRenderTargetView(_device.CurrentRtv, color);
            }
            else
            {
                for (int i = 0; i < fb.Rtvs.Length; i++)
                    context.ClearRenderTargetView(fb.Rtvs[i], color);
            }
        }

        if (fb != null && fb.Dsv != null && (flags & (ClearFlags.Depth | ClearFlags.Stencil)) != 0)
        {
            DepthStencilClearFlags dsFlags = DepthStencilClearFlags.None;
            if ((flags & ClearFlags.Depth) != 0)
                dsFlags |= DepthStencilClearFlags.Depth;
            if ((flags & ClearFlags.Stencil) != 0 && D3D11Formats.HasStencil(fb.DepthFormat))
                dsFlags |= DepthStencilClearFlags.Stencil;
            if (dsFlags != DepthStencilClearFlags.None)
                context.ClearDepthStencilView(fb.Dsv, dsFlags, depth, checked((byte)stencil));
        }
    }

    private void DoBlit(
        ID3D11DeviceContext context,
        int srcX, int srcY, int srcX1, int srcY1,
        int dstX, int dstY, int dstX1, int dstY1,
        ClearFlags mask,
        BlitFilter filter)
    {
        if (mask == 0)
            return;

        UnbindRenderTargets(context);

        if (_pendingReadTarget == null)
        {
            if (mask != ClearFlags.Color)
                throw new NotSupportedException("D3D11 default framebuffer blits support color-only masks.");
            D3D11FramebufferResource dstFb = GetFramebuffer(_pendingRenderTarget, "draw");
            DoDefaultColorBlit(context, dstFb, srcX, srcY, srcX1, srcY1, dstX, dstY, dstX1, dstY1, filter);
            return;
        }

        D3D11FramebufferResource source = GetFramebuffer(_pendingReadTarget, "read");
        if (mask == ClearFlags.Depth)
        {
            D3D11FramebufferResource destination = GetFramebuffer(_pendingRenderTarget, "draw");
            DoDepthBlit(context, source, destination, srcX, srcY, srcX1, srcY1, dstX, dstY, dstX1, dstY1, filter);
            return;
        }
        if (mask != ClearFlags.Color)
            throw new NotSupportedException("D3D11 framebuffer blits currently support color-only or depth-only masks.");

        if (source.ColorHandles.Length == 0 || source.SubresourceOnly || source.ColorSubresource != 0)
            throw new NotSupportedException("D3D11 framebuffer blits require a mip-0 Texture2D color attachment on the source.");
        ValidateBlitRect(srcX, srcY, srcX1, srcY1, source.Width, source.Height, "source");

        if (!_device.Textures.TryGetValue(source.ColorHandle, out D3D11TextureResource? sourceTexture) ||
            sourceTexture.Resource == null || sourceTexture.Srv == null)
            throw new InvalidOperationException("D3D11 framebuffer blit source texture is not sample-ready.");
        if (sourceTexture.Type != TextureType.Texture2D)
            throw new NotSupportedException("D3D11 framebuffer blits currently support Texture2D resources only.");

        ID3D11RenderTargetView destRtv;
        uint destWidth;
        uint destHeight;
        if (_pendingRenderTarget == null)
        {
            destRtv = _device.CurrentRtv;
            destWidth = _device.CurrentRenderTargetWidth;
            destHeight = _device.CurrentRenderTargetHeight;
            UnbindResourceIfBound(context, _device.CurrentRenderTargetTexture);
        }
        else
        {
            D3D11FramebufferResource destination = GetFramebuffer(_pendingRenderTarget, "draw");
            if (destination.ColorHandles.Length != 1 || destination.SubresourceOnly || destination.ColorSubresource != 0)
                throw new NotSupportedException("D3D11 framebuffer blits require one mip-0 Texture2D color attachment on the destination.");
            if (source.ColorHandle == destination.ColorHandle)
                throw new InvalidOperationException("D3D11 framebuffer blit source and destination textures must differ.");
            destRtv = destination.Rtvs[0];
            destWidth = destination.Width;
            destHeight = destination.Height;
            UnbindSrvsConflictingWithFramebuffer(context, destination);
        }

        ValidateBlitRect(dstX, dstY, dstX1, dstY1, destWidth, destHeight, "destination");

        _device.BlitShader.Execute(
            context,
            sourceTexture.Srv,
            destRtv,
            dstX, dstY, dstX1, dstY1,
            srcX / (float)source.Width,
            srcY / (float)source.Height,
            srcX1 / (float)source.Width,
            srcY1 / (float)source.Height,
            filter == BlitFilter.Linear);

        FinishBlitRestore(context);
    }

    private void DoDefaultColorBlit(
        ID3D11DeviceContext context,
        D3D11FramebufferResource destination,
        int srcX, int srcY, int srcX1, int srcY1,
        int dstX, int dstY, int dstX1, int dstY1,
        BlitFilter filter)
    {
        if (destination.ColorHandles.Length != 1 || destination.SubresourceOnly || destination.ColorSubresource != 0)
            throw new NotSupportedException("D3D11 default framebuffer blits require one mip-0 Texture2D destination.");
        uint sourceWidth = _device.CurrentRenderTargetWidth;
        uint sourceHeight = _device.CurrentRenderTargetHeight;
        ValidateBlitRect(srcX, srcY, srcX1, srcY1, sourceWidth, sourceHeight, "source");
        ValidateBlitRect(dstX, dstY, dstX1, dstY1, destination.Width, destination.Height, "destination");

        UnbindSrvsConflictingWithFramebuffer(context, destination);
        ID3D11ShaderResourceView sourceSrv = _device.GetCurrentRenderTargetSrvForRead(context);
        _device.BlitShader.Execute(
            context,
            sourceSrv,
            destination.Rtvs[0],
            dstX, dstY, dstX1, dstY1,
            srcX / (float)sourceWidth,
            srcY / (float)sourceHeight,
            srcX1 / (float)sourceWidth,
            srcY1 / (float)sourceHeight,
            filter == BlitFilter.Linear);

        FinishBlitRestore(context);
    }

    private void FinishBlitRestore(ID3D11DeviceContext context)
    {
        context.OMSetRenderTargets((ID3D11RenderTargetView?)null, null);
        _boundFramebuffer = null;
        _boundBackbuffer = false;
        _boundPsSrvs[0] = null;
        _lastVs = null;
        _lastPs = null;
        _lastInputLayout = null;
        _lastRasterizer = null;
        _lastDepthStencil = null;
        _lastBlend = null;
        _lastTopology = (PrimitiveTopology)(-1);
        RestoreViewportAndScissor(context);
    }

    private void DoDepthBlit(
        ID3D11DeviceContext context,
        D3D11FramebufferResource source,
        D3D11FramebufferResource destination,
        int srcX, int srcY, int srcX1, int srcY1,
        int dstX, int dstY, int dstX1, int dstY1,
        BlitFilter filter)
    {
        if (filter != BlitFilter.Nearest)
            throw new NotSupportedException("D3D11 depth framebuffer blits require nearest filtering.");
        if (source.DepthHandle == 0 || destination.DepthHandle == 0)
            throw new InvalidOperationException("D3D11 depth framebuffer blits require depth attachments on both framebuffers.");
        if (source.DepthFormat != destination.DepthFormat)
            throw new NotSupportedException("D3D11 depth framebuffer blits require matching depth formats.");
        if (source.Width != destination.Width || source.Height != destination.Height ||
            srcX != 0 || srcY != 0 || dstX != 0 || dstY != 0 ||
            srcX1 != checked((int)source.Width) || srcY1 != checked((int)source.Height) ||
            dstX1 != checked((int)destination.Width) || dstY1 != checked((int)destination.Height))
        {
            throw new NotSupportedException("D3D11 depth framebuffer blits currently require equal extents and full-frame rectangles.");
        }
        if (source.DepthHandle == destination.DepthHandle)
            throw new InvalidOperationException("D3D11 depth framebuffer blit source and destination textures must differ.");
        if (!_device.Textures.TryGetValue(source.DepthHandle, out D3D11TextureResource? srcTex) || srcTex.Resource == null)
            throw new InvalidOperationException("D3D11 depth framebuffer blit source texture is not available.");
        if (!_device.Textures.TryGetValue(destination.DepthHandle, out D3D11TextureResource? dstTex) || dstTex.Resource == null)
            throw new InvalidOperationException("D3D11 depth framebuffer blit destination texture is not available.");

        UnbindResourceIfBound(context, dstTex.Resource);
        context.CopySubresourceRegion(dstTex.Resource, 0, 0, 0, 0, srcTex.Resource, 0);
    }

    private void DoResolveTexture(ID3D11DeviceContext context, GraphicsTexture? source, GraphicsTexture? destination)
    {
        if (source == null || destination == null)
            throw new InvalidOperationException("D3D11 ResolveTexture requires both a source and a destination texture.");
        if (source.Handle == 0 || !_device.Textures.TryGetValue(source.Handle, out D3D11TextureResource? src) || src.Resource == null)
            throw new InvalidOperationException("D3D11 ResolveTexture source is not available.");
        if (destination.Handle == 0 || !_device.Textures.TryGetValue(destination.Handle, out D3D11TextureResource? dst) || dst.Resource == null)
            throw new InvalidOperationException("D3D11 ResolveTexture destination is not available.");
        if (!src.IsMultisampled)
            throw new InvalidOperationException("D3D11 ResolveTexture source must be a multisample texture.");
        if (dst.IsMultisampled)
            throw new InvalidOperationException("D3D11 ResolveTexture destination must be single-sample.");
        if (src.Width != dst.Width || src.Height != dst.Height)
            throw new InvalidOperationException("D3D11 ResolveTexture requires matching source and destination extents.");
        if (src.Format != dst.Format)
            throw new InvalidOperationException("D3D11 ResolveTexture requires matching source and destination formats.");

        UnbindRenderTargets(context);
        UnbindResourceIfBound(context, dst.Resource);
        context.ResolveSubresource(dst.Resource, 0, src.Resource, 0, src.Format);
    }

    private D3D11FramebufferResource GetFramebuffer(GraphicsFrameBuffer? framebuffer, string role)
    {
        if (framebuffer == null || framebuffer.Handle == 0 ||
            !_device.Framebuffers.TryGetValue(framebuffer.Handle, out D3D11FramebufferResource? resource))
            throw new NotSupportedException($"D3D11 framebuffer blits require a custom {role} framebuffer.");
        return resource;
    }

    private D3D11FramebufferResource? GetPendingFramebuffer()
    {
        if (_pendingRenderTarget == null)
            return null;
        if (_pendingRenderTarget.Handle == 0 ||
            !_device.Framebuffers.TryGetValue(_pendingRenderTarget.Handle, out D3D11FramebufferResource? fb))
            throw new InvalidOperationException("D3D11 custom framebuffer is not available.");
        return fb;
    }

    private static void ValidateBlitRect(int x0, int y0, int x1, int y1, uint width, uint height, string role)
    {
        if (x0 < 0 || y0 < 0 || x1 < 0 || y1 < 0 ||
            x0 > width || x1 > width || y0 > height || y1 > height ||
            x0 >= x1 || y0 >= y1)
            throw new ArgumentOutOfRangeException(role, $"D3D11 {role} blit rectangle must be non-empty and within the framebuffer extent.");
    }

    private void ApplyCurrentScissor(ID3D11DeviceContext context)
    {
        RectI r = _scissorEnabled ? _scissorRect : _viewportRect;
        context.RSSetScissorRect(new RawRect(r.X, r.Y, r.X + r.Width, r.Y + r.Height));
    }

    private void RestoreViewportAndScissor(ID3D11DeviceContext context)
    {
        if (_viewportRect.Width > 0 && _viewportRect.Height > 0)
            context.RSSetViewport(_viewportRect.X, _viewportRect.Y, _viewportRect.Width, _viewportRect.Height, 0f, 1f);
        ApplyCurrentScissor(context);
    }

    // ─────────────────────── Buffers ───────────────────────

    private void CreateBuffer(GraphicsBuffer buf, bool dynamic, ReadOnlySpan<byte> data)
    {
        uint handle = _device.AllocateHandle();
        uint requestedSize = data.Length > 0 ? (uint)data.Length : Math.Max(1u, buf.SizeInBytes);
        uint gpuSize = requestedSize;
        uint stride = 0;
        BindFlags bindFlags;
        ResourceOptionFlags miscFlags = ResourceOptionFlags.None;

        switch (buf.OriginalType)
        {
            case BufferType.VertexBuffer:
                bindFlags = BindFlags.VertexBuffer;
                gpuSize = Math.Max(4u, requestedSize);
                break;
            case BufferType.ElementsBuffer:
                bindFlags = BindFlags.IndexBuffer;
                gpuSize = Math.Max(4u, requestedSize);
                break;
            case BufferType.UniformBuffer:
                bindFlags = BindFlags.ConstantBuffer;
                gpuSize = Math.Max(16u, (requestedSize + 15u) & ~15u);
                break;
            case BufferType.StructuredBuffer:
            case BufferType.IndirectBuffer:
                bindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess;
                miscFlags = ResourceOptionFlags.BufferStructured;
                stride = buf.ElementStride > 0 ? buf.ElementStride : 4u;
                gpuSize = Math.Max(stride, ((requestedSize + stride - 1u) / stride) * stride);
                break;
            default:
                bindFlags = BindFlags.VertexBuffer;
                gpuSize = Math.Max(4u, requestedSize);
                break;
        }

        byte[]? cpuShadow = null;
        if (buf.OriginalType == BufferType.UniformBuffer)
        {
            cpuShadow = new byte[gpuSize];
            if (data.Length > 0)
                data.CopyTo(cpuShadow);
        }

        var desc = new BufferDescription
        {
            ByteWidth = gpuSize,
            Usage = ResourceUsage.Default,
            BindFlags = bindFlags,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = miscFlags,
            StructureByteStride = stride,
        };

        ID3D11Buffer buffer;
        if (data.Length > 0 && gpuSize == (uint)data.Length)
        {
            fixed (byte* ptr = data)
                buffer = _device.Device.CreateBuffer(desc, new SubresourceData((nint)ptr));
        }
        else if (cpuShadow != null)
        {
            fixed (byte* ptr = cpuShadow)
                buffer = _device.Device.CreateBuffer(desc, new SubresourceData((nint)ptr));
        }
        else if (data.Length > 0)
        {
            byte[] padded = new byte[gpuSize];
            data.CopyTo(padded);
            fixed (byte* ptr = padded)
                buffer = _device.Device.CreateBuffer(desc, new SubresourceData((nint)ptr));
        }
        else
        {
            buffer = _device.Device.CreateBuffer(desc);
        }

        buf.Handle = handle;
        buf.SizeInBytes = gpuSize;
        var res = new D3D11BufferResource
        {
            Buffer = buffer,
            Type = buf.OriginalType,
            Size = gpuSize,
            Dynamic = dynamic,
            StructureByteStride = stride,
            CpuShadow = cpuShadow,
        };
        if (buf.OriginalType is BufferType.StructuredBuffer or BufferType.IndirectBuffer)
            res.MarkShadowsDirty();
        _device.Buffers[handle] = res;
    }

    private void UpdateBuffer(ID3D11DeviceContext context, GraphicsBuffer? buf, uint dstOffset, ReadOnlySpan<byte> blob)
    {
        if (buf == null || buf.Handle == 0 ||
            !_device.Buffers.TryGetValue(buf.Handle, out D3D11BufferResource? res) ||
            res.Buffer == null)
        {
            return;
        }
        if (blob.Length == 0)
            return;

        if ((ulong)dstOffset + (ulong)blob.Length > res.Size)
        {
            if (dstOffset != 0)
                throw new ArgumentOutOfRangeException(nameof(dstOffset), "D3D11 partial buffer update exceeds the destination size.");
            ReplaceBufferStorage(context, buf, res, blob);
            return;
        }

        if (res.Type == BufferType.UniformBuffer)
        {
            if (res.CpuShadow == null || res.CpuShadow.Length < res.Size)
                res.CpuShadow = new byte[res.Size];
            blob.CopyTo(res.CpuShadow.AsSpan(checked((int)dstOffset)));
            fixed (byte* ptr = res.CpuShadow)
                context.UpdateSubresource(res.Buffer, 0, null, (nint)ptr, 0, 0);
            return;
        }

        fixed (byte* ptr = blob)
        {
            if (dstOffset == 0 && (uint)blob.Length == res.Size)
            {
                context.UpdateSubresource(res.Buffer, 0, null, (nint)ptr, 0, 0);
            }
            else
            {
                var box = new Box(checked((int)dstOffset), 0, 0, checked((int)(dstOffset + (uint)blob.Length)), 1, 1);
                context.UpdateSubresource(res.Buffer, 0, box, (nint)ptr, 0, 0);
            }
        }

        if (res.Type is BufferType.StructuredBuffer or BufferType.IndirectBuffer)
            res.MarkShadowsDirty();
    }

    private void ReplaceBufferStorage(
        ID3D11DeviceContext context,
        GraphicsBuffer buf,
        D3D11BufferResource res,
        ReadOnlySpan<byte> data)
    {
        uint doubled = res.Size >= uint.MaxValue / 2 ? uint.MaxValue : res.Size * 2u;
        uint newSize = Math.Max((uint)data.Length, doubled);
        uint stride = res.StructureByteStride;
        BindFlags bindFlags;
        ResourceOptionFlags miscFlags = ResourceOptionFlags.None;

        switch (res.Type)
        {
            case BufferType.VertexBuffer:
                bindFlags = BindFlags.VertexBuffer;
                break;
            case BufferType.ElementsBuffer:
                bindFlags = BindFlags.IndexBuffer;
                break;
            case BufferType.UniformBuffer:
                bindFlags = BindFlags.ConstantBuffer;
                newSize = (newSize + 15u) & ~15u;
                break;
            case BufferType.StructuredBuffer:
            case BufferType.IndirectBuffer:
                bindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess;
                miscFlags = ResourceOptionFlags.BufferStructured;
                if (stride == 0) stride = 4u;
                newSize = ((newSize + stride - 1u) / stride) * stride;
                break;
            default:
                bindFlags = BindFlags.VertexBuffer;
                break;
        }

        var desc = new BufferDescription
        {
            ByteWidth = newSize,
            Usage = ResourceUsage.Default,
            BindFlags = bindFlags,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = miscFlags,
            StructureByteStride = stride,
        };

        ID3D11Buffer replacement = _device.Device.CreateBuffer(desc);
        if (res.Type == BufferType.UniformBuffer)
        {
            res.CpuShadow = new byte[newSize];
            data.CopyTo(res.CpuShadow);
            fixed (byte* ptr = res.CpuShadow)
                context.UpdateSubresource(replacement, 0, null, (nint)ptr, 0, 0);
        }
        else if (data.Length > 0)
        {
            fixed (byte* ptr = data)
            {
                if ((uint)data.Length == newSize)
                    context.UpdateSubresource(replacement, 0, null, (nint)ptr, 0, 0);
                else
                    context.UpdateSubresource(replacement, 0, new Box(0, 0, 0, data.Length, 1, 1), (nint)ptr, 0, 0);
            }
        }

        UnbindResourceIfBound(context, res.Buffer);
        res.DisposeViews();
        res.DisposeShadows();
        res.Buffer?.Dispose();
        res.Buffer = replacement;
        res.Size = newSize;
        buf.SizeInBytes = newSize;
        if (res.Type is BufferType.StructuredBuffer or BufferType.IndirectBuffer)
            res.MarkShadowsDirty();
        InvalidateTrackedInputAssembly();
    }

    private void DisposeBuffer(GraphicsBuffer buf)
    {
        if (buf.Handle == 0)
            return;
        if (_device.Buffers.Remove(buf.Handle, out D3D11BufferResource? res))
            res.Dispose();
        buf.Handle = 0;
        InvalidateTrackedInputAssembly();
    }

    private void EnsureStructuredStride(ID3D11DeviceContext context, D3D11BufferResource res, uint requiredStride)
    {
        if (requiredStride == 0)
            requiredStride = res.StructureByteStride > 0 ? res.StructureByteStride : 4u;
        if (res.Buffer == null)
            throw new InvalidOperationException("D3D11 structured buffer has no backing storage.");

        if (res.StructureByteStride == requiredStride)
            return;

        // Migrate storage to the shader's reflected element stride using GPU CopyResource so
        // previously uploaded or compute-written bytes are preserved without CPU roundtrip.
        uint newSize = Math.Max(requiredStride, ((res.Size + requiredStride - 1u) / requiredStride) * requiredStride);
        var desc = new BufferDescription
        {
            ByteWidth = newSize,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = requiredStride,
        };
        ID3D11Buffer migrated = _device.Device.CreateBuffer(desc);
        if (newSize == res.Size)
            context.CopyResource(migrated, res.Buffer);
        else
            context.CopySubresourceRegion(migrated, 0, 0, 0, 0, res.Buffer, 0, new Box(0, 0, 0, checked((int)Math.Min(res.Size, newSize)), 1, 1));

        UnbindResourceIfBound(context, res.Buffer);
        res.DisposeViews();
        res.DisposeShadows();
        res.Buffer.Dispose();
        res.Buffer = migrated;
        res.Size = newSize;
        res.StructureByteStride = requiredStride;
        res.MarkShadowsDirty();
    }

    private ID3D11ShaderResourceView EnsureStructuredSrv(ID3D11DeviceContext context, D3D11BufferResource res, uint requiredStride)
    {
        EnsureStructuredStride(context, res, requiredStride);
        if (res.StructuredSrv == null)
        {
            uint numElements = Math.Max(1u, res.Size / res.StructureByteStride);
            res.StructuredSrv = _device.Device.CreateShaderResourceView(res.Buffer!, new ShaderResourceViewDescription
            {
                Format = Format.Unknown,
                ViewDimension = ShaderResourceViewDimension.Buffer,
                Buffer = new BufferShaderResourceView
                {
                    FirstElement = 0,
                    NumElements = numElements,
                },
            });
        }
        return res.StructuredSrv;
    }

    private ID3D11UnorderedAccessView EnsureStructuredUav(ID3D11DeviceContext context, D3D11BufferResource res, uint requiredStride)
    {
        EnsureStructuredStride(context, res, requiredStride);
        if (res.StructuredUav == null)
        {
            uint numElements = Math.Max(1u, res.Size / res.StructureByteStride);
            res.StructuredUav = _device.Device.CreateUnorderedAccessView(res.Buffer!, new UnorderedAccessViewDescription
            {
                Format = Format.Unknown,
                ViewDimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new BufferUnorderedAccessView
                {
                    FirstElement = 0,
                    NumElements = numElements,
                    Flags = BufferUnorderedAccessViewFlags.None,
                },
            });
        }
        return res.StructuredUav;
    }

    private ID3D11Buffer GetIndirectArgsBuffer(ID3D11DeviceContext context, D3D11BufferResource res)
    {
        if (res.IndirectShadowBuffer == null)
        {
            res.IndirectShadowBuffer = _device.Device.CreateBuffer(new BufferDescription
            {
                ByteWidth = res.Size,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.DrawIndirectArguments,
            });
            res.IndirectShadowDirty = true;
        }
        if (res.IndirectShadowDirty)
        {
            context.CopyResource(res.IndirectShadowBuffer, res.Buffer!);
            res.IndirectShadowDirty = false;
        }
        return res.IndirectShadowBuffer;
    }

    private ID3D11Buffer GetBindableIndexBuffer(ID3D11DeviceContext context, D3D11BufferResource res)
    {
        if (res.Type == BufferType.ElementsBuffer)
            return res.Buffer!;
        if (res.IndexShadowBuffer == null)
        {
            res.IndexShadowBuffer = _device.Device.CreateBuffer(new BufferDescription
            {
                ByteWidth = res.Size,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.IndexBuffer,
                CPUAccessFlags = CpuAccessFlags.None,
            });
            res.IndexShadowDirty = true;
        }
        if (res.IndexShadowDirty)
        {
            context.CopyResource(res.IndexShadowBuffer, res.Buffer!);
            res.IndexShadowDirty = false;
        }
        return res.IndexShadowBuffer;
    }

    private ID3D11Buffer GetBindableVertexBuffer(ID3D11DeviceContext context, D3D11BufferResource res)
    {
        if (res.Type == BufferType.VertexBuffer)
            return res.Buffer!;
        if (res.VertexShadowBuffer == null)
        {
            res.VertexShadowBuffer = _device.Device.CreateBuffer(new BufferDescription
            {
                ByteWidth = res.Size,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.VertexBuffer,
                CPUAccessFlags = CpuAccessFlags.None,
            });
            res.VertexShadowDirty = true;
        }
        if (res.VertexShadowDirty)
        {
            context.CopyResource(res.VertexShadowBuffer, res.Buffer!);
            res.VertexShadowDirty = false;
        }
        return res.VertexShadowBuffer;
    }

    // ─────────────────────── Textures & Framebuffers ───────────────────────

    private void AllocateTexture2D(ID3D11DeviceContext context, GraphicsTexture tex, int mip, uint width, uint height, ReadOnlySpan<byte> data)
    {
        if (tex.Handle == 0 || !_device.Textures.TryGetValue(tex.Handle, out D3D11TextureResource? res))
            return;
        if (mip != 0)
            return;

        UnbindResourceIfBound(context, res.Resource);
        res.DisposeStorage();

        Format viewFormat = D3D11Formats.ToDxgiFormat(tex.ImageFormat);
        Format resourceFormat = D3D11Formats.ToDxgiResourceFormat(tex.ImageFormat);
        bool isDepth = D3D11Formats.IsDepth(tex.ImageFormat);
        uint sampleCount = tex.SampleCount < 1 ? 1u : tex.SampleCount;

        bool enableUav = tex.EnableRandomWrite && !isDepth && sampleCount == 1;
        BindFlags bindFlags;
        if (isDepth)
            bindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource;
        else
            bindFlags = _device.SupportsRenderTarget(viewFormat)
                ? (BindFlags.RenderTarget | BindFlags.ShaderResource)
                : BindFlags.ShaderResource;
        if (enableUav)
            bindFlags |= BindFlags.UnorderedAccess;

        var desc = new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = resourceFormat,
            SampleDescription = new SampleDescription(sampleCount, 0),
            Usage = ResourceUsage.Default,
            BindFlags = bindFlags,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };

        ID3D11Texture2D texture;
        if (sampleCount > 1)
        {
            if (data.Length > 0)
                throw new NotSupportedException("D3D11 multisample textures cannot be uploaded to; resolve into a single-sample texture instead.");
            texture = _device.Device.CreateTexture2D(desc);
        }
        else if (data.Length > 0 && !isDepth)
        {
            uint rowPitch = checked(width * (uint)D3D11Formats.BytesPerPixel(tex.ImageFormat));
            fixed (byte* ptr = data)
                texture = _device.Device.CreateTexture2D(desc, [new SubresourceData((nint)ptr, rowPitch, 0)]);
        }
        else
        {
            texture = _device.Device.CreateTexture2D(desc);
        }

        res.Resource = texture;
        res.Width = width;
        res.Height = height;
        res.Depth = 1;
        res.MipLevels = 1;
        res.AvailableMipLevels = 1;
        res.Format = viewFormat;
        res.ResourceFormat = resourceFormat;
        res.SampleCount = sampleCount;

        Format srvFormat = isDepth ? D3D11Formats.ToDxgiShaderResourceFormat(tex.ImageFormat) : viewFormat;
        var srvDesc = sampleCount > 1
            ? new ShaderResourceViewDescription
            {
                Format = srvFormat,
                ViewDimension = ShaderResourceViewDimension.Texture2DMultisampled,
            }
            : new ShaderResourceViewDescription
            {
                Format = srvFormat,
                ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = 1,
                },
            };
        res.Srv = _device.Device.CreateShaderResourceView(texture, srvDesc);
        res.EnableRandomWrite = enableUav;
        if (enableUav)
        {
            var uavDesc = new UnorderedAccessViewDescription
            {
                Format = viewFormat,
                ViewDimension = UnorderedAccessViewDimension.Texture2D,
                Texture2D = new Texture2DUnorderedAccessView { MipSlice = 0 },
            };
            res.Uav = _device.Device.CreateUnorderedAccessView(texture, uavDesc);
        }
    }

    private void UpdateTexture2D(
        ID3D11DeviceContext context,
        GraphicsTexture texture,
        int mip, int x, int y, uint width, uint height,
        ReadOnlySpan<byte> data)
    {
        if (texture.Handle == 0 ||
            !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? resource) ||
            resource.Resource == null)
        {
            return;
        }
        if (texture.Type != TextureType.Texture2D)
            throw new NotSupportedException("D3D11 UpdateTexture requires a 2D texture.");
        if (D3D11Formats.IsDepth(resource.EngineFormat))
            throw new NotSupportedException("D3D11 depth texture updates are not supported.");
        if (mip < 0 || (uint)mip >= resource.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(mip));
        if (x < 0 || y < 0)
            throw new ArgumentOutOfRangeException(x < 0 ? nameof(x) : nameof(y));
        if (width == 0 || height == 0)
            return;

        uint mipWidth = Math.Max(1u, resource.Width >> mip);
        uint mipHeight = Math.Max(1u, resource.Height >> mip);
        if ((ulong)(uint)x + width > mipWidth || (ulong)(uint)y + height > mipHeight)
            throw new ArgumentOutOfRangeException(nameof(width), "D3D11 texture update exceeds the destination mip extent.");

        uint rowSize = checked(width * (uint)D3D11Formats.BytesPerPixel(resource.EngineFormat));
        int expectedSize = checked((int)(rowSize * height));
        if (data.Length != expectedSize)
            throw new ArgumentException($"D3D11 texture update expected {expectedSize} bytes, got {data.Length}.", nameof(data));

        var box = new Box(x, y, 0, checked(x + (int)width), checked(y + (int)height), 1);
        fixed (byte* ptr = data)
            context.UpdateSubresource(resource.Resource, checked((uint)mip), box, (nint)ptr, rowSize, 0);
    }

    private void AllocateTexture3D(
        ID3D11DeviceContext context,
        GraphicsTexture tex,
        int mip, uint width, uint height, uint depth,
        ReadOnlySpan<byte> data)
    {
        if (tex.Handle == 0 || !_device.Textures.TryGetValue(tex.Handle, out D3D11TextureResource? res))
            return;
        if (mip != 0)
            return;
        if (tex.Type != TextureType.Texture3D && tex.Type != TextureType.Texture2DArray)
            throw new InvalidOperationException("D3D11 AllocateTexture3D requires a Texture3D or Texture2DArray resource.");
        if (D3D11Formats.IsDepth(tex.ImageFormat))
            throw new NotSupportedException("D3D11 depth volume or array textures are not supported.");

        UnbindResourceIfBound(context, res.Resource);
        res.DisposeStorage();

        Format format = D3D11Formats.ToDxgiFormat(tex.ImageFormat);
        int bpp = D3D11Formats.BytesPerPixel(tex.ImageFormat);
        uint rowPitch = checked(width * (uint)bpp);
        uint slicePitch = checked(rowPitch * height);
        bool isArray = tex.Type == TextureType.Texture2DArray;

        if (isArray)
        {
            BindFlags bindFlags = _device.SupportsRenderTarget(format)
                ? (BindFlags.ShaderResource | BindFlags.RenderTarget)
                : BindFlags.ShaderResource;
            var desc = new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = depth,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = bindFlags,
            };
            ID3D11Texture2D texArr = _device.Device.CreateTexture2D(desc);
            if (data.Length > 0)
            {
                fixed (byte* ptr = data)
                {
                    for (uint z = 0; z < depth; z++)
                        context.UpdateSubresource(texArr, z, null, (nint)(ptr + (nuint)z * slicePitch), rowPitch, 0);
                }
            }
            res.Resource = texArr;
            res.Srv = _device.Device.CreateShaderResourceView(texArr, new ShaderResourceViewDescription
            {
                Format = format,
                ViewDimension = ShaderResourceViewDimension.Texture2DArray,
                Texture2DArray = new Texture2DArrayShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = 1,
                    FirstArraySlice = 0,
                    ArraySize = depth,
                },
            });
        }
        else
        {
            var desc = new Texture3DDescription
            {
                Width = width,
                Height = height,
                Depth = depth,
                MipLevels = 1,
                Format = format,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            };
            ID3D11Texture3D tex3d;
            if (data.Length > 0)
            {
                fixed (byte* ptr = data)
                    tex3d = _device.Device.CreateTexture3D(desc, [new SubresourceData((nint)ptr, rowPitch, slicePitch)]);
            }
            else
            {
                tex3d = _device.Device.CreateTexture3D(desc);
            }
            res.Resource = tex3d;
            res.Srv = _device.Device.CreateShaderResourceView(tex3d, new ShaderResourceViewDescription
            {
                Format = format,
                ViewDimension = ShaderResourceViewDimension.Texture3D,
                Texture3D = new Texture3DShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = 1,
                },
            });
        }

        res.Width = width;
        res.Height = height;
        res.Depth = depth;
        res.MipLevels = 1;
        res.AvailableMipLevels = 1;
        res.Format = format;
        res.ResourceFormat = format;
        res.SampleCount = 1;
    }

    private void UpdateTexture3D(
        ID3D11DeviceContext context,
        GraphicsTexture tex,
        int mip, int x, int y, int z, uint width, uint height, uint depth,
        ReadOnlySpan<byte> data)
    {
        if (tex.Handle == 0 || data.Length == 0 ||
            !_device.Textures.TryGetValue(tex.Handle, out D3D11TextureResource? res) ||
            res.Resource == null)
        {
            return;
        }

        int bpp = D3D11Formats.BytesPerPixel(tex.ImageFormat);
        uint rowPitch = checked(width * (uint)bpp);
        uint slicePitch = checked(rowPitch * height);

        fixed (byte* ptr = data)
        {
            if (tex.Type == TextureType.Texture2DArray)
            {
                var box = new Box(x, y, 0, checked(x + (int)width), checked(y + (int)height), 1);
                for (uint s = 0; s < depth; s++)
                {
                    uint sub = checked((uint)mip + ((uint)z + s) * res.MipLevels);
                    context.UpdateSubresource(res.Resource, sub, box, (nint)(ptr + (nuint)s * slicePitch), rowPitch, 0);
                }
            }
            else if (tex.Type == TextureType.Texture3D)
            {
                var box = new Box(x, y, z, checked(x + (int)width), checked(y + (int)height), checked(z + (int)depth));
                context.UpdateSubresource(res.Resource, checked((uint)mip), box, (nint)ptr, rowPitch, slicePitch);
            }
            else
            {
                throw new InvalidOperationException("D3D11 UpdateTexture3D requires a Texture3D or Texture2DArray resource.");
            }
        }
    }

    private void AllocateTextureCubeFace(
        ID3D11DeviceContext context,
        GraphicsTexture tex,
        int face, int mip, uint size,
        ReadOnlySpan<byte> data)
    {
        if (tex.Handle == 0 || !_device.Textures.TryGetValue(tex.Handle, out D3D11TextureResource? res))
            return;
        if ((uint)face >= 6)
            throw new ArgumentOutOfRangeException(nameof(face), face, "D3D11 cubemap face must be 0 through 5.");
        if (mip < 0)
            throw new ArgumentOutOfRangeException(nameof(mip));
        if (tex.Type != TextureType.TextureCubeMap)
            throw new InvalidOperationException("D3D11 AllocateTextureCubeFace requires a cubemap resource.");
        if (D3D11Formats.IsDepth(tex.ImageFormat))
            throw new NotSupportedException("D3D11 depth cubemaps are not supported.");
        if (res.Resource == null && mip != 0)
            throw new InvalidOperationException("D3D11 cubemap mip 0 must be allocated before higher mip levels.");

        if (res.Resource == null || (mip == 0 && (res.Width != size || res.Height != size)))
        {
            UnbindResourceIfBound(context, res.Resource);
            res.DisposeStorage();
            Format format = D3D11Formats.ToDxgiFormat(tex.ImageFormat);
            uint mipLevels = CalculateMipLevels(size);
            bool autoMips = _device.SupportsAutoMipGen(format);
            var desc = new Texture2DDescription
            {
                Width = size,
                Height = size,
                MipLevels = mipLevels,
                ArraySize = 6,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.TextureCube | (autoMips ? ResourceOptionFlags.GenerateMips : ResourceOptionFlags.None),
            };
            ID3D11Texture2D cube = _device.Device.CreateTexture2D(desc);
            res.Resource = cube;
            res.Width = size;
            res.Height = size;
            res.Depth = 1;
            res.MipLevels = mipLevels;
            res.Format = format;
            res.ResourceFormat = format;
            res.SupportsGenerateMips = autoMips;
            res.CubeInitializedFaces = 0;
            res.CubeInitializedFacesByMip = new byte[mipLevels];
            res.AvailableMipLevels = 0;
            res.Srv = _device.Device.CreateShaderResourceView(cube, new ShaderResourceViewDescription
            {
                Format = format,
                ViewDimension = ShaderResourceViewDimension.TextureCube,
                TextureCube = new TextureCubeShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = mipLevels,
                },
            });
        }

        if ((uint)mip >= res.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(mip), mip, "D3D11 cubemap mip exceeds the allocated mip chain.");
        uint expectedSize = Math.Max(1u, res.Width >> mip);
        if (size != expectedSize)
            throw new ArgumentException($"D3D11 cubemap mip {mip} expects size {expectedSize}, got {size}.", nameof(size));

        if (data.Length > 0)
        {
            uint sub = checked((uint)mip + (uint)face * res.MipLevels);
            uint rowPitch = checked(size * (uint)D3D11Formats.BytesPerPixel(tex.ImageFormat));
            fixed (byte* ptr = data)
                context.UpdateSubresource(res.Resource, sub, null, (nint)ptr, rowPitch, 0);
        }

        res.CubeInitializedFacesByMip[mip] |= checked((byte)(1 << face));
        res.CubeInitializedFaces = res.CubeInitializedFacesByMip[0];
        uint avail = 0;
        while (avail < res.MipLevels && res.CubeInitializedFacesByMip[avail] == 0b0011_1111)
            avail++;
        res.AvailableMipLevels = avail;
    }

    private void GenerateMipmaps(ID3D11DeviceContext context, GraphicsTexture texture)
    {
        if (texture.Handle == 0 ||
            !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? res) ||
            res.Resource == null)
        {
            return;
        }
        if (res.Type is not TextureType.Texture2D and not TextureType.TextureCubeMap and not TextureType.Texture2DArray)
            throw new NotSupportedException("D3D11 mip generation supports 2D textures, 2D texture arrays, and cubemaps.");
        bool isCube = res.Type == TextureType.TextureCubeMap;
        bool isArray = res.Type == TextureType.Texture2DArray;
        if (isCube && res.CubeInitializedFaces != 0b0011_1111)
            throw new InvalidOperationException("D3D11 cubemap mip generation requires all base-level faces.");

        if (!isCube && (res.MipLevels == 1 || !res.SupportsGenerateMips))
            RebuildTexture2DForMipGen(context, res);

        if (res.MipLevels <= 1 || res.Srv == null || !res.SupportsGenerateMips)
            return;

        UnbindRenderTargets(context);
        context.GenerateMips(res.Srv);
        if (isCube)
        {
            for (int m = 1; m < res.CubeInitializedFacesByMip.Length; m++)
                res.CubeInitializedFacesByMip[m] = 0b0011_1111;
        }
        res.AvailableMipLevels = res.MipLevels;
    }

    private void RebuildTexture2DForMipGen(ID3D11DeviceContext context, D3D11TextureResource res)
    {
        uint mipLevels = CalculateMipLevels(Math.Max(res.Width, res.Height));
        if (mipLevels <= 1 || !_device.SupportsAutoMipGen(res.Format))
            return;

        bool isArray = res.Type == TextureType.Texture2DArray;
        uint arraySize = isArray ? Math.Max(1u, res.Depth) : 1u;

        var desc = new Texture2DDescription
        {
            Width = res.Width,
            Height = res.Height,
            MipLevels = mipLevels,
            ArraySize = arraySize,
            Format = res.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        };

        ID3D11Texture2D replacement = _device.Device.CreateTexture2D(desc);
        for (uint slice = 0; slice < arraySize; slice++)
        {
            uint srcSub = slice * res.MipLevels;
            uint dstSub = slice * mipLevels;
            context.CopySubresourceRegion(replacement, dstSub, 0, 0, 0, res.Resource!, srcSub);
        }

        UnbindResourceIfBound(context, res.Resource);
        res.Srv?.Dispose();
        res.Resource?.Dispose();
        res.Resource = replacement;
        res.MipLevels = mipLevels;
        res.SupportsGenerateMips = true;
        res.Srv = _device.Device.CreateShaderResourceView(replacement, isArray
            ? new ShaderResourceViewDescription
            {
                Format = res.Format,
                ViewDimension = ShaderResourceViewDimension.Texture2DArray,
                Texture2DArray = new Texture2DArrayShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = mipLevels,
                    FirstArraySlice = 0,
                    ArraySize = arraySize,
                },
            }
            : new ShaderResourceViewDescription
            {
                Format = res.Format,
                ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView
                {
                    MostDetailedMip = 0,
                    MipLevels = mipLevels,
                },
            });
    }

    private static uint CalculateMipLevels(uint size)
    {
        if (size == 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        uint levels = 1;
        while (size > 1)
        {
            size >>= 1;
            levels++;
        }
        return levels;
    }

    private void SetTextureWrap(GraphicsTexture texture, byte axis, TextureWrap wrap)
    {
        if (texture.Handle == 0 || !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? res))
            return;
        switch (axis)
        {
            case 0: res.WrapS = wrap; break;
            case 1: res.WrapT = wrap; break;
            case 2: res.WrapR = wrap; break;
            default: throw new ArgumentOutOfRangeException(nameof(axis), axis, "D3D11 texture wrap axis must be 0, 1, or 2.");
        }
    }

    private void SetTextureFilters(GraphicsTexture texture, TextureMin min, TextureMag mag)
    {
        if (texture.Handle == 0 || !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? res))
            return;
        res.MinFilter = min;
        res.MagFilter = mag;
    }

    private void SetTextureSamplerParameters(GraphicsTexture texture, float mipBias, int anisoLevel)
    {
        if (texture.Handle == 0 || !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? res))
            return;
        res.MipBias = mipBias;
        res.AnisoLevel = anisoLevel < 1 ? 1u : (uint)anisoLevel;
    }

    private void CreateFramebuffer(GraphicsFrameBuffer framebuffer)
    {
        GraphicsFrameBuffer.Attachment[] attachments = framebuffer.Attachments;
        if (attachments.Length is < 1 or > 9)
            throw new NotSupportedException("D3D11 custom framebuffers support one through eight color attachments and one depth attachment.");
        int colorCount = 0;
        int depthCount = 0;
        for (int i = 0; i < attachments.Length; i++)
        {
            if (attachments[i].IsDepth) depthCount++;
            else colorCount++;
        }
        if (colorCount > 8 || depthCount > 1 || colorCount + depthCount == 0)
            throw new NotSupportedException("D3D11 custom framebuffers require one through eight color attachments, a depth attachment, or both.");

        var rtvs = new ID3D11RenderTargetView[colorCount];
        var colorFormats = new Format[colorCount];
        var colorHandles = new uint[colorCount];
        var colorSubresources = new uint[colorCount];
        var subresourceOnly = new bool[colorCount];
        ID3D11DepthStencilView? dsv = null;
        Format depthFormat = Format.Unknown;
        uint depthHandle = 0;
        int colorIndex = 0;

        try
        {
            for (int i = 0; i < attachments.Length; i++)
            {
                GraphicsFrameBuffer.Attachment attachment = attachments[i];
                GraphicsTexture texture = attachment.Texture;
                if (texture.Handle == 0 ||
                    !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? image) ||
                    image.Resource == null)
                {
                    throw new InvalidOperationException("D3D11 framebuffer attachment texture is not ready.");
                }
                if (attachment.MipLevel < 0 || (uint)attachment.MipLevel >= image.MipLevels)
                    throw new ArgumentOutOfRangeException(nameof(attachment.MipLevel));
                bool isDepth = attachment.IsDepth;
                if (isDepth != D3D11Formats.IsDepth(image.EngineFormat))
                    throw new ArgumentException("D3D11 framebuffer attachment depth flag must match the texture format.");
                if (isDepth && attachment.IsCubeFace)
                    throw new NotSupportedException("D3D11 depth cubemap framebuffer attachments are not supported.");

                uint arraySlice = 0;
                if (!isDepth && attachment.IsCubeFace)
                {
                    if (image.Type != TextureType.TextureCubeMap || (uint)attachment.CubeFace >= 6)
                        throw new ArgumentException("D3D11 cubemap framebuffer attachment requires a valid face 0 through 5.");
                    arraySlice = (uint)attachment.CubeFace;
                }
                else if (image.Type != TextureType.Texture2D)
                {
                    throw new NotSupportedException("D3D11 non-cubemap framebuffer attachments must be Texture2D resources.");
                }

                uint expectedW = Math.Max(1u, image.Width >> attachment.MipLevel);
                uint expectedH = Math.Max(1u, image.Height >> attachment.MipLevel);
                if (framebuffer.Width != expectedW || framebuffer.Height != expectedH)
                    throw new ArgumentException($"D3D11 framebuffer extent must match attachment mip extent {expectedW}x{expectedH}.");

                if (isDepth)
                {
                    var dsvDesc = image.IsMultisampled
                        ? new DepthStencilViewDescription
                        {
                            Format = image.Format,
                            ViewDimension = DepthStencilViewDimension.Texture2DMultisampled,
                        }
                        : new DepthStencilViewDescription
                        {
                            Format = image.Format,
                            ViewDimension = DepthStencilViewDimension.Texture2D,
                            Texture2D = new Texture2DDepthStencilView { MipSlice = (uint)attachment.MipLevel },
                        };
                    dsv = _device.Device.CreateDepthStencilView(image.Resource, dsvDesc);
                    depthFormat = image.Format;
                    depthHandle = texture.Handle;
                    continue;
                }

                var rtvDesc = new RenderTargetViewDescription
                {
                    Format = image.Format,
                    ViewDimension = attachment.IsCubeFace
                        ? RenderTargetViewDimension.Texture2DArray
                        : image.IsMultisampled
                            ? RenderTargetViewDimension.Texture2DMultisampled
                            : RenderTargetViewDimension.Texture2D,
                };
                if (attachment.IsCubeFace)
                {
                    rtvDesc.Texture2DArray = new Texture2DArrayRenderTargetView
                    {
                        MipSlice = (uint)attachment.MipLevel,
                        FirstArraySlice = arraySlice,
                        ArraySize = 1,
                    };
                }
                else if (!image.IsMultisampled)
                {
                    rtvDesc.Texture2D = new Texture2DRenderTargetView
                    {
                        MipSlice = (uint)attachment.MipLevel,
                    };
                }

                rtvs[colorIndex] = _device.Device.CreateRenderTargetView(image.Resource, rtvDesc);
                colorFormats[colorIndex] = image.Format;
                colorHandles[colorIndex] = texture.Handle;
                colorSubresources[colorIndex] = (uint)attachment.MipLevel + arraySlice * image.MipLevels;
                subresourceOnly[colorIndex] = attachment.IsCubeFace;
                colorIndex++;
            }
        }
        catch
        {
            for (int i = 0; i < rtvs.Length; i++) rtvs[i]?.Dispose();
            dsv?.Dispose();
            throw;
        }

        uint handle = _device.AllocateHandle();
        framebuffer.Handle = handle;
        _device.Framebuffers[handle] = new D3D11FramebufferResource
        {
            Width = framebuffer.Width,
            Height = framebuffer.Height,
            SampleCount = framebuffer.SampleCount < 1 ? 1u : framebuffer.SampleCount,
            Rtvs = rtvs,
            ColorFormats = colorFormats,
            ColorHandles = colorHandles,
            ColorSubresources = colorSubresources,
            SubresourceOnlyByAttachment = subresourceOnly,
            Dsv = dsv,
            DepthFormat = depthFormat,
            DepthHandle = depthHandle,
        };
    }

    private void DisposeFramebuffer(ID3D11DeviceContext context, GraphicsFrameBuffer framebuffer)
    {
        if (framebuffer.Handle == 0)
            return;
        if (ReferenceEquals(_pendingRenderTarget, framebuffer))
        {
            UnbindRenderTargets(context);
            _pendingRenderTarget = null;
        }
        if (_device.Framebuffers.Remove(framebuffer.Handle, out D3D11FramebufferResource? resource))
        {
            if (ReferenceEquals(_boundFramebuffer, resource))
                UnbindRenderTargets(context);
            resource.Dispose();
        }
        framebuffer.Handle = 0;
    }

    private void CreateVertexArray(GraphicsVertexArray vao)
    {
        uint handle = _device.AllocateHandle();
        vao.Handle = handle;
        uint[] vertexBuffers = new uint[vao.VertexBuffers.Length];
        for (int i = 0; i < vertexBuffers.Length; i++)
            vertexBuffers[i] = vao.VertexBuffers[i].Handle;
        _device.VertexArrays[handle] = new D3D11VertexArrayResource
        {
            VertexBuffer = vertexBuffers.Length > 0 ? vertexBuffers[0] : 0,
            VertexBuffers = vertexBuffers,
            IndexBuffer = vao.Indices?.Handle ?? 0,
            InstanceBuffer = vao.InstanceBuffer?.Handle ?? 0,
            Format = vao.Format,
            InstanceFormat = vao.InstanceFormat,
        };
    }

    private void DisposeVertexArray(GraphicsVertexArray vao)
    {
        if (vao.Handle == 0)
            return;
        if (_lastBoundVaoHandle == vao.Handle)
            InvalidateTrackedInputAssembly();
        _device.VertexArrays.Remove(vao.Handle);
        vao.Handle = 0;
    }

    // ─────────────────────── Draw & Compute Execution ───────────────────────

    private void DrawArrays(ID3D11DeviceContext context, GraphicsVertexArray? vao, Topology topology, int first, uint count)
    {
        if (_currentShader?.Bytecode?.Format != ShaderBytecodeFormat.Dxbc || vao == null || vao.Handle == 0)
        {
            WarnDrawNoShader();
            return;
        }
        if (!_device.VertexArrays.TryGetValue(vao.Handle, out D3D11VertexArrayResource? vertexArray) ||
            vertexArray.VertexBuffers.Length == 0)
        {
            WarnOnce(CommandOpcode.DrawArrays, "D3D11 DrawArrays skipped: vertex-array resources are incomplete.");
            return;
        }
        if (vertexArray.InstanceFormat != null)
            throw new NotSupportedException("D3D11 DrawArrays does not consume an instance stream; use an instanced draw opcode.");

        if (!PrepareGraphicsDraw(context, vao.Handle, vertexArray, topology, includeInstance: false, CommandOpcode.DrawArrays))
            return;
        context.Draw(count, checked((uint)first));
    }

    private void DrawIndexed(
        ID3D11DeviceContext context,
        GraphicsVertexArray? vao,
        Topology topology,
        uint indexCount,
        uint startIndex,
        int baseVertex,
        bool index32Bit)
    {
        if (_currentShader?.Bytecode?.Format != ShaderBytecodeFormat.Dxbc || vao == null || vao.Handle == 0)
        {
            WarnDrawNoShader();
            return;
        }
        if (!_device.VertexArrays.TryGetValue(vao.Handle, out D3D11VertexArrayResource? vertexArray) ||
            !_device.Buffers.TryGetValue(vertexArray.IndexBuffer, out D3D11BufferResource? indexBuffer) ||
            vertexArray.VertexBuffers.Length == 0 || indexBuffer.Buffer == null)
        {
            WarnOnce(CommandOpcode.DrawIndexed, "D3D11 DrawIndexed skipped: vertex-array resources are incomplete.");
            return;
        }
        if (vertexArray.InstanceFormat != null)
            throw new NotSupportedException("D3D11 DrawIndexed does not consume an instance stream; use DrawIndexedInstanced.");

        if (!PrepareGraphicsDraw(context, vao.Handle, vertexArray, topology, includeInstance: false, CommandOpcode.DrawIndexed))
            return;
        BindIndexBuffer(context, indexBuffer, index32Bit);
        context.DrawIndexed(indexCount, startIndex, baseVertex);
    }

    private void DrawIndexedInstanced(
        ID3D11DeviceContext context,
        GraphicsVertexArray? vao,
        Topology topology,
        uint indexCount,
        uint instanceCount,
        uint startIndex,
        int baseVertex,
        bool index32Bit,
        uint firstInstance)
    {
        if (_currentShader?.Bytecode?.Format != ShaderBytecodeFormat.Dxbc || vao == null || vao.Handle == 0)
        {
            WarnDrawNoShader();
            return;
        }
        if (!_device.VertexArrays.TryGetValue(vao.Handle, out D3D11VertexArrayResource? vertexArray) ||
            vertexArray.InstanceFormat == null ||
            !_device.Buffers.TryGetValue(vertexArray.IndexBuffer, out D3D11BufferResource? indexBuffer) ||
            vertexArray.VertexBuffers.Length == 0 || indexBuffer.Buffer == null)
        {
            WarnOnce(CommandOpcode.DrawIndexedInstanced, "D3D11 DrawIndexedInstanced skipped: vertex-array resources are incomplete.");
            return;
        }

        if (!PrepareGraphicsDraw(context, vao.Handle, vertexArray, topology, includeInstance: true, CommandOpcode.DrawIndexedInstanced))
            return;
        BindIndexBuffer(context, indexBuffer, index32Bit);
        context.DrawIndexedInstanced(indexCount, instanceCount, startIndex, baseVertex, firstInstance);
    }

    private void DrawIndexedIndirect(
        ID3D11DeviceContext context,
        GraphicsVertexArray? vao,
        Topology topology,
        GraphicsBuffer? args,
        uint offset,
        bool index32Bit)
    {
        if (_currentShader?.Bytecode?.Format != ShaderBytecodeFormat.Dxbc || vao == null || vao.Handle == 0)
        {
            WarnDrawNoShader();
            return;
        }
        if (!_device.VertexArrays.TryGetValue(vao.Handle, out D3D11VertexArrayResource? vertexArray) ||
            !_device.Buffers.TryGetValue(vertexArray.IndexBuffer, out D3D11BufferResource? indexBuffer) ||
            vertexArray.VertexBuffers.Length == 0 || indexBuffer.Buffer == null)
        {
            WarnOnce(CommandOpcode.DrawIndexedIndirect, "D3D11 DrawIndexedIndirect skipped: vertex-array resources are incomplete.");
            return;
        }
        if (!TryGetBufferResource(args, out D3D11BufferResource? argsResource) || argsResource.Buffer == null)
        {
            WarnOnce(CommandOpcode.DrawIndexedIndirect, "D3D11 DrawIndexedIndirect skipped: args buffer is missing.");
            return;
        }
        if (vertexArray.InstanceFormat != null)
            throw new NotSupportedException("D3D11 DrawIndexedIndirect does not consume an instance stream.");

        ID3D11Buffer indirectArgs = GetIndirectArgsBuffer(context, argsResource);
        if (!PrepareGraphicsDraw(context, vao.Handle, vertexArray, topology, includeInstance: false, CommandOpcode.DrawIndexedIndirect))
            return;
        BindIndexBuffer(context, indexBuffer, index32Bit);
        context.DrawIndexedInstancedIndirect(indirectArgs, offset);
    }

    private bool PrepareGraphicsDraw(
        ID3D11DeviceContext context,
        uint vaoHandle,
        D3D11VertexArrayResource vertexArray,
        Topology topology,
        bool includeInstance,
        CommandOpcode opcode)
    {
        D3D11ShaderResource shader = _device.GetOrCreateShader(_currentShader!);
        BindCurrentRenderTargets(context);
        ApplyCurrentScissor(context);

        D3D11FramebufferResource? fb = _boundFramebuffer;
        bool hasDepth = fb is { Dsv: not null };
        bool multisample = fb is { SampleCount: > 1 };

        ID3D11RasterizerState rasterizer = _device.GetOrCreateRasterizerState(in _currentRaster, multisample);
        if (!ReferenceEquals(_lastRasterizer, rasterizer))
        {
            context.RSSetState(rasterizer);
            _lastRasterizer = rasterizer;
        }

        ID3D11DepthStencilState depthStencil = _device.GetOrCreateDepthStencilState(in _currentRaster, hasDepth);
        int stencilRef = _currentRaster.StencilEnabled ? _currentRaster.StencilRef : 0;
        if (!ReferenceEquals(_lastDepthStencil, depthStencil) || _lastStencilRef != stencilRef)
        {
            context.OMSetDepthStencilState(depthStencil, unchecked((uint)stencilRef));
            _lastDepthStencil = depthStencil;
            _lastStencilRef = stencilRef;
        }

        ID3D11BlendState blend = _device.GetOrCreateBlendState(in _currentRaster);
        if (!ReferenceEquals(_lastBlend, blend))
        {
            context.OMSetBlendState(blend, default(Color4), uint.MaxValue);
            _lastBlend = blend;
        }

        if (!ReferenceEquals(_lastVs, shader.VertexShader))
        {
            context.VSSetShader(shader.VertexShader);
            _lastVs = shader.VertexShader;
        }
        if (!ReferenceEquals(_lastPs, shader.PixelShader))
        {
            context.PSSetShader(shader.PixelShader);
            _lastPs = shader.PixelShader;
        }

        ID3D11InputLayout? inputLayout = _device.GetOrCreateInputLayout(shader, vertexArray);
        if (!ReferenceEquals(_lastInputLayout, inputLayout))
        {
            context.IASetInputLayout(inputLayout);
            _lastInputLayout = inputLayout;
        }

        PrimitiveTopology d3dTopology = D3D11Formats.ToTopology(topology);
        if (_lastTopology != d3dTopology)
        {
            context.IASetPrimitiveTopology(d3dTopology);
            _lastTopology = d3dTopology;
        }

        if (!BindVertexBuffers(context, vaoHandle, vertexArray, includeInstance, opcode))
            return false;

        BindShaderResources(context, shader, compute: false);
        return true;
    }

    private bool BindVertexBuffers(
        ID3D11DeviceContext context,
        uint vaoHandle,
        D3D11VertexArrayResource vertexArray,
        bool includeInstance,
        CommandOpcode opcode)
    {
        int vertexCount = vertexArray.VertexBuffers.Length;
        VertexFormat.VertexStream[] streams = vertexArray.Format.Streams;
        if (streams.Length != vertexCount)
        {
            WarnOnce(opcode, "D3D11 draw skipped: vertex stream layout and buffer counts differ.");
            return false;
        }

        // Check if any vertex buffer is a Structured/Indirect shadow that needs syncing before skipping.
        bool anyShadow = false;
        for (int i = 0; i < vertexCount; i++)
        {
            if (_device.Buffers.TryGetValue(vertexArray.VertexBuffers[i], out D3D11BufferResource? br)
                && br.Type != BufferType.VertexBuffer)
            {
                anyShadow = true;
                break;
            }
        }
        if (!anyShadow && vaoHandle != 0 && _lastBoundVaoHandle == vaoHandle && _lastBoundVaoIncludeInstance == includeInstance)
            return true;

        int bindingCount = vertexCount + (includeInstance ? 1 : 0);
        if (_vbBuffersScratch.Length < bindingCount)
        {
            _vbBuffersScratch = new ID3D11Buffer[bindingCount];
            _vbStridesScratch = new uint[bindingCount];
            _vbOffsetsScratch = new uint[bindingCount];
        }

        for (int i = 0; i < vertexCount; i++)
        {
            if (!_device.Buffers.TryGetValue(vertexArray.VertexBuffers[i], out D3D11BufferResource? resource) || resource.Buffer == null)
            {
                WarnOnce(opcode, "D3D11 draw skipped: a per-vertex stream buffer is missing.");
                return false;
            }
            _vbBuffersScratch[i] = GetBindableVertexBuffer(context, resource);
            _vbStridesScratch[i] = checked((uint)streams[i].Stride);
            _vbOffsetsScratch[i] = 0;
        }

        if (includeInstance)
        {
            if (vertexArray.InstanceFormat is not { Streams.Length: 1 } instanceFormat ||
                !_device.Buffers.TryGetValue(vertexArray.InstanceBuffer, out D3D11BufferResource? instanceResource) ||
                instanceResource.Buffer == null)
            {
                WarnOnce(opcode, "D3D11 instanced draw skipped: the instance stream buffer is missing or invalid.");
                return false;
            }
            byte sourceStream = instanceFormat.Streams[0].SourceStream;
            _vbBuffersScratch[vertexCount] = GetBindableVertexBuffer(context, instanceResource);
            _vbStridesScratch[vertexCount] = checked((uint)instanceFormat.GetStreamStride(sourceStream));
            _vbOffsetsScratch[vertexCount] = 0;
        }

        context.IASetVertexBuffers(0, (uint)bindingCount, _vbBuffersScratch, _vbStridesScratch, _vbOffsetsScratch);
        _lastBoundVaoHandle = vaoHandle;
        _lastBoundVaoIncludeInstance = includeInstance;
        return true;
    }

    private void BindIndexBuffer(ID3D11DeviceContext context, D3D11BufferResource indexBuffer, bool index32Bit)
    {
        ID3D11Buffer nativeBuffer = GetBindableIndexBuffer(context, indexBuffer);
        if (ReferenceEquals(_lastIndexBuffer, nativeBuffer) && _lastIndexBuffer32 == index32Bit)
            return;
        context.IASetIndexBuffer(nativeBuffer, index32Bit ? Format.R32_UInt : Format.R16_UInt, 0);
        _lastIndexBuffer = nativeBuffer;
        _lastIndexBuffer32 = index32Bit;
    }

    private void DispatchCompute(ID3D11DeviceContext context, uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        if (!TryBindComputePipeline(context))
            return;
        context.Dispatch(groupCountX, groupCountY, groupCountZ);
        ClearComputeUavs(context);
    }

    private void DispatchIndirect(ID3D11DeviceContext context, GraphicsBuffer? args, uint offset)
    {
        if (!TryBindComputePipeline(context))
            return;
        if (!TryGetBufferResource(args, out D3D11BufferResource? argsResource) || argsResource.Buffer == null)
        {
            WarnOnce(CommandOpcode.DispatchIndirect, "D3D11 DispatchIndirect skipped: args buffer is missing.");
            ClearComputeUavs(context);
            return;
        }
        ID3D11Buffer indirectArgs = GetIndirectArgsBuffer(context, argsResource);
        context.DispatchIndirect(indirectArgs, offset);
        ClearComputeUavs(context);
    }

    private bool TryBindComputePipeline(ID3D11DeviceContext context)
    {
        if (_currentComputeShader?.Bytecode is not { Format: ShaderBytecodeFormat.Dxbc, HasCompute: true })
        {
            WarnOnce(CommandOpcode.DispatchCompute, "D3D11 dispatch skipped: no compute shader is bound.");
            return false;
        }

        UnbindRenderTargets(context);
        D3D11ShaderResource shader = _device.GetOrCreateShader(_currentComputeShader);
        if (!ReferenceEquals(_lastCs, shader.ComputeShader))
        {
            context.CSSetShader(shader.ComputeShader);
            _lastCs = shader.ComputeShader;
        }

        BindShaderResources(context, shader, compute: true);
        return true;
    }

    // ─────────────────────── Shader Resource Binding ───────────────────────

    private void BindShaderResources(ID3D11DeviceContext context, D3D11ShaderResource shader, bool compute)
    {
        ShaderBindingLayout bindingLayout = shader.BindingLayout;
        ShaderBindingSlot[] buffers = bindingLayout.Buffers;

        // Pack all required uniform blocks. If the dynamic CB ring wraps mid-draw (WriteDiscard),
        // invalidate transient caches and re-pack once so every CB bound to this draw lives inside
        // the current ring generation.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint genBefore = _device.UniformRingGeneration;
            EnsureObjectUniformsBuffer(buffers);
            EnsureStandardLightingBuffer(buffers);
            EnsureStandardShadowsBuffer(buffers);
            EnsureStandardReflectionProbesBuffer(buffers);
            EnsureStandardLightCookiesBuffer(buffers);
            EnsureMaterialUniformsBuffer(buffers);
            EnsureUIVertexUniformsBuffer(buffers);
            EnsureUIFragmentUniformsBuffer(buffers);

            if (_device.UniformRingGeneration == genBefore || attempt == 1)
                break;

            InvalidateUniformCaches();
            _transientUniformBuffers.Clear();
            _objectUniformsDirty = true;
            _standardLightingDirty = true;
            _standardShadowsDirty = true;
            _standardReflectionProbesDirty = true;
            _standardLightCookiesDirty = true;
            _materialUniformsDirty = true;
            _uiVertexUniformsDirty = true;
            _uiFragmentUniformsDirty = true;
        }

        // Bind buffers (CBs, StructuredBuffer SRVs, RWStructuredBuffer UAVs).
        for (int i = 0; i < buffers.Length; i++)
            BindBufferSlot(context, buffers[i], compute);

        // Bind textures (SRVs and RWTexture2D UAVs).
        ShaderBindingSlot[] textures = bindingLayout.Textures;
        for (int i = 0; i < textures.Length; i++)
        {
            ShaderBindingSlot slot = textures[i];
            D3D11TextureResource tex = GetTextureResource(slot.Name);
            uint reg = checked((uint)slot.Slot);
            if (slot.Kind == ShaderBindingKind.StorageTexture)
            {
                if (!compute)
                {
                    WarnOnce(CommandOpcode.DrawIndexed, $"D3D11 graphics stage UAV texture binding '{slot.Name}' is not supported.");
                    continue;
                }
                if (tex.Uav == null)
                    throw new InvalidOperationException($"D3D11 storage texture '{slot.Name}' was not created with EnableRandomWrite.");
                UnbindResourceIfBound(context, tex.Resource);
                context.CSSetUnorderedAccessView(reg, tex.Uav);
                if ((int)reg > _maxBoundCsUav && reg < MaxTrackedUavSlots)
                    _maxBoundCsUav = (int)reg;
            }
            else
            {
                BindSrvToStages(context, reg, slot.Stages, tex.Srv!, tex.Resource!, compute);
            }
        }

        // Bind samplers (resolved by texture name first, slot second, default linear clamp third).
        D3D11SamplerBindingTarget[] samplers = shader.SamplerTargets;
        for (int i = 0; i < samplers.Length; i++)
        {
            D3D11SamplerBindingTarget target = samplers[i];
            ID3D11SamplerState samplerState = target.TextureName != null
                ? _device.GetOrCreateSamplerState(GetTextureResource(target.TextureName).GetSamplerKey())
                : _device.DefaultLinearClampSampler;
            BindSamplerToStages(context, target.Slot, target.Stages, samplerState, compute);
        }
    }

    private void BindBufferSlot(ID3D11DeviceContext context, ShaderBindingSlot binding, bool compute)
    {
        uint reg = checked((uint)binding.Slot);
        if (binding.Kind == ShaderBindingKind.Buffer)
        {
            if (_transientUniformBuffers.TryGetValue(binding.Name, out D3D11TransientUniformBinding transient))
            {
                BindConstantBufferToStages(context, reg, binding.Stages, transient, compute);
                return;
            }

            if (!_uniformBuffers.TryGetValue(binding.Name, out GraphicsBuffer? buffer) || buffer.Handle == 0 ||
                !_device.Buffers.TryGetValue(buffer.Handle, out D3D11BufferResource? res) || res.Buffer == null)
            {
                LogDrawDegradationOnce($"constant buffer '{binding.Name}'");
                D3D11TransientUniformBinding zeros = AllocateZeroedTransientUniform(binding.ByteSize);
                _transientUniformBuffers[binding.Name] = zeros;
                BindConstantBufferToStages(context, reg, binding.Stages, zeros, compute);
                return;
            }

            if (res.Type != BufferType.UniformBuffer)
                throw new InvalidOperationException($"D3D11 resource '{binding.Name}' is not a uniform buffer.");

            var staticBinding = new D3D11TransientUniformBinding(res.Buffer, 0, res.Size / 16u, UsesOffset: false);
            BindConstantBufferToStages(context, reg, binding.Stages, staticBinding, compute);
            return;
        }

        if (!_uniformBuffers.TryGetValue(binding.Name, out GraphicsBuffer? storage) || storage.Handle == 0)
            throw new InvalidOperationException($"D3D11 requires storage buffer '{binding.Name}'.");
        if (!_device.Buffers.TryGetValue(storage.Handle, out D3D11BufferResource? storageRes) || storageRes.Buffer == null)
            throw new InvalidOperationException($"D3D11 storage buffer '{binding.Name}' is not available.");
        if (storageRes.Type is not (BufferType.StructuredBuffer or BufferType.IndirectBuffer))
            throw new InvalidOperationException($"D3D11 resource '{binding.Name}' is not a structured or indirect buffer.");

        uint stride = binding.ByteSize > 0 ? (uint)binding.ByteSize : storageRes.StructureByteStride;

        if (binding.Kind == ShaderBindingKind.StorageBuffer)
        {
            if (!compute)
            {
                WarnOnce(CommandOpcode.DrawIndexed, $"D3D11 graphics stage UAV binding '{binding.Name}' is not supported.");
                return;
            }
            // Clear any SRV reference to this buffer before binding it as a compute UAV.
            UnbindResourceIfBound(context, storageRes.Buffer);
            ID3D11UnorderedAccessView uav = EnsureStructuredUav(context, storageRes, stride);
            storageRes.MarkShadowsDirty();
            context.CSSetUnorderedAccessView(reg, uav);
            if ((int)reg > _maxBoundCsUav && reg < MaxTrackedUavSlots)
                _maxBoundCsUav = (int)reg;
            return;
        }

        if (binding.Kind == ShaderBindingKind.StructuredBuffer)
        {
            ID3D11ShaderResourceView srv = EnsureStructuredSrv(context, storageRes, stride);
            BindSrvToStages(context, reg, binding.Stages, srv, storageRes.Buffer!, compute);
            return;
        }

        throw new NotSupportedException($"D3D11 does not support buffer binding kind {binding.Kind}.");
    }

    private void BindConstantBufferToStages(
        ID3D11DeviceContext context,
        uint reg,
        ShaderStageMask stages,
        D3D11TransientUniformBinding binding,
        bool compute)
    {
        bool useOffset = binding.UsesOffset && _device.Context1 != null;
        if (useOffset)
        {
            _cb1Buffer[0] = binding.Buffer;
            _cb1First[0] = binding.FirstConstant;
            _cb1Num[0] = binding.NumConstants;
        }

        if (compute)
        {
            if (useOffset)
                _device.Context1!.CSSetConstantBuffers1(reg, 1, _cb1Buffer, _cb1First, _cb1Num);
            else
                context.CSSetConstantBuffer(reg, binding.Buffer);
            return;
        }

        bool bindVs = (stages & ShaderStageMask.Vertex) != 0 || stages == ShaderStageMask.None;
        bool bindPs = (stages & ShaderStageMask.Fragment) != 0 || stages == ShaderStageMask.None;
        if (bindVs)
        {
            if (useOffset)
                _device.Context1!.VSSetConstantBuffers1(reg, 1, _cb1Buffer, _cb1First, _cb1Num);
            else
                context.VSSetConstantBuffer(reg, binding.Buffer);
        }
        if (bindPs)
        {
            if (useOffset)
                _device.Context1!.PSSetConstantBuffers1(reg, 1, _cb1Buffer, _cb1First, _cb1Num);
            else
                context.PSSetConstantBuffer(reg, binding.Buffer);
        }
    }

    private void BindSrvToStages(
        ID3D11DeviceContext context,
        uint reg,
        ShaderStageMask stages,
        ID3D11ShaderResourceView srv,
        ID3D11Resource underlying,
        bool compute)
    {
        if (compute)
        {
            context.CSSetShaderResource(reg, srv);
            if (reg < MaxTrackedSrvSlots)
            {
                _boundCsSrvs[reg] = underlying;
                if ((int)reg > _maxBoundCsSrv) _maxBoundCsSrv = (int)reg;
            }
            return;
        }

        bool bindVs = (stages & ShaderStageMask.Vertex) != 0 || stages == ShaderStageMask.None;
        bool bindPs = (stages & ShaderStageMask.Fragment) != 0 || stages == ShaderStageMask.None;
        if (bindVs)
        {
            context.VSSetShaderResource(reg, srv);
            if (reg < MaxTrackedSrvSlots)
            {
                _boundVsSrvs[reg] = underlying;
                if ((int)reg > _maxBoundVsSrv) _maxBoundVsSrv = (int)reg;
            }
        }
        if (bindPs)
        {
            context.PSSetShaderResource(reg, srv);
            if (reg < MaxTrackedSrvSlots)
            {
                _boundPsSrvs[reg] = underlying;
                if ((int)reg > _maxBoundPsSrv) _maxBoundPsSrv = (int)reg;
            }
        }
    }

    private static void BindSamplerToStages(
        ID3D11DeviceContext context,
        uint reg,
        ShaderStageMask stages,
        ID3D11SamplerState sampler,
        bool compute)
    {
        if (compute)
        {
            context.CSSetSampler(reg, sampler);
            return;
        }
        bool bindVs = (stages & ShaderStageMask.Vertex) != 0 || stages == ShaderStageMask.None;
        bool bindPs = (stages & ShaderStageMask.Fragment) != 0 || stages == ShaderStageMask.None;
        if (bindVs) context.VSSetSampler(reg, sampler);
        if (bindPs) context.PSSetSampler(reg, sampler);
    }

    private bool TryGetBufferResource(GraphicsBuffer? buffer, out D3D11BufferResource resource)
    {
        resource = null!;
        if (buffer == null || buffer.Handle == 0)
            return false;
        return _device.Buffers.TryGetValue(buffer.Handle, out resource!) && resource.Buffer != null;
    }

    // ─────────────────────── Uniform Packing ───────────────────────

    private void EnsureObjectUniformsBuffer(ShaderBindingSlot[] buffers)
    {
        bool required = false;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name == "ObjectUniforms")
            {
                required = true;
                break;
            }
        }
        if (!required || !_objectUniformsDirty)
            return;

        ReadOnlySpan<byte> sourceBytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref _objectUniforms, 1));
        _transientUniformBuffers["ObjectUniforms"] = _device.AllocateTransientUniform(sourceBytes);
        _objectUniformsDirty = false;
    }

    private void ApplyObjectProperties(PropertyState? properties)
    {
        ObjectUniformsData previous = _objectUniforms;
        _objectUniforms = ObjectUniformsData.Identity;
        ClearObjectTextureBindings();
        if (properties != null)
        {
            if (properties._matrices.TryGetValue("xengine_ObjectToWorld", out Vector.Float4x4 objectToWorld))
                _objectUniforms.xengine_ObjectToWorld = objectToWorld;
            if (properties._matrices.TryGetValue("xengine_WorldToObject", out Vector.Float4x4 worldToObject))
                _objectUniforms.xengine_WorldToObject = worldToObject;
            if (properties._matrices.TryGetValue("xengine_PrevObjectToWorld", out Vector.Float4x4 prevObjectToWorld))
                _objectUniforms.xengine_PrevObjectToWorld = prevObjectToWorld;
            if (properties._ints.TryGetValue("_ObjectID", out int objectId))
                _objectUniforms._ObjectID = objectId;
            if (properties._ints.TryGetValue("_GIMode", out int giMode))
                _objectUniforms._GIMode = giMode;
            if (properties._ints.TryGetValue("_LightmapUV", out int lightmapUV))
                _objectUniforms._LightmapUV = lightmapUV;
            if (properties._ints.TryGetValue("_RenderingLayerMask", out int renderingLayerMask))
                _objectUniforms._RenderingLayerMask = renderingLayerMask;
            if (properties._floats.TryGetValue("_ReceiveShadows", out float receiveShadows))
                _objectUniforms._ReceiveShadows = receiveShadows;
            if (properties._ints.TryGetValue("_BakedLightingFlags", out int bakedLightingFlags))
                _objectUniforms._BakedLightingFlags = bakedLightingFlags;
            if (properties._floats.TryGetValue("_LodFade", out float lodFade))
                _objectUniforms._LodFade = lodFade;
            if (properties._vectors4.TryGetValue("_LightmapScaleOffset", out Vector.Float4 lightmapScaleOffset))
                _objectUniforms._LightmapScaleOffset = lightmapScaleOffset;
            if (properties._vectors4.TryGetValue("xengine_SHAr", out Vector.Float4 shAr)) _objectUniforms.xengine_SHAr = shAr;
            if (properties._vectors4.TryGetValue("xengine_SHAg", out Vector.Float4 shAg)) _objectUniforms.xengine_SHAg = shAg;
            if (properties._vectors4.TryGetValue("xengine_SHAb", out Vector.Float4 shAb)) _objectUniforms.xengine_SHAb = shAb;
            if (properties._vectors4.TryGetValue("xengine_SHBr", out Vector.Float4 shBr)) _objectUniforms.xengine_SHBr = shBr;
            if (properties._vectors4.TryGetValue("xengine_SHBg", out Vector.Float4 shBg)) _objectUniforms.xengine_SHBg = shBg;
            if (properties._vectors4.TryGetValue("xengine_SHBb", out Vector.Float4 shBb)) _objectUniforms.xengine_SHBb = shBb;
            if (properties._vectors4.TryGetValue("xengine_SHC", out Vector.Float4 shC)) _objectUniforms.xengine_SHC = shC;

            foreach (var entry in properties._textures)
            {
                GraphicsTexture? texture = properties.ResolveTextureHandle(properties._textures, TextureType.Texture2D, entry.Key);
                if (texture == null) continue;
                _textures[entry.Key] = texture;
                if (_usesTextureSampling && TextureSamplingMetadata.IsCompanionTexture(_currentShader?.Bytecode, entry.Key))
                {
                    _textureDecodeOverrides[entry.Key] = TextureSamplingMetadata.ResolveBound(
                        entry.Key, texture, _materialProperties, _materialShader, properties);
                    _hasObjectSamplingOverride = true;
                }
                _objectTextureNames.Add(entry.Key);
            }
            if (properties._textures3D.Count > 0)
            {
                foreach (var entry in properties._textures3D)
                {
                    GraphicsTexture? texture = properties.ResolveTextureHandle(properties._textures3D, TextureType.Texture3D, entry.Key);
                    if (texture == null) continue;
                    _textures[entry.Key] = texture;
                    _objectTextureNames.Add(entry.Key);
                }
            }
            if (properties._textures2DArray.Count > 0)
            {
                foreach (var entry in properties._textures2DArray)
                {
                    GraphicsTexture? texture = properties.ResolveTextureHandle(properties._textures2DArray, TextureType.Texture2DArray, entry.Key);
                    if (texture == null) continue;
                    _textures[entry.Key] = texture;
                    _objectTextureNames.Add(entry.Key);
                }
            }
            if (properties._texturesCube.Count > 0)
            {
                foreach (var entry in properties._texturesCube)
                {
                    GraphicsTexture? texture = properties.ResolveTextureHandle(properties._texturesCube, TextureType.TextureCubeMap, entry.Key);
                    if (texture == null) continue;
                    _textures[entry.Key] = texture;
                    _objectTextureNames.Add(entry.Key);
                }
            }
        }
        if (!_transientUniformBuffers.ContainsKey("ObjectUniforms")
            || !MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref previous, 1))
                .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref _objectUniforms, 1))))
        {
            _objectUniformsDirty = true;
        }
    }

    private void ClearObjectTextureBindings()
    {
        if (_objectTextureNames.Count == 0)
        {
            _hasObjectSamplingOverride = false;
            return;
        }
        foreach (string name in _objectTextureNames)
        {
            bool affectsSampling = _usesTextureSampling
                && TextureSamplingMetadata.IsCompanionTexture(_currentShader?.Bytecode, name);
            if (affectsSampling)
                _textureDecodeOverrides.Remove(name);
            if (_materialTextures.TryGetValue(name, out GraphicsTexture materialTexture))
                _textures[name] = materialTexture;
            else if (PropertyState.s_globalTextures.TryGetValue(name, out Texture2D globalTexture) && globalTexture.IsValid())
                _textures[name] = globalTexture.Handle;
            else if (PropertyState.s_globalTextures3D.TryGetValue(name, out Texture3D globalTex3D) && globalTex3D.IsValid())
                _textures[name] = globalTex3D.Handle;
            else if (PropertyState.s_globalTextures2DArray.TryGetValue(name, out Texture2DArray globalTexArr) && globalTexArr.IsValid())
                _textures[name] = globalTexArr.Handle;
            else if (PropertyState.s_globalTexturesCube.TryGetValue(name, out Cubemap globalCube) && globalCube.IsValid())
                _textures[name] = globalCube.Handle;
            else
                _textures.Remove(name);
            if (affectsSampling)
            {
                TryGetBoundTexture(name, out GraphicsTexture restored);
                _textureDecodeOverrides[name] = TextureSamplingMetadata.ResolveBound(
                    name, restored, _materialProperties, _materialShader);
                _materialUniformsDirty = true;
            }
        }

        _objectTextureNames.Clear();
        _hasObjectSamplingOverride = false;
    }

    private void EnsureStandardLightingBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_standardLightingDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "StandardLighting") continue;
            StandardLightingUniformsData data = MaterialUniformPacking.PackStandardLighting();
            D3D11TransientUniformBinding binding = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _transientUniformBuffers["StandardLighting"] = binding;
            _cachedLightingCb = binding;
            _cachedLightingValid = _device.SupportsConstantBufferOffsetting;
            _standardLightingDirty = false;
            return;
        }
    }

    private void EnsureStandardShadowsBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_standardShadowsDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "StandardShadows") continue;
            StandardShadowsUniformsData data = MaterialUniformPacking.PackStandardShadows();
            D3D11TransientUniformBinding binding = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _transientUniformBuffers["StandardShadows"] = binding;
            _cachedShadowsCb = binding;
            _cachedShadowsValid = _device.SupportsConstantBufferOffsetting;
            _standardShadowsDirty = false;
            return;
        }
    }

    private void EnsureStandardReflectionProbesBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_standardReflectionProbesDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "StandardReflectionProbes") continue;
            StandardReflectionProbesUniformsData data = MaterialUniformPacking.PackStandardReflectionProbes();
            D3D11TransientUniformBinding binding = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _transientUniformBuffers["StandardReflectionProbes"] = binding;
            _cachedReflectionProbesCb = binding;
            _cachedReflectionProbesValid = _device.SupportsConstantBufferOffsetting;
            _standardReflectionProbesDirty = false;
            return;
        }
    }

    private void EnsureStandardLightCookiesBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_standardLightCookiesDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "StandardLightCookies") continue;
            StandardLightCookiesUniformsData data = MaterialUniformPacking.PackStandardLightCookies();
            D3D11TransientUniformBinding binding = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _transientUniformBuffers["StandardLightCookies"] = binding;
            _cachedLightCookiesCb = binding;
            _cachedLightCookiesValid = _device.SupportsConstantBufferOffsetting;
            _standardLightCookiesDirty = false;
            return;
        }
    }

    private PropertyState? EffectiveMaterialProperties
    {
        get
        {
            if (_instanceMaterialOverrides == null)
                return _materialProperties;
            _mergedMaterialProperties.Clear();
            if (_materialProperties != null)
                _mergedMaterialProperties.ApplyOverride(_materialProperties);
            _mergedMaterialProperties.ApplyOverride(_instanceMaterialOverrides);
            return _mergedMaterialProperties;
        }
    }

    private static bool IsSystemUniformBlock(string name)
        => name is "GlobalUniforms" or "ObjectUniforms" or "StandardLighting" or "StandardShadows"
            or "StandardReflectionProbes" or "StandardLightCookies" or "UIVS" or "UIPS";

    private void EnsureMaterialUniformsBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_materialUniformsDirty)
            return;

        bool canCache = _device.SupportsConstantBufferOffsetting
            && _materialProperties is { SnapshotId: > 0 }
            && _instanceMaterialOverrides == null
            && !_hasObjectSamplingOverride
            && !_hasDirectTextureOverrides;
        long snapshotId = canCache ? _materialProperties!.SnapshotId : 0;
        int variantId = _currentShader?.Id ?? 0;

        if (canCache)
        {
            bool allCached = true;
            for (int i = 0; i < buffers.Length; i++)
            {
                if (buffers[i].Kind != ShaderBindingKind.Buffer) continue;
                string blockName = buffers[i].Name;
                if (IsSystemUniformBlock(blockName) || _uniformBuffers.ContainsKey(blockName)) continue;
                if (_frameMaterialCbCache.TryGetValue((snapshotId, variantId, blockName), out D3D11TransientUniformBinding cached))
                    _transientUniformBuffers[blockName] = cached;
                else
                {
                    allCached = false;
                    break;
                }
            }
            if (allCached)
            {
                _materialUniformsDirty = false;
                return;
            }
        }

        if (_usesTextureSampling)
            TextureSamplingMetadata.RefreshModernAliases(_textures, _textureDecodeOverrides,
                _materialProperties, _materialShader, _instanceMaterialOverrides);
        PropertyState? materialProperties = EffectiveMaterialProperties;

        for (int i = 0; i < buffers.Length; i++)
        {
            string name = buffers[i].Name;
            if (buffers[i].Kind != ShaderBindingKind.Buffer || IsSystemUniformBlock(name))
                continue;
            if (canCache && _frameMaterialCbCache.TryGetValue((snapshotId, variantId, name), out D3D11TransientUniformBinding cachedBlock))
            {
                _transientUniformBuffers[name] = cachedBlock;
                continue;
            }

            if (TryPackBuiltInMaterialBlock(name, buffers[i].ByteSize, materialProperties, out D3D11TransientUniformBinding packed))
            {
                _transientUniformBuffers[name] = packed;
                continue;
            }

            if (!_uniformBuffers.ContainsKey(name))
            {
                GenericMaterialUniformPacking.GenericUniformOp[]? plan =
                    GenericMaterialUniformPacking.GetWritePlan(_currentShader?.Bytecode, name);
                if (plan != null && buffers[i].ByteSize > 0)
                {
                    int byteSize = buffers[i].ByteSize;
                    Span<byte> scratch = GetPooledScratch(byteSize).AsSpan(0, byteSize);
                    GenericMaterialUniformPacking.Pack(plan, materialProperties, _materialShader, scratch, _textureDecodeOverrides);
                    _transientUniformBuffers[name] = _device.AllocateTransientUniform(scratch);
                }
            }
        }

        if (canCache)
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                if (buffers[i].Kind != ShaderBindingKind.Buffer) continue;
                string blockName = buffers[i].Name;
                if (IsSystemUniformBlock(blockName) || _uniformBuffers.ContainsKey(blockName)) continue;
                if (_transientUniformBuffers.TryGetValue(blockName, out D3D11TransientUniformBinding packed))
                    _frameMaterialCbCache[(snapshotId, variantId, blockName)] = packed;
            }
        }

        _materialUniformsDirty = false;
    }

    private bool TryPackBuiltInMaterialBlock(
        string name,
        int reflectedByteSize,
        PropertyState? materialProperties,
        out D3D11TransientUniformBinding binding)
    {
        switch (name)
        {
            case "BlitMaterial":
                binding = PackStruct(MaterialUniformPacking.PackBlit(materialProperties, _materialShader));
                return true;
            case "UnlitMaterial":
                binding = PackStruct(MaterialUniformPacking.PackUnlit(materialProperties, _materialShader));
                return true;
            case "UnlitSurfaceMaterial":
                binding = PackStruct(MaterialUniformPacking.PackUnlitSurface(materialProperties, _materialShader));
                return true;
            case "ParticleMaterial":
                binding = PackStruct(MaterialUniformPacking.PackParticle(materialProperties, _materialShader), reflectedByteSize);
                return true;
            case "VfxOutputMaterial":
                binding = PackStruct(MaterialUniformPacking.PackVfxOutput(materialProperties, _materialShader));
                return true;
            case "StandardMaterial":
                binding = PackStruct(MaterialUniformPacking.PackStandard(materialProperties, _materialShader, _textureDecodeOverrides), reflectedByteSize);
                return true;
            case "StandardSurfaceMaterial":
                binding = PackStruct(MaterialUniformPacking.PackStandardSurface(materialProperties, _materialShader, _textureDecodeOverrides));
                return true;
            case "AnisotropicMaterial":
                binding = PackStruct(MaterialUniformPacking.PackAnisotropic(materialProperties, _materialShader));
                return true;
            case "TerrainMaterial":
                binding = PackStruct(MaterialUniformPacking.PackTerrain(materialProperties, _materialShader));
                return true;
            case "GrassMaterial":
                binding = PackStruct(MaterialUniformPacking.PackGrass(materialProperties, _materialShader));
                return true;
            case "PrepassMaterial":
            case "ShadowMaterial":
                binding = PackStruct(MaterialUniformPacking.PackCutout(materialProperties, _materialShader));
                return true;
            case "GradientPS":
                binding = PackStruct(MaterialUniformPacking.PackGradientSkybox(materialProperties, _materialShader));
                return true;
            case "CubemapSkyboxPS":
                binding = PackStruct(MaterialUniformPacking.PackCubemapSkybox(materialProperties, _materialShader));
                return true;
            case "GizmoIconMaterial":
                binding = PackStruct(MaterialUniformPacking.PackGizmoIcon(materialProperties, _materialShader));
                return true;
            case "SkyVS":
                binding = PackStruct(MaterialUniformPacking.PackProceduralSkybox(materialProperties, _materialShader));
                return true;
            case "TonemapperPS":
                binding = PackStruct(MaterialUniformPacking.PackTonemapper(materialProperties, _materialShader));
                return true;
            case "FrameDebugPreviewPS":
                binding = PackStruct(MaterialUniformPacking.PackFrameDebugPreview(materialProperties, _materialShader));
                return true;
            case "BlurDownPS":
            case "BlurUpPS":
                binding = PackStruct(MaterialUniformPacking.PackUIBlur(materialProperties, _materialShader));
                return true;
            case "FXAAPS":
                binding = PackStruct(MaterialUniformPacking.PackFXAA(materialProperties, _materialShader));
                return true;
            case "SMAAPS":
                binding = PackStruct(MaterialUniformPacking.PackSMAA(materialProperties, _materialShader));
                return true;
            case "FogTemporalPS":
                binding = PackStruct(MaterialUniformPacking.PackFogTemporal(materialProperties));
                return true;
            case "FogMarchPS":
                binding = PackStruct(MaterialUniformPacking.PackFogMarch(materialProperties));
                return true;
            case "FogCompositePS":
                binding = PackStruct(MaterialUniformPacking.PackFogComposite(materialProperties));
                return true;
            case "RefractionMaterial":
                binding = PackStruct(MaterialUniformPacking.PackRefraction(materialProperties, _materialShader));
                return true;
            case "CinematicEffectsPS":
                binding = PackStruct(MaterialUniformPacking.PackCinematicEffects(materialProperties));
                return true;
            case "BloomThresholdPS":
                binding = PackStruct(MaterialUniformPacking.PackBloomThreshold(materialProperties, _materialShader));
                return true;
            case "BloomCompositePS":
                binding = PackStruct(MaterialUniformPacking.PackBloomComposite(materialProperties, _materialShader));
                return true;
            case "BokehDoFPS":
                binding = PackStruct(MaterialUniformPacking.PackBokehDoF(materialProperties, _materialShader));
                return true;
            case "SSRRayCastPS":
                binding = PackStruct(MaterialUniformPacking.PackSSRRayCast(materialProperties, _materialShader));
                return true;
            case "SSRSceneBlurPS":
                binding = PackStruct(MaterialUniformPacking.PackSSRSceneBlur(materialProperties, _materialShader));
                return true;
            case "SSRResolvePS":
                binding = PackStruct(MaterialUniformPacking.PackSSRResolve(materialProperties, _materialShader));
                return true;
            case "SSRTemporalPS":
                binding = PackStruct(MaterialUniformPacking.PackSSRTemporal(materialProperties, _materialShader));
                return true;
            case "SSRCombinePS":
                binding = PackStruct(MaterialUniformPacking.PackSSRCombine(materialProperties, _materialShader));
                return true;
            case "MotionBlurPS":
                binding = PackStruct(MaterialUniformPacking.PackMotionBlur(materialProperties, _materialShader));
                return true;
            case "AutoExposureAdaptPS":
                binding = PackStruct(MaterialUniformPacking.PackAutoExposureAdapt(materialProperties, _materialShader));
                return true;
            case "AutoExposureApplyPS":
                binding = PackStruct(MaterialUniformPacking.PackAutoExposureApply(materialProperties, _materialShader));
                return true;
            case "TAAResolvePS":
                binding = PackStruct(MaterialUniformPacking.PackTAA(materialProperties, _materialShader));
                return true;
            case "SsgiGatherPS":
                binding = PackStruct(MaterialUniformPacking.PackSsgiGather(materialProperties, _materialShader));
                return true;
            case "SsgiTemporalPS":
                binding = PackStruct(MaterialUniformPacking.PackSsgiTemporal(materialProperties, _materialShader));
                return true;
            case "SsgiBlurPS":
                binding = PackStruct(MaterialUniformPacking.PackSsgiBlur(materialProperties, _materialShader));
                return true;
            case "SsgiCompositePS":
                binding = PackStruct(MaterialUniformPacking.PackSsgiComposite(materialProperties, _materialShader));
                return true;
            case "SsgiProbePS":
                binding = PackStruct(MaterialUniformPacking.PackSsgiProbe(materialProperties, _materialShader));
                return true;
            case "GTAOCalculatePS":
                binding = PackStruct(MaterialUniformPacking.PackGTAOCalculate(materialProperties, _materialShader));
                return true;
            case "GTAOBlurPS":
                binding = PackStruct(MaterialUniformPacking.PackGTAOBlur(materialProperties, _materialShader));
                return true;
            case "GTAOTemporalPS":
                binding = PackStruct(MaterialUniformPacking.PackGTAOTemporal(materialProperties, _materialShader));
                return true;
            case "ScreenSpaceDecalPS":
                binding = PackStruct(MaterialUniformPacking.PackScreenSpaceDecal(materialProperties, _materialShader));
                return true;
            case "ScreenSpaceShadowsPS":
                binding = PackStruct(MaterialUniformPacking.PackScreenSpaceShadows(materialProperties, _materialShader));
                return true;
            case "GridPS":
                binding = PackStruct(MaterialUniformPacking.PackGrid(materialProperties, _materialShader));
                return true;
            default:
                binding = default;
                return false;
        }
    }

    private D3D11TransientUniformBinding PackStruct<T>(T value, int maxByteSize = 0) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
        if (maxByteSize > 0 && maxByteSize < bytes.Length)
            bytes = bytes[..maxByteSize];
        return _device.AllocateTransientUniform(bytes);
    }

    private void EnsureUIVertexUniformsBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_uiVertexUniformsDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "UIVS") continue;
            UIVertexUniformsData data = _uiVertexUniforms;
            _transientUniformBuffers["UIVS"] = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _uiVertexUniformsDirty = false;
            return;
        }
    }

    private void EnsureUIFragmentUniformsBuffer(ShaderBindingSlot[] buffers)
    {
        if (!_uiFragmentUniformsDirty) return;
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i].Name != "UIPS") continue;
            UIFragmentUniformsData data = _uiFragmentUniforms;
            _transientUniformBuffers["UIPS"] = _device.AllocateTransientUniform(
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));
            _uiFragmentUniformsDirty = false;
            return;
        }
    }

    private void ApplyMaterialTextureBindings()
    {
        if (_usesTextureSampling && _textureDecodeOverrides.Count > 0) _materialUniformsDirty = true;
        ClearObjectTextureBindings();
        _textureDecodeOverrides.Clear();
        ShaderBindingSlot[]? textureSlots = _currentShader?.Bytecode?.BindingLayout?.Textures;
        MaterialUniformPacking.ApplyTextureBindings(_materialTextures, _materialProperties, _materialShader, textureSlots);
        MaterialUniformPacking.ApplyTextureBindings(_textures, _materialProperties, _materialShader, textureSlots);
        if (_usesTextureSampling && textureSlots != null)
        {
            for (int i = 0; i < textureSlots.Length; i++)
            {
                string name = textureSlots[i].Name;
                TryGetBoundTexture(name, out GraphicsTexture bound);
                _textureDecodeOverrides[name] = TextureSamplingMetadata.ResolveBound(
                    name, bound, _materialProperties, _materialShader);
            }
        }
    }

    private D3D11TransientUniformBinding AllocateZeroedTransientUniform(int byteSize)
    {
        if (byteSize <= 0) byteSize = 16;
        byte[] scratch = GetPooledScratch(byteSize);
        scratch.AsSpan(0, byteSize).Clear();
        return _device.AllocateTransientUniform(scratch.AsSpan(0, byteSize));
    }

    private byte[] GetPooledScratch(int size)
    {
        if (_genericUniformScratch == null || _genericUniformScratch.Length < size)
            _genericUniformScratch = new byte[size];
        return _genericUniformScratch;
    }

    // ─────────────────────── Texture Resolution & Readback ───────────────────────

    internal void InitializeMissingBindingFallbacks()
    {
        if (_whiteTextureFallbackRef is { IsDisposed: false } w && w.Handle.Handle != 0
            && _blackTextureFallbackRef is { IsDisposed: false } b && b.Handle.Handle != 0)
            return;

        using CommandBuffer cmd = Graphics.GetCommandBuffer("D3D11.MissingBindingFallbacks");
        if (_whiteTextureFallbackRef is not { IsDisposed: false } existingWhite || existingWhite.Handle.Handle == 0)
        {
            _whiteTextureFallbackRef = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
            cmd.EncodeCreateTexture(_whiteTextureFallbackRef.Handle);
            cmd.EncodeAllocateTexture2D(_whiteTextureFallbackRef.Handle, 0, 1, 1, 0, [255, 255, 255, 255]);
            cmd.EncodeSetTextureFilters(_whiteTextureFallbackRef.Handle, TextureMin.Nearest, TextureMag.Nearest);
        }
        if (_blackTextureFallbackRef is not { IsDisposed: false } existingBlack || existingBlack.Handle.Handle == 0)
        {
            _blackTextureFallbackRef = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
            cmd.EncodeCreateTexture(_blackTextureFallbackRef.Handle);
            cmd.EncodeAllocateTexture2D(_blackTextureFallbackRef.Handle, 0, 1, 1, 0, [0, 0, 0, 0]);
            cmd.EncodeSetTextureFilters(_blackTextureFallbackRef.Handle, TextureMin.Nearest, TextureMag.Nearest);
        }
        _device.Execute(cmd, wait: true);
    }

    private bool TryGetBoundTexture(string name, out GraphicsTexture texture)
    {
        if (_textures.TryGetValue(name, out texture) && texture.Handle != 0)
            return true;
        if (name == "_Lightmap" && _textures.TryGetValue("_MainTex", out texture) && texture.Handle != 0)
            return true;
        if (PropertyState.s_globalTextures.TryGetValue(name, out Texture2D globalTexture)
            && globalTexture.IsValid() && globalTexture.Handle.Handle != 0)
        {
            texture = globalTexture.Handle;
            return true;
        }
        if (PropertyState.s_globalTexturesCube.TryGetValue(name, out Cubemap cube)
            && cube.IsValid() && cube.Handle.Handle != 0)
        {
            texture = cube.Handle;
            return true;
        }
        if (PropertyState.s_globalTextures3D.TryGetValue(name, out Texture3D globalTex3D)
            && globalTex3D.IsValid() && globalTex3D.Handle.Handle != 0)
        {
            texture = globalTex3D.Handle;
            return true;
        }
        if (PropertyState.s_globalTextures2DArray.TryGetValue(name, out Texture2DArray globalTexArr)
            && globalTexArr.IsValid() && globalTexArr.Handle.Handle != 0)
        {
            texture = globalTexArr.Handle;
            return true;
        }
        if (name is "_ScreenSpaceIrradianceTexture" or "_GiProbeData" or "_GiIrradianceAtlas" or "_GiProbeMoments"
            && _blackTextureFallbackRef is { IsDisposed: false } black && black.Handle.Handle != 0)
        {
            texture = black.Handle;
            return true;
        }
        if (_whiteTextureFallbackRef is { IsDisposed: false } white && white.Handle.Handle != 0)
        {
            texture = white.Handle;
            return true;
        }
        texture = default!;
        return false;
    }

    private D3D11TextureResource GetTextureResource(string name)
    {
        if (!TryGetBoundTexture(name, out GraphicsTexture texture))
            throw new InvalidOperationException($"D3D11 draw requires texture '{name}'.");
        if (!_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? resource) ||
            resource.Resource == null || resource.Srv == null)
            throw new InvalidOperationException($"D3D11 texture '{name}' is not sample-ready.");
        if (resource.Type == TextureType.TextureCubeMap && resource.CubeInitializedFaces != 0b0011_1111)
            throw new InvalidOperationException($"D3D11 cubemap '{name}' is missing one or more faces.");
        return resource;
    }

    private void ReadTextureData(GraphicsTexture? texture, int mip, byte[]? destination)
    {
        byte[] source = ReadTexture2DPixels(texture, mip);
        if (destination == null)
            throw new InvalidOperationException("D3D11 texture readback requires a destination buffer.");
        if (destination.Length < source.Length)
            throw new ArgumentException("D3D11 texture readback destination is smaller than the requested mip level.", nameof(destination));
        source.AsSpan().CopyTo(destination);
    }

    private void ReadTextureData(GraphicsTexture? texture, int mip, nint destination)
    {
        if (destination == 0)
            throw new ArgumentNullException(nameof(destination));
        byte[] source = ReadTexture2DPixels(texture, mip);
        fixed (byte* sourcePtr = source)
            System.Buffer.MemoryCopy(sourcePtr, (void*)destination, source.Length, source.Length);
    }

    private byte[] ReadTexture2DPixels(GraphicsTexture? texture, int mip)
    {
        if (texture == null)
            throw new InvalidOperationException("D3D11 texture readback requires a texture.");
        if (texture.Type != TextureType.Texture2D)
            throw new NotSupportedException("D3D11 GetTextureData only supports Texture2D resources.");
        if (mip < 0)
            throw new ArgumentOutOfRangeException(nameof(mip));
        if (texture.Handle == 0 ||
            !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? resource) ||
            resource.Resource == null)
            throw new InvalidOperationException("D3D11 texture readback references a texture that has not been created.");
        if ((uint)mip >= resource.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(mip));
        if (resource.IsMultisampled)
            throw new NotSupportedException("D3D11 texture readback cannot copy from a multisample resource; resolve it first.");
        return _device.ReadTextureSubresource(resource, (uint)mip, 0);
    }

    private void ReadTextureCubeFaceData(GraphicsTexture? texture, int face, int mip, byte[]? destination)
    {
        if (texture == null)
            throw new InvalidOperationException("D3D11 cubemap readback requires a texture.");
        if (texture.Type != TextureType.TextureCubeMap)
            throw new NotSupportedException("D3D11 GetTextureCubeFaceData only supports cubemap resources.");
        if (face < 0 || face >= 6)
            throw new ArgumentOutOfRangeException(nameof(face));
        if (mip < 0)
            throw new ArgumentOutOfRangeException(nameof(mip));
        if (destination == null)
            throw new InvalidOperationException("D3D11 cubemap readback requires a destination buffer.");
        if (texture.Handle == 0 ||
            !_device.Textures.TryGetValue(texture.Handle, out D3D11TextureResource? resource) ||
            resource.Resource == null)
            throw new InvalidOperationException("D3D11 cubemap readback references a texture that has not been created.");
        if ((uint)mip >= resource.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(mip));

        byte[] source = _device.ReadTextureSubresource(resource, (uint)mip, (uint)face);
        if (destination.Length < source.Length)
            throw new ArgumentException("D3D11 cubemap readback destination is smaller than the requested face mip level.", nameof(destination));
        source.AsSpan().CopyTo(destination);
    }

    // ─────────────────────── Diagnostics & Stream Readers ───────────────────────

    private static void LogDrawDegradationOnce(string what)
    {
        if (s_degradedDraws.TryAdd(what, 0))
            Debug.LogError($"[D3D11] Draw degraded — missing {what}; bound zeros and continuing.");
    }

    private void WarnDrawNoShader()
    {
        if (_warnedDrawNoShader) return;
        _warnedDrawNoShader = true;
        Debug.LogWarning(_currentShader == null
            ? "D3D11 draw skipped: no shader variant is bound."
            : "D3D11 draw skipped: bound shader variant does not carry DXBC bytecode.");
    }

    private void WarnOnce(CommandOpcode op, string message)
    {
        if (_warnedOpcodes.Add(op))
            Debug.LogWarning(message);
    }

    private void SkipOpcode(
        CommandOpcode op,
        ReadOnlySpan<byte> stream,
        ref int pos,
        List<object?> objects,
        TransientStore store)
    {
        WarnOnce(op, $"D3D11CommandTranslator: unhandled opcode {op} (skipped).");

        switch (op)
        {
            case CommandOpcode.CompileShader:
            case CommandOpcode.DisposeShader:
                _ = objects[ReadU16(stream, ref pos)];
                break;
            case CommandOpcode.SetUniformVec3:
                _ = objects[ReadU16(stream, ref pos)];
                pos += Unsafe.SizeOf<Vector.Float3>();
                break;
            case CommandOpcode.SetGlobalBuffer:
                _ = objects[ReadU16(stream, ref pos)];
                _ = objects[ReadU16(stream, ref pos)];
                _ = ReadU32(stream, ref pos);
                break;
            case CommandOpcode.SetUniformMatrixArray:
                _ = objects[ReadU16(stream, ref pos)];
                _ = ReadBlob<Vector.Float4x4>(stream, ref pos, store);
                break;
            case CommandOpcode.SetTextureCompareMode:
                _ = objects[ReadU16(stream, ref pos)];
                _ = ReadU8(stream, ref pos);
                break;
            default:
                if (ComputeCommandLayout.TrySkip(op, stream, ref pos, objects))
                    break;
                throw new InvalidOperationException($"D3D11CommandTranslator: cannot skip unknown opcode {op}.");
        }
    }

    private static CommandOpcode ReadOpcode(ReadOnlySpan<byte> s, ref int pos)
    {
        var v = MemoryMarshal.Read<CommandOpcode>(s.Slice(pos));
        pos += sizeof(ushort);
        return v;
    }

    private static byte ReadU8(ReadOnlySpan<byte> s, ref int pos) { byte v = s[pos]; pos += 1; return v; }
    private static ushort ReadU16(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<ushort>(s.Slice(pos)); pos += sizeof(ushort); return v; }
    private static int ReadI32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<int>(s.Slice(pos)); pos += sizeof(int); return v; }
    private static long ReadI64(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<long>(s.Slice(pos)); pos += sizeof(long); return v; }
    private static uint ReadU32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<uint>(s.Slice(pos)); pos += sizeof(uint); return v; }
    private static float ReadF32(ReadOnlySpan<byte> s, ref int pos) { var v = MemoryMarshal.Read<float>(s.Slice(pos)); pos += sizeof(float); return v; }

    private static T ReadStruct<T>(ReadOnlySpan<byte> s, ref int pos) where T : unmanaged
    {
        var v = MemoryMarshal.Read<T>(s.Slice(pos));
        pos += Unsafe.SizeOf<T>();
        return v;
    }

    private static ReadOnlySpan<T> ReadBlob<T>(ReadOnlySpan<byte> s, ref int pos, TransientStore store) where T : unmanaged
    {
        var r = ReadStruct<TransientStore.Ref>(s, ref pos);
        return store.Read<T>(r);
    }
}
