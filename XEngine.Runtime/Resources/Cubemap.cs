// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Resources;

/// <summary>
/// A six-faced environment <see cref="Texture"/>. Faces are square and indexed 0..5 in GL
/// order: +X, -X, +Y, -Y, +Z, -Z. Supports a full mip chain (used by reflection probes to
/// store a roughness-convolved, GGX-prefiltered environment) and can be rendered into per
/// face and per mip via <see cref="GetFaceTarget"/>.
/// </summary>
public sealed class Cubemap : Texture, ISerializable
{
    private static Cubemap? s_white;
    private static IGraphicsDevice? s_whiteDevice;
    private static Cubemap? s_black;
    private static IGraphicsDevice? s_blackDevice;
    private static Cubemap? s_gray;
    private static IGraphicsDevice? s_grayDevice;

    /// <summary>Shared 4x4 white cubemap fallback, recreated automatically when the graphics device changes.</summary>
    public static Cubemap White => GetOrCreateSolid(ref s_white, ref s_whiteDevice, 1f, 1f, 1f);

    /// <summary>Shared 4x4 black cubemap fallback, recreated automatically when the graphics device changes.</summary>
    public static Cubemap Black => GetOrCreateSolid(ref s_black, ref s_blackDevice, 0f, 0f, 0f);

    /// <summary>Shared 4x4 mid-gray cubemap fallback, recreated automatically when the graphics device changes.</summary>
    public static Cubemap Gray => GetOrCreateSolid(ref s_gray, ref s_grayDevice, 0.5f, 0.5f, 0.5f);

    private static Cubemap GetOrCreateSolid(ref Cubemap? slot, ref IGraphicsDevice? deviceSlot, float r, float g, float b)
    {
        IGraphicsDevice? current = Graphics.Device;
        if (slot != null && !slot.IsDisposed && ReferenceEquals(deviceSlot, current))
            return slot;

        var cube = new Cubemap(4, mipChain: false, TextureImageFormat.Short4);
        var pixels = new Half[4 * 4 * 4];
        Half hr = (Half)r, hg = (Half)g, hb = (Half)b, ha = (Half)1f;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 0] = hr;
            pixels[i + 1] = hg;
            pixels[i + 2] = hb;
            pixels[i + 3] = ha;
        }
        for (int face = 0; face < 6; face++)
            cube.SetFaceData(face, pixels.AsMemory(), 0);
        slot = cube;
        deviceSlot = current;
        return cube;
    }

    private uint _size;
    private int _mipLevels;
    private byte[]?[]? _importedFaceBytes;

    /// <summary>Edge length of each (square) face, in texels.</summary>
    public uint Size { get { EnsureNotDisposed(); return _size; } private set => _size = value; }

    /// <summary>Number of mip levels allocated (1 when no chain).</summary>
    public int MipLevels { get { EnsureNotDisposed(); return _mipLevels; } private set => _mipLevels = value; }

    // Render-target framebuffers are created lazily per (face, mip) and reused.
    private readonly Dictionary<int, GraphicsFrameBuffer> _faceTargets = new();
    // Shared depth buffer for capture (scene rendering into a face needs a depth test).
    private Texture2D? _captureDepth;

    public Cubemap() : base(TextureType.TextureCubeMap, TextureImageFormat.Short4) { }

    /// <summary>
    /// Creates a cubemap with empty storage for all six faces.
    /// </summary>
    /// <param name="size">Edge length of each face.</param>
    /// <param name="mipChain">Allocate a full mip chain (for prefiltered roughness levels).</param>
    /// <param name="imageFormat">Texel format. Defaults to RGBA16F (Short4) for HDR.</param>
    public Cubemap(uint size, bool mipChain = false, TextureImageFormat imageFormat = TextureImageFormat.Short4)
        : base(TextureType.TextureCubeMap, imageFormat)
    {
        Recreate(size, mipChain);
    }

    /// <summary>Allocates (or reallocates) all six faces and mip levels, discarding contents.</summary>
    public unsafe void Recreate(uint size, bool mipChain)
    {
        EnsureNotDisposed();
        ValidateSize(size);

        Size = size;
        MipLevels = mipChain ? MipCountFor(size) : 1;
        _importedFaceBytes = null;

        for (int face = 0; face < 6; face++)
            for (int mip = 0; mip < MipLevels; mip++)
                Graphics.TexImageCubeFace(Handle, face, mip, MipSize(mip), (void*)0);

        TextureMin min = MipLevels > 1 ? TextureMin.LinearMipmapLinear : TextureMin.Linear;
        Graphics.SetTextureFilters(Handle, min, TextureMag.Linear);
        MinFilter = min;
        MagFilter = TextureMag.Linear;
        SetWrapModes(TextureWrap.ClampToEdge);
    }

    public uint MipSize(int mip) { EnsureNotDisposed(); return Math.Max(1u, Size >> mip); }

    private static int MipCountFor(uint size)
    {
        int levels = 1;
        while (size > 1) { size >>= 1; levels++; }
        return levels;
    }

    public void SetWrapModes(TextureWrap wrap)
    {
        EnsureNotDisposed();
        Graphics.SetWrapS(Handle, wrap);
        Graphics.SetWrapT(Handle, wrap);
        Graphics.SetWrapR(Handle, wrap);
        WrapMode = wrap;
    }

    /// <summary>Bytes per texel for this cubemap's format.</summary>
    public int BytesPerPixel()
    {
        EnsureNotDisposed();
        switch (ImageFormat)
        {
            case TextureImageFormat.Color4b: return 4;
            case TextureImageFormat.Byte:
            case TextureImageFormat.R8Unorm: return 1;
            case TextureImageFormat.Float: return 4;
            case TextureImageFormat.Float2: return 8;
            case TextureImageFormat.Float3: return 12;
            case TextureImageFormat.Float4: return 16;
            case TextureImageFormat.Short:
            case TextureImageFormat.UnsignedShort: return 2;
            case TextureImageFormat.Short2:
            case TextureImageFormat.UnsignedShort2: return 4;
            case TextureImageFormat.Short3:
            case TextureImageFormat.UnsignedShort3: return 6;
            case TextureImageFormat.Short4:
            case TextureImageFormat.UnsignedShort4: return 8;
            default: return 4;
        }
    }

    /// <summary>Total bytes for one face at the given mip level.</summary>
    public int FaceByteSize(int mip)
    {
        EnsureNotDisposed();
        uint s = MipSize(mip);
        return (int)(s * s) * BytesPerPixel();
    }

    /// <summary>Upload pixel data into one face's mip level.</summary>
    public unsafe void SetFaceData<T>(int face, Memory<T> data, int mip = 0) where T : unmanaged
    {
        EnsureNotDisposed();
        fixed (void* ptr = data.Span)
            Graphics.TexImageCubeFace(Handle, face, mip, MipSize(mip), ptr);
    }

    /// <summary>Cache known-good import-time face bytes so first cache serialization never reads zeros on async/headless devices.</summary>
    internal void CacheImportedFaceBytes(int face, int mip, byte[] bytes)
    {
        if ((uint)face >= 6 || (uint)mip >= (uint)MipLevels)
            return;
        _importedFaceBytes ??= new byte[6 * MipLevels][];
        _importedFaceBytes[face * MipLevels + mip] = bytes;
    }

    /// <summary>Read back one face's mip level into <paramref name="destination"/>.
    /// Blocks until the GPU read completes.</summary>
    public void GetFaceData(int face, byte[] destination, int mip = 0)
    {
        EnsureNotDisposed();
        Graphics.GetTexImageCubeFace(Handle, face, mip, destination);
    }

    /// <summary>A framebuffer that renders into one face at one mip level. With
    /// <paramref name="withDepth"/> it also attaches a shared depth buffer (sized to the
    /// full face) so scene geometry can depth-test during capture. Cached and reused;
    /// disposed with the cubemap.</summary>
    public GraphicsFrameBuffer GetFaceTarget(int face, int mip, bool withDepth = false)
    {
        EnsureNotDisposed();
        int key = (face * 64 + mip) * 2 + (withDepth ? 1 : 0);
        if (_faceTargets.TryGetValue(key, out var fb) && !fb.IsDisposed)
            return fb;

        uint s = MipSize(mip);

        GraphicsFrameBuffer.Attachment[] attachments;
        var color = new GraphicsFrameBuffer.Attachment
        {
            Texture = Handle,
            IsDepth = false,
            IsCubeFace = true,
            CubeFace = face,
            MipLevel = mip,
        };

        if (withDepth)
        {
            _captureDepth ??= new Texture2D(Size, Size, false, TextureImageFormat.Depth24f);
            attachments =
            [
                color,
                new GraphicsFrameBuffer.Attachment { Texture = _captureDepth.Handle, IsDepth = true },
            ];
        }
        else
        {
            attachments = [color];
        }

        fb = Graphics.CreateFramebuffer(attachments, s, s);
        _faceTargets[key] = fb;
        return fb;
    }

    public override void OnDispose()
    {
        foreach (var fb in _faceTargets.Values)
            fb?.Dispose();
        _faceTargets.Clear();
        _captureDepth?.Dispose();
        _captureDepth = null;
        base.OnDispose();
    }

    private static void ValidateSize(uint size)
    {
        if (size <= 0 || size > Graphics.MaxCubeMapTextureSize)
            throw new ArgumentOutOfRangeException(nameof(size), size, "Cubemap face size must be in (0, MaxCubeMapTextureSize].");
    }

    public void Serialize(ref EchoObject compoundTag, SerializationContext ctx)
    {
        compoundTag.Add("Size", new(Size));
        compoundTag.Add("MipLevels", new(MipLevels));
        compoundTag.Add("ImageFormat", new((int)ImageFormat));
        compoundTag.Add("MinFilter", new((int)MinFilter));
        compoundTag.Add("MagFilter", new((int)MagFilter));
        compoundTag.Add("Wrap", new((int)WrapMode));

        EchoObject faces = EchoObject.NewList();
        byte[]?[]? cached = _importedFaceBytes;
        for (int face = 0; face < 6; face++)
        {
            for (int mip = 0; mip < MipLevels; mip++)
            {
                int expected = FaceByteSize(mip);
                int idx = face * MipLevels + mip;
                byte[] dest;
                if (cached != null && idx < cached.Length && cached[idx] is { Length: > 0 } cachedBytes && cachedBytes.Length == expected)
                {
                    dest = cachedBytes;
                }
                else
                {
                    dest = new byte[expected];
                    Graphics.GetTexImageCubeFace(Handle, face, mip, dest);
                }
                faces.ListAdd(new(dest));
            }
        }
        _importedFaceBytes = null;
        compoundTag.Add("Faces", faces);
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        uint size = value["Size"].UIntValue;
        int mipLevels = value["MipLevels"].IntValue;
        TextureImageFormat imageFormat = (TextureImageFormat)value["ImageFormat"].IntValue;
        var minFilter = (TextureMin)value["MinFilter"].IntValue;
        var magFilter = (TextureMag)value["MagFilter"].IntValue;
        var wrap = (TextureWrap)value["Wrap"].IntValue;

        Type[] param = [typeof(uint), typeof(bool), typeof(TextureImageFormat)];
        object[] values = [size, mipLevels > 1, imageFormat];
        typeof(Cubemap).GetConstructor(param)!.Invoke(this, values);

        EchoObject faces = value["Faces"];
        int idx = 0;
        for (int face = 0; face < 6; face++)
        {
            for (int mip = 0; mip < MipLevels && idx < faces.Count; mip++, idx++)
            {
                byte[] data = faces[idx].ByteArrayValue;
                SetFaceData(face, new Memory<byte>(data), mip);
            }
        }

        SetTextureFilters(minFilter, magFilter);
        SetWrapModes(wrap);
    }
}
