// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using StbImageSharp;

using XEngine.Echo;
using XEngine.Runtime.Rendering;

namespace XEngine.Runtime.Resources;

/// <summary>How an imported image supplies the texture alpha channel.</summary>
public enum TextureAlphaSource
{
    /// <summary>Ignore source alpha and make every pixel opaque.</summary>
    None = 0,

    /// <summary>Keep the alpha channel supplied by the source image.</summary>
    FromInput = 1,

    /// <summary>Replace alpha with the un-gamma-corrected RGB average.</summary>
    FromGrayScale = 2,
}

/// <summary>
/// A <see cref="Texture"/> whose image has two dimensions and support for multisampling.
/// </summary>
public sealed class Texture2D : Texture, ISerializable
{
    private uint _width;
    private uint _height;
    internal volatile TextureUpload? PendingUpload;
    internal WorldTexturePages? WorldPages { get; private set; }

    /// <summary>Full authored resolution of streamed world maps. Width and Height describe
    /// the permanently available image, including when no camera has requested detail.</summary>
    public uint SourceWidth => WorldPages?.SourceWidth ?? Width;
    public uint SourceHeight => WorldPages?.SourceHeight ?? Height;
    public int DetailPageCount => WorldPages?.Archive.Count ?? 0;
    internal bool UploadComplete => PendingUpload == null;
    internal void CompleteUpload() => PendingUpload?.Complete();

    public override void OnDispose()
    {
        PendingUpload?.ReleasePixels();
        base.OnDispose();
    }

    /// <summary>Known-good pixel bytes captured at import time (FromImage). Preferred over the
    /// GPU readback in <see cref="Serialize"/> for the first cache write — the async render-thread
    /// readback can silently return zeros, which would poison the cache for every subsequent load
    /// (the "all textures are black" root cause). Cleared after first serialization.</summary>
    internal byte[]? _importedPixels;

    /// <summary>The width of this <see cref="Texture2D"/>.</summary>
    public uint Width { get { EnsureNotDisposed(); return _width; } private set => _width = value; }

    /// <summary>The height of this <see cref="Texture2D"/>.</summary>
    public uint Height { get { EnsureNotDisposed(); return _height; } private set => _height = value; }

    /// <summary>
    /// Authored color space of the source pixels: <c>true</c> = sRGB color art (the default),
    /// <c>false</c> = linear data (normal maps, masks, lightmaps). Sampling decodes RGB only when
    /// <see cref="Texture.ImageFormat"/> is an sRGB format. Legacy UNORM textures retain their
    /// shader-side decoding contract.
    /// </summary>
    public bool Srgb { get; set; } = true;

    /// <summary>
    /// Runtime-only hint for UI compositors (<c>UI.shader</c>): when true (e.g. an offscreen
    /// preview RenderTexture already cleared to an opaque backdrop), composite the texture's RGB
    /// as opaque (<c>alpha = 1</c>) instead of premultiplying by framebuffer alpha lowered by
    /// transparent scene draws.
    /// </summary>
    public bool IgnoreAlphaInUi { get; set; }

    public Texture2D() : base(TextureType.Texture2D, TextureImageFormat.Color4b) { }

    /// <summary>
    /// Creates a <see cref="Texture2D"/> with the desired parameters but no image data.
    /// </summary>
    /// <param name="width">The width of the <see cref="Texture2D"/>.</param>
    /// <param name="height">The height of the <see cref="Texture2D"/>.</param>
    /// <param name="generateMipmaps">Whether to generate mipmaps for this <see cref="Texture2D"/>.</param>
    /// <param name="imageFormat">The image format for this <see cref="Texture2D"/>.</param>
    public Texture2D(uint width, uint height, bool generateMipmaps = false, TextureImageFormat imageFormat = TextureImageFormat.Color4b)
        : this(width, height, generateMipmaps, imageFormat, 1)
    {
    }

    /// <param name="sampleCount">
    /// Multisample count (1 = single-sample). Above 1 this becomes a render-target-only attachment:
    /// it has no mip chain, cannot be uploaded to or sampled, and must be resolved into a
    /// single-sample texture before anything reads it.
    /// </param>
    public Texture2D(uint width, uint height, bool generateMipmaps, TextureImageFormat imageFormat, uint sampleCount)
        : this(width, height, generateMipmaps, imageFormat, sampleCount, false)
    {
    }

    /// <summary>
    /// Creates a <see cref="Texture2D"/> with optional storage-image / UAV random-write support
    /// (<c>RWTexture2D</c>) for compute and ray-tracing shaders.
    /// </summary>
    public Texture2D(uint width, uint height, bool generateMipmaps, TextureImageFormat imageFormat, uint sampleCount, bool enableRandomWrite)
        : base(TextureType.Texture2D, imageFormat, sampleCount, enableRandomWrite)
    {
        if (sampleCount > 1 && generateMipmaps)
            throw new ArgumentException("Multisample textures cannot be mipmapped.", nameof(generateMipmaps));

        RecreateImage(width, height); //This also binds the texture

        if (generateMipmaps)
            GenerateMipmaps();

        // Sampler state is meaningless for a multisample attachment and some backends reject it.
        if (sampleCount == 1)
            Graphics.SetTextureFilters(Handle, IsMipmapped ? DefaultMipmapMinFilter : DefaultMinFilter, DefaultMagFilter);
        MinFilter = IsMipmapped ? DefaultMipmapMinFilter : DefaultMinFilter;
        MagFilter = DefaultMagFilter;
    }

    // Streaming code supplies every mip in block rows. Reserve the whole
    // chain before the first upload, keeping it private until completion.
    internal Texture2D(uint width, uint height, TextureImageFormat format, uint levels)
        : base(TextureType.Texture2D, format)
    {
        if (!Texture.IsCompressedFormat(format) || levels == 0)
            throw new ArgumentException("A precomputed texture chain requires compressed mip levels.");
        Handle.MipLevelsHint = levels;
        IsMipmapped = levels > 1;
        RecreateImage(width, height);
    }

    /// <summary>True when this texture supports unordered-access writes (<c>RWTexture2D</c>) in compute/ray-tracing shaders.</summary>
    public bool EnableRandomWrite => Handle.EnableRandomWrite;

    /// <summary>
    /// Reads CPU-accessible raw pixel bytes into <paramref name="destination"/>. Prefers cached
    /// import-time pixels when available (works even in headless environments without a GPU device),
    /// otherwise falls back to GPU readback.
    /// </summary>
    public bool TryGetRawPixels(Span<byte> destination)
    {
        EnsureNotDisposed();
        int expected = GetSize();
        if (destination.Length < expected)
            return false;

        if (_importedPixels is { Length: > 0 } imported && imported.Length == expected)
        {
            imported.AsSpan().CopyTo(destination);
            return true;
        }

        if (Graphics.IsHeadless)
            return false;

        unsafe
        {
            fixed (byte* ptr = destination)
                GetDataPtr(ptr);
        }
        return true;
    }

    /// <summary>
    /// Returns a copy of the texture's raw pixel bytes (prefers import-time pixels when present).
    /// </summary>
    public byte[] GetRawPixelDataCopy()
    {
        EnsureNotDisposed();
        int expected = GetSize();
        byte[] copy = new byte[expected];
        if (!TryGetRawPixels(copy))
            return Array.Empty<byte>();
        return copy;
    }

    private unsafe void SyncImportedPixelsOnWrite(void* ptr, int rectX, int rectY, uint rectWidth, uint rectHeight)
    {
        if (_importedPixels == null)
            return;

        int expected = GetSize();
        if (_importedPixels.Length != expected || expected == 0 || Width == 0 || Height == 0)
        {
            _importedPixels = null;
            return;
        }

        int bpp = expected / checked((int)(Width * Height));
        if (bpp <= 0 || checked((long)bpp * Width * Height) != expected)
        {
            _importedPixels = null;
            return;
        }

        int rowBytes = checked((int)rectWidth * bpp);
        int stride = checked((int)Width * bpp);
        byte* src = (byte*)ptr;
        fixed (byte* dstBase = _importedPixels)
        {
            if (rectX == 0 && rectY == 0 && rectWidth == Width && rectHeight == Height)
            {
                Buffer.MemoryCopy(src, dstBase, expected, expected);
            }
            else
            {
                for (uint y = 0; y < rectHeight; y++)
                {
                    byte* dstRow = dstBase + ((rectY + (int)y) * stride) + (rectX * bpp);
                    byte* srcRow = src + (y * rowBytes);
                    Buffer.MemoryCopy(srcRow, dstRow, rowBytes, rowBytes);
                }
            }
        }
    }

    /// <summary>
    /// Sets the data of an area of the <see cref="Texture2D"/>.
    /// </summary>
    /// <param name="ptr">The pointer from which the pixel data will be read.</param>
    /// <param name="rectX">The X coordinate of the first pixel to write.</param>
    /// <param name="rectY">The Y coordinate of the first pixel to write.</param>
    /// <param name="rectWidth">The width of the rectangle of pixels to write.</param>
    /// <param name="rectHeight">The height of the rectangle of pixels to write.</param>
    public unsafe void SetDataPtr(void* ptr, int rectX, int rectY, uint rectWidth, uint rectHeight)
    {
        EnsureNotDisposed();
        ValidateRectOperation(rectX, rectY, rectWidth, rectHeight);

        SyncImportedPixelsOnWrite(ptr, rectX, rectY, rectWidth, rectHeight);
        if (!Graphics.IsHeadless)
            Graphics.TexSubImage2D(Handle, 0, rectX, rectY, rectWidth, rectHeight, ptr);
    }

    /// <summary>
    /// Sets the data of an area of the <see cref="Texture2D"/>.
    /// </summary>
    /// <typeparam name="T">A struct with the same format as this <see cref="Texture2D"/>'s pixels.</typeparam>
    /// <param name="data">A <see cref="Memory{T}"/> containing the new pixel data.</param>
    /// <param name="rectX">The X coordinate of the first pixel to write.</param>
    /// <param name="rectY">The Y coordinate of the first pixel to write.</param>
    /// <param name="rectWidth">The width of the rectangle of pixels to write.</param>
    /// <param name="rectHeight">The height of the rectangle of pixels to write.</param>
    public unsafe void SetData<T>(Memory<T> data, int rectX, int rectY, uint rectWidth, uint rectHeight) where T : unmanaged
    {
        EnsureNotDisposed();
        ValidateRectOperation(rectX, rectY, rectWidth, rectHeight);
        if (data.Length < rectWidth * rectHeight)
            throw new ArgumentException("Not enough pixel data", nameof(data));

        fixed (void* ptr = data.Span)
        {
            SyncImportedPixelsOnWrite(ptr, rectX, rectY, rectWidth, rectHeight);
            if (!Graphics.IsHeadless)
                Graphics.TexSubImage2D(Handle, 0, rectX, rectY, rectWidth, rectHeight, ptr);
        }
    }

    /// <summary>
    /// Sets the data of the entire <see cref="Texture2D"/>.
    /// </summary>
    /// <typeparam name="T">A struct with the same format as this <see cref="Texture2D"/>'s pixels.</typeparam>
    /// <param name="data">A <see cref="ReadOnlySpan{T}"/> containing the new pixel data.</param>
    public void SetData<T>(Memory<T> data) where T : unmanaged
    {
        EnsureNotDisposed();
        SetData(data, 0, 0, Width, Height);
    }

    /// <summary>
    /// Gets the data of the entire <see cref="Texture2D"/>.
    /// </summary>
    /// <param name="ptr">The pointer to which the pixel data will be written.</param>
    public unsafe void GetDataPtr(void* ptr)
    {
        EnsureNotDisposed();
        Graphics.GetTexImage(Handle, 0, ptr);
    }

    /// <summary>
    /// Gets the data of the entire <see cref="Texture2D"/>.
    /// </summary>
    /// <typeparam name="T">A struct with the same format as this <see cref="Texture2D"/>'s pixels.</typeparam>
    /// <param name="data">A <see cref="Span{T}"/> in which to write the pixel data.</param>
    public unsafe void GetData<T>(Memory<T> data) where T : unmanaged
    {
        EnsureNotDisposed();
        if (data.Length < Width * Height)
            throw new ArgumentException("Insufficient space to store the requested pixel data", nameof(data));

        fixed (void* ptr = data.Span)
            Graphics.GetTexImage(Handle, 0, ptr);
    }

    /// <summary>
    /// Gets the data of one mipmap level: the full image at level 0, each higher level half the size of
    /// the one before, down to a single texel. The level's size is the texture's with its sides shifted
    /// right by the level.
    /// </summary>
    /// <typeparam name="T">A struct with the same format as this <see cref="Texture2D"/>'s pixels.</typeparam>
    /// <param name="data">A <see cref="Memory{T}"/> in which to write the level's pixel data.</param>
    /// <param name="mipLevel">The mipmap level to read, 0 for the full image.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mipLevel"/> is negative or beyond
    /// the texture's last level.</exception>
    public unsafe void GetData<T>(Memory<T> data, int mipLevel) where T : unmanaged
    {
        EnsureNotDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(mipLevel);
        uint size = Math.Max(Width, Height);
        if (mipLevel >= System.Numerics.BitOperations.Log2(size) + 1)
            throw new ArgumentOutOfRangeException(nameof(mipLevel), mipLevel, "The mipmap level is beyond the texture's last level.");

        fixed (void* ptr = data.Span)
            Graphics.GetTexImage(Handle, mipLevel, ptr);
    }

    public int GetSize()
    {
        EnsureNotDisposed();
        if (Texture.IsCompressedFormat(ImageFormat))
            return Texture.GetDataSize(ImageFormat, Width, Height);
        int size = (int)Width * (int)Height;
        switch (ImageFormat)
        {
            case TextureImageFormat.UnsignedInt:
            case TextureImageFormat.Int:
            case TextureImageFormat.Float:
                return size * 4;
            case TextureImageFormat.UnsignedInt2:
            case TextureImageFormat.Int2:
            case TextureImageFormat.Float2:
                return size * 4 * 2;
            case TextureImageFormat.UnsignedInt3:
            case TextureImageFormat.Int3:
            case TextureImageFormat.Float3:
                return size * 4 * 3;
            case TextureImageFormat.UnsignedInt4:
            case TextureImageFormat.Int4:
            case TextureImageFormat.Float4:
                return size * 4 * 4;
            case TextureImageFormat.Depth16f:
                return size * 2;
            case TextureImageFormat.Depth24f:
                return size * 3;
            case TextureImageFormat.Depth32f:
                return size * 4;

            case TextureImageFormat.Short:
            case TextureImageFormat.UnsignedShort:
                return size * 1 * 2;
            case TextureImageFormat.Short2:
            case TextureImageFormat.UnsignedShort2:
                return size * 2 * 2;
            case TextureImageFormat.Short3:
            case TextureImageFormat.UnsignedShort3:
                return size * 3 * 2;
            case TextureImageFormat.Short4:
            case TextureImageFormat.UnsignedShort4:
                return size * 4 * 2;

            default: return size * 4;
        }
    }

    /// <summary>
    /// Sets the texture coordinate wrapping modes for when a texture is sampled outside the [0, 1] range.
    /// </summary>
    /// <param name="sWrapMode">The wrap mode for the S (or texture-X) coordinate.</param>
    /// <param name="tWrapMode">The wrap mode for the T (or texture-Y) coordinate.</param>
    public void SetWrapModes(TextureWrap sWrapMode, TextureWrap tWrapMode)
    {
        EnsureNotDisposed();
        Graphics.SetWrapS(Handle, sWrapMode);
        Graphics.SetWrapT(Handle, tWrapMode);
        WrapMode = sWrapMode;
    }

    /// <summary>
    /// Enable hardware depth-comparison sampling on this (depth) texture, so a
    /// <c>sampler2DShadow</c> uniform performs the depth test in fixed-function hardware.
    /// Pair with LINEAR filtering for free 2x2 PCF.
    /// </summary>
    public void SetDepthCompareMode(bool enabled) { EnsureNotDisposed(); Graphics.SetTextureCompareMode(Handle, enabled); }

    /// <summary>
    /// Recreates this <see cref="Texture2D"/>'s image with a new size,
    /// resizing the <see cref="Texture2D"/> but losing the image data.
    /// </summary>
    /// <param name="width">The new width for the <see cref="Texture2D"/>.</param>
    /// <param name="height">The new height for the <see cref="Texture2D"/>.</param>
    public unsafe void RecreateImage(uint width, uint height)
    {
        EnsureNotDisposed();
        ValidateTextureSize(width, height);

        Width = width;
        Height = height;

        Graphics.TexImage2D(Handle, 0, Width, Height, 0, (void*)0);
    }

    private void ValidateTextureSize(uint width, uint height)
    {
        if (width <= 0 || width > Graphics.MaxTextureSize)
            throw new ArgumentOutOfRangeException(nameof(width), width, nameof(width) + " must be in the range (0, " + nameof(Graphics.MaxTextureSize) + "]");

        if (height <= 0 || height > Graphics.MaxTextureSize)
            throw new ArgumentOutOfRangeException(nameof(height), height, nameof(height) + " must be in the range (0, " + nameof(Graphics.MaxTextureSize) + "]");
    }

    private void ValidateRectOperation(int rectX, int rectY, uint rectWidth, uint rectHeight)
    {
        if (rectX < 0 || rectX >= Width)
            throw new ArgumentOutOfRangeException(nameof(rectX), rectX, nameof(rectX) + " must be in the range [0, " + nameof(Width) + ")");

        if (rectY < 0 || rectY >= Height)
            throw new ArgumentOutOfRangeException(nameof(rectY), rectY, nameof(rectY) + " must be in the range [0, " + nameof(Height) + ")");

        if (rectWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(rectWidth), rectWidth, nameof(rectWidth) + " must be greater than 0");

        if (rectHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(rectHeight), rectHeight, nameof(rectHeight) + "must be greater than 0");

        if (rectWidth > Width - rectX || rectHeight > Height - rectY)
            throw new ArgumentOutOfRangeException("Specified area is outside of the texture's storage");
    }

    public void Serialize(ref EchoObject compoundTag, SerializationContext ctx)
    {
        if (WorldPages != null) compoundTag.Add("TexturePages", new(WorldPages.Directory));
        compoundTag.Add("Width", new(Width));
        compoundTag.Add("Height", new(Height));
        compoundTag.Add("IsMipMapped", new(IsMipmapped));
        compoundTag.Add("ImageFormat", new((int)ImageFormat));
        compoundTag.Add("MinFilter", new((int)MinFilter));
        compoundTag.Add("MagFilter", new((int)MagFilter));
        compoundTag.Add("Wrap", new((int)WrapMode));
        WriteSamplerParameters(compoundTag);
        compoundTag.Add("Srgb", new(Srgb));
        if (Texture.IsCompressedFormat(ImageFormat))
            throw new InvalidOperationException("Compressed textures must be serialized from their source payload.");
        byte[] data;
        if (_importedPixels is { Length: > 0 } imported && imported.Length == GetSize())
        {
            // Prefer the known-good import-time pixels: the GPU readback below can silently
            // return zeros on the async render-thread path, which would poison the cache for
            // every subsequent load. After the first cache write, clear so a later explicit
            // Serialize (user save) reflects any runtime GPU changes.
            data = imported;
            _importedPixels = null;
        }
        else
        {
            data = new byte[GetSize()];
            GetData<byte>(data);
        }
        compoundTag.Add("Data", new(data));
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        Width = value["Width"].UIntValue;
        Height = value["Height"].UIntValue;
        bool isMipMapped = value["IsMipMapped"].BoolValue;
        TextureImageFormat imageFormat = (TextureImageFormat)value["ImageFormat"].IntValue;
        var MinFilter = (TextureMin)value["MinFilter"].IntValue;
        var MagFilter = (TextureMag)value["MagFilter"].IntValue;
        var Wrap = (TextureWrap)value["Wrap"].IntValue;
        // Older caches predate the flag; absence means sRGB (color art is the overwhelmingly
        // common case and matches the previous implicit behavior).
        bool srgb = !value.TryGet("Srgb", out EchoObject? srgbTag) || srgbTag.BoolValue;
        bool compressed = Texture.IsCompressedFormat(imageFormat);
        int compressedMipCount = compressed && value.TryGet("MipCount", out EchoObject? mipCountValue)
            ? mipCountValue!.IntValue
            : 1;
        if (compressed && (compressedMipCount <= 0 || compressedMipCount > 32))
            throw new InvalidDataException($"Compressed texture mip count {compressedMipCount} is outside the supported range.");

        Type[] param = new[] { typeof(uint), typeof(uint), typeof(bool), typeof(TextureImageFormat) };
        // Delay generation until the final row has been submitted. Compressed mips are supplied in full.
        object[] values = new object[] { Width, Height, false, imageFormat };
        typeof(Texture2D).GetConstructor(param).Invoke(this, values);
        Srgb = srgb;
        WorldPages = value.TryGet("TexturePages", out var directory)
            ? new WorldTexturePages(directory.ByteArrayValue, this)
            : null;

        byte[] data = value["Data"].ByteArrayValue;
        Memory<byte> memory = data;
        byte[]? rented = null;
        if (compressed)
        {
            IsMipmapped = isMipMapped || compressedMipCount > 1;
            if (compressedMipCount > 1)
            {
                Handle.MipLevelsHint = checked((uint)compressedMipCount);
                RecreateImage(Width, Height);
            }

            int offset = 0;
            uint mipWidth = Width;
            uint mipHeight = Height;
            for (int mip = 0; mip < compressedMipCount; mip++)
            {
                int expected = Texture.GetDataSize(imageFormat, mipWidth, mipHeight);
                if (memory.Length - offset < expected)
                    throw new InvalidDataException($"Compressed texture mip {mip} expected {expected} bytes, payload has {memory.Length - offset}.");
                offset += expected;
                mipWidth = Math.Max(1u, mipWidth >> 1);
                mipHeight = Math.Max(1u, mipHeight >> 1);
            }
            if (offset != memory.Length)
                throw new InvalidDataException($"Compressed texture payload has {memory.Length - offset} trailing bytes after {compressedMipCount} mip levels.");
        }
        else
        {
            if (value.TryGet("DataEncoding", out EchoObject? encodingTag) &&
                encodingTag != null &&
                !string.IsNullOrEmpty(encodingTag.StringValue))
            {
                memory = DecodeEncodedPixels(
                    encodingTag.StringValue,
                    data,
                    Width,
                    Height,
                    imageFormat,
                    GetSize(),
                    out rented);
            }
            int expected = Texture.GetDataSize(imageFormat, Width, Height);
            if (memory.Length < expected)
                throw new InvalidDataException($"Texture expected {expected} bytes, payload has {memory.Length}.");
            memory = memory[..expected]; // Some old single-channel caches have trailing padding.
        }

        if (!compressed && Graphics.IsHeadless)
            _importedPixels = memory.ToArray();

        try
        {
            SetWrapModes(Wrap, Wrap);
            ReadSamplerParameters(value);
            var upload = new TextureUpload(this, memory, compressed ? compressedMipCount : 0,
                isMipMapped, MinFilter, MagFilter, rented);
            PendingUpload = upload;
            rented = null; // ownership has passed to the upload
            if (AssetLoader.IsStreaming) upload.Enqueue();
            else upload.Complete();
        }
        finally
        {
            if (rented != null) PngTextureDecoder.Return(rented);
        }
    }

    #region ImageMagick integration

    /// <summary>
    /// Applies an import-time alpha policy to an RGBA8 pixel buffer. RGB bytes are never changed;
    /// grayscale conversion uses the source 8-bit values directly and does not apply sRGB gamma.
    /// </summary>
    /// <param name="rgbaPixels">Packed RGBA8 pixels.</param>
    /// <param name="source">The alpha policy to apply.</param>
    /// <exception cref="ArgumentException">The buffer does not contain complete RGBA pixels.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The policy is not defined.</exception>
    public static void ApplyAlphaSourceToPixels(Span<byte> rgbaPixels, TextureAlphaSource source)
    {
        if ((rgbaPixels.Length & 3) != 0)
            throw new ArgumentException("RGBA pixel data must contain a whole number of pixels.", nameof(rgbaPixels));

        switch (source)
        {
            case TextureAlphaSource.FromInput:
                return;
            case TextureAlphaSource.None:
                for (int i = 3; i < rgbaPixels.Length; i += 4)
                    rgbaPixels[i] = byte.MaxValue;
                return;
            case TextureAlphaSource.FromGrayScale:
                for (int i = 0; i < rgbaPixels.Length; i += 4)
                    rgbaPixels[i + 3] = (byte)((rgbaPixels[i] + rgbaPixels[i + 1] + rgbaPixels[i + 2]) / 3);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(source), source, "Unknown texture alpha source.");
        }
    }

    /// <summary>
    /// "Alpha is transparency" processing: spreads the colour of texels that are not fully transparent
    /// into the fully transparent ones around them, <paramref name="passes"/> texel steps wide. In each
    /// step a fully transparent texel takes the average colour of the four-neighbourhood texels that
    /// carried a colour at the step's start; alpha is not touched. The colour under invisible texels is
    /// usually black or white, and filtering and mipmaps would otherwise drag it to the edge of the
    /// visible shape.
    /// </summary>
    /// <param name="rgbaPixels">Packed RGBA8 pixels, changed in place.</param>
    /// <param name="width">The image width in texels.</param>
    /// <param name="height">The image height in texels.</param>
    /// <param name="passes">How many texel steps the colour may spread.</param>
    /// <exception cref="ArgumentException">The buffer does not hold exactly <paramref name="width"/> ×
    /// <paramref name="height"/> pixels.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="passes"/> is negative.</exception>
    public static unsafe void DilateColorIntoTransparentTexels(Span<byte> rgbaPixels, uint width, uint height, int passes = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(passes);
        long count = (long)width * height;
        if (rgbaPixels.Length != count * 4)
            throw new ArgumentException("RGBA pixel data must hold exactly width x height pixels.", nameof(rgbaPixels));

        // A texel carries a colour when it is not fully transparent or has taken one in an earlier step;
        // "reached" adds the ones this step gave one to, so a step reads the step before it.
        ulong[] carries = new ulong[(count + 63) >> 6];
        ulong[] reached = new ulong[carries.Length];
        for (long i = 0; i < count; i++)
            if (rgbaPixels[(int)(i * 4) + 3] != 0) carries[i >> 6] |= 1UL << (int)(i & 63);
        Array.Copy(carries, reached, carries.Length);

        fixed (byte* pixels = rgbaPixels)
        {
            for (int pass = 0; pass < passes; pass++)
            {
                bool changed = false;
                for (uint y = 0; y < height; y++)
                    for (uint x = 0; x < width; x++)
                    {
                        long i = (long)y * width + x;
                        if (Carries(reached, i)) continue;

                        int red = 0, green = 0, blue = 0, neighbours = 0;
                        if (x > 0 && Carries(carries, i - 1)) { byte* n = pixels + (i - 1) * 4; red += n[0]; green += n[1]; blue += n[2]; neighbours++; }
                        if (x + 1 < width && Carries(carries, i + 1)) { byte* n = pixels + (i + 1) * 4; red += n[0]; green += n[1]; blue += n[2]; neighbours++; }
                        if (y > 0 && Carries(carries, i - width)) { byte* n = pixels + (i - width) * 4; red += n[0]; green += n[1]; blue += n[2]; neighbours++; }
                        if (y + 1 < height && Carries(carries, i + width)) { byte* n = pixels + (i + width) * 4; red += n[0]; green += n[1]; blue += n[2]; neighbours++; }
                        if (neighbours == 0) continue;

                        byte* texel = pixels + i * 4;
                        texel[0] = (byte)((red + neighbours / 2) / neighbours);
                        texel[1] = (byte)((green + neighbours / 2) / neighbours);
                        texel[2] = (byte)((blue + neighbours / 2) / neighbours);
                        reached[i >> 6] |= 1UL << (int)(i & 63);
                        changed = true;
                    }
                if (!changed) return;
                Array.Copy(reached, carries, carries.Length);
            }
        }

        static bool Carries(ulong[] texels, long index) => (texels[index >> 6] & (1UL << (int)(index & 63))) != 0;
    }

    private static void ValidateAlphaSource(TextureAlphaSource source)
    {
        if (source != TextureAlphaSource.None
            && source != TextureAlphaSource.FromInput
            && source != TextureAlphaSource.FromGrayScale)
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "Unknown texture alpha source.");
        }
    }

    /// <summary>
    /// Creates a <see cref="Texture2D"/> from packed 8-bit RGBA pixels.
    /// </summary>
    /// <param name="rgbaPixels">Packed RGBA8 pixels (length must be <c>width * height * 4</c>).</param>
    /// <param name="width">Image width in pixels.</param>
    /// <param name="height">Image height in pixels.</param>
    /// <param name="generateMipmaps">Whether to generate mipmaps.</param>
    /// <param name="srgbSampling">Whether GPU sampling decodes sRGB to linear.</param>
    /// <param name="alphaSource">Alpha channel policy applied before upload.</param>
    /// <param name="flipY">Whether to flip pixel rows vertically before upload.</param>
    public static Texture2D FromRgbaPixels(
        byte[] rgbaPixels,
        uint width,
        uint height,
        bool generateMipmaps = false,
        bool srgbSampling = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput,
        bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(rgbaPixels);
        if (width == 0 || height == 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions must be positive.");
        int expectedLength = checked((int)(width * height * 4));
        if (rgbaPixels.Length != expectedLength)
            throw new ArgumentException($"RGBA pixel buffer expected {expectedLength} bytes, got {rgbaPixels.Length}.", nameof(rgbaPixels));
        ValidateAlphaSource(alphaSource);

        byte[] importedPixels = new byte[expectedLength];
        Buffer.BlockCopy(rgbaPixels, 0, importedPixels, 0, expectedLength);
        if (flipY)
            FlipRows(importedPixels, checked((int)width), checked((int)height));
        ApplyAlphaSourceToPixels(importedPixels.AsSpan(), alphaSource);
        return UploadRgba(importedPixels, width, height, generateMipmaps, srgbSampling, retainSourcePixels: true);
    }

    private static Texture2D UploadRgba(byte[] importedPixels, uint width, uint height, bool generateMipmaps,
        bool srgbSampling, bool retainSourcePixels)
    {
        TextureImageFormat imageFormat = srgbSampling ? TextureImageFormat.Color4bSrgb : TextureImageFormat.Color4b;
        Texture2D texture = new(width, height, false, imageFormat);
        try
        {
            if (retainSourcePixels)
                texture._importedPixels = importedPixels;
            texture.SetData<byte>(importedPixels.AsMemory());
            if (generateMipmaps)
                texture.GenerateMipmaps();
            texture.SetTextureFilters(
                generateMipmaps ? TextureMin.LinearMipmapLinear : TextureMin.Linear,
                TextureMag.Linear);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a high-dynamic-range <see cref="Texture2D"/> (<see cref="TextureImageFormat.Float4"/>)
    /// from packed linear RGBA float pixels.
    /// </summary>
    public static Texture2D FromHdrFloatPixels(
        float[] rgbaFloatPixels,
        uint width,
        uint height,
        bool generateMipmaps = false,
        bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(rgbaFloatPixels);
        if (width == 0 || height == 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions must be positive.");
        int expectedChannels = checked((int)(width * height * 4));
        if (rgbaFloatPixels.Length != expectedChannels)
            throw new ArgumentException($"HDR float buffer expected {expectedChannels} floats, got {rgbaFloatPixels.Length}.", nameof(rgbaFloatPixels));

        float[] normalizedPixels = new float[expectedChannels];
        Array.Copy(rgbaFloatPixels, normalizedPixels, expectedChannels);
        if (flipY)
            FlipRowsFloat(normalizedPixels, checked((int)width), checked((int)height));

        Texture2D texture = new(width, height, false, TextureImageFormat.Float4);
        try
        {
            byte[] importedPixels = new byte[checked(normalizedPixels.Length * sizeof(float))];
            Buffer.BlockCopy(normalizedPixels, 0, importedPixels, 0, importedPixels.Length);
            texture._importedPixels = importedPixels;
            texture.SetData<float>(normalizedPixels.AsMemory());
            if (generateMipmaps)
                texture.GenerateMipmaps();
            texture.SetTextureFilters(
                generateMipmaps ? TextureMin.LinearMipmapLinear : TextureMin.Linear,
                TextureMag.Linear);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a <see cref="Texture2D"/> from a <see cref="Stream"/>.
    /// </summary>
    /// <param name="stream">The stream from which to load an image.</param>
    /// <param name="generateMipmaps">Whether to generate mipmaps for the <see cref="Texture2D"/>.</param>
    public static Texture2D FromStream(Stream stream, bool generateMipmaps = false, bool srgbSampling = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        return DecodeForUpload(stream, alphaSource).Upload(generateMipmaps, srgbSampling, retainSourcePixels: true);
    }

    /// <summary>
    /// CPU-side RGBA data ready for upload. Decode on a worker and create the GPU
    /// texture on the graphics thread. Release the reference after the upload.
    /// </summary>
    public sealed class DecodedRgba
    {
        private readonly byte[] _pixels;
        internal byte[] Pixels => _pixels;
        public uint Width { get; }
        public uint Height { get; }

        internal DecodedRgba(byte[] pixels, uint width, uint height)
        {
            _pixels = pixels;
            Width = width;
            Height = height;
        }

        /// <summary>
        /// Creates a texture for sampling. Set <paramref name="retainSourcePixels"/>
        /// to true for imported assets that will be serialized to a cache later.
        /// </summary>
        public Texture2D Upload(bool generateMipmaps = false, bool srgbSampling = false, bool retainSourcePixels = false)
            => UploadRgba(_pixels, Width, Height, generateMipmaps, srgbSampling, retainSourcePixels);
    }

    /// <summary>
    /// Decodes an image stream to bottom-up RGBA. This step does not touch the
    /// graphics device or retain the stream. It can be scheduled independently.
    /// </summary>
    public static DecodedRgba DecodeForUpload(Stream stream, TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateAlphaSource(alphaSource);
        ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        if (image.Width <= 0 || image.Height <= 0 || image.Data.Length != checked(image.Width * image.Height * 4))
            throw new InvalidDataException("Decoded image does not contain a full RGBA surface.");
        FlipRows(image.Data, image.Width, image.Height);
        ApplyAlphaSourceToPixels(image.Data.AsSpan(), alphaSource);
        return new DecodedRgba(image.Data, (uint)image.Width, (uint)image.Height);
    }

    /// <summary>
    /// Creates a <see cref="Texture2D"/> by loading an image from a file.
    /// </summary>
    /// <param name="file">The file containing the image to create the <see cref="Texture2D"/> with.</param>
    /// <param name="generateMipmaps">Whether to generate mipmaps for the <see cref="Texture2D"/>.</param>
    public static Texture2D FromFile(string file, bool generateMipmaps = false, bool srgbSampling = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        using Stream stream = File.OpenRead(file);
        if (Path.GetExtension(file).Equals(".hdr", StringComparison.OrdinalIgnoreCase))
        {
            ImageResultFloat hdr = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            return FromHdrFloatPixels(
                hdr.Data,
                checked((uint)hdr.Width),
                checked((uint)hdr.Height),
                generateMipmaps,
                flipY: true);
        }
        return FromStream(stream, generateMipmaps, srgbSampling, alphaSource);
    }

    /// <summary>
    /// Loads a texture from a file path (alias for FromFile for consistency)
    /// </summary>
    public static Texture2D LoadFromFile(string filePath, bool generateMipmaps = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        Texture2D texture = FromFile(filePath, generateMipmaps, false, alphaSource);
        texture.AssetPath = filePath;
        return texture;
    }

    /// <summary>
    /// Loads a texture from a stream (alias for FromStream for consistency)
    /// </summary>
    public static Texture2D LoadFromStream(Stream stream, bool generateMipmaps = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        return FromStream(stream, generateMipmaps, false, alphaSource);
    }

    /// <summary>
    /// Get the shared instance of a default embedded texture. Returns the same GPU
    /// texture across the whole app callers that need a unique mutable copy should
    /// call <see cref="FromRgbaPixels"/>/<see cref="FromStream"/> directly.
    /// </summary>
    public static Texture2D LoadDefault(DefaultTexture texture)
    {
        if (BuiltInAssets.Get(BuiltInAssets.GuidFor(texture)) is Texture2D cached)
            return cached;
        return ParseDefault(texture);
    }

    /// <summary>
    /// Raw load of a default embedded texture invoked by <see cref="BuiltInAssets"/>
    /// on first cache miss. Public callers should use <see cref="LoadDefault"/>.
    /// </summary>
    internal static Texture2D ParseDefault(DefaultTexture texture)
    {
        string fileName = texture switch
        {
            DefaultTexture.White => "default_white.png",
            DefaultTexture.Gray18 => "default_gray18.png",
            DefaultTexture.Normal => "default_normal.png",
            DefaultTexture.Surface => "default_surface.png",
            DefaultTexture.Emission => "default_emission.png",
            DefaultTexture.Grid => "grid.png",
            DefaultTexture.UIPanel => "UI_Panel.png",
            DefaultTexture.Handle => "handle_ui.png",
            DefaultTexture.Noise => "noise.png",
            DefaultTexture.IconCamera => "icon_camera.png",
            DefaultTexture.IconLight => "icon_light.png",
            DefaultTexture.IconAudioSource => "icon_audiosource.png",
            DefaultTexture.IconParticleSystem => "icon_particlesystem.png",
            DefaultTexture.IconDecal => "icon_decal.png",
            _ => throw new ArgumentException($"Unknown default texture: {texture}")
        };

        string resourcePath = $"Assets/Defaults/{fileName}";
        if (!EmbeddedResources.Exists(resourcePath) &&
            texture is DefaultTexture.Grid or DefaultTexture.Handle
                or DefaultTexture.IconCamera or DefaultTexture.IconLight
                or DefaultTexture.IconAudioSource or DefaultTexture.IconParticleSystem
                or DefaultTexture.IconDecal)
        {
            // Editor-only gizmo/grid icons are omitted from Player runtime builds; fall back to white.
            return LoadDefault(DefaultTexture.White);
        }
        using Stream stream = EmbeddedResources.GetStream(resourcePath);
        // 9-slice UI textures must not generate mipmaps (stretched middle bands cause extreme
        // anisotropic UV derivatives that blur borders on isotropic mip selectors) and must clamp.
        bool isUiSprite = texture is DefaultTexture.UIPanel or DefaultTexture.Handle;
        Texture2D tex = FromStream(stream, !isUiSprite);
        if (isUiSprite)
            tex.WrapMode = TextureWrap.ClampToEdge;
        return tex;
        // AssetID/AssetPath/Name are set by BuiltInAssets.Get after this returns.
    }

    internal const string ImageNotContiguousError = "To load/save an image, it's backing memory must be contiguous. Consider using smaller image sizes or changing your ImageSharp memory allocation settings to allow larger buffers.";

    internal const string ImageSizeMustMatchTextureSizeError = "The size of the image must match the size of the texture";

    internal const string TextureFormatMustBeColor4bError = "The texture's format must be Color4b (RGBA)";

    internal static byte[] DecodeEncodedPixels(
        string encoding,
        byte[] encodedBytes,
        uint expectedWidth,
        uint expectedHeight,
        TextureImageFormat imageFormat,
        int expectedByteLength,
        out byte[]? rented)
    {
        rented = null;
        if (string.Equals(encoding, "png", StringComparison.OrdinalIgnoreCase))
        {
            if (imageFormat != TextureImageFormat.Color4b && imageFormat != TextureImageFormat.Color4bSrgb)
                throw new InvalidDataException($"PNG texture payload encoding is only supported for RGBA8 textures, not {imageFormat}.");

            rented = PngTextureDecoder.TryDecode(encodedBytes, expectedWidth, expectedHeight, expectedByteLength);
            if (rented != null) return rented;

            ImageResult decoded = ImageResult.FromMemory(encodedBytes, ColorComponents.RedGreenBlueAlpha);
            if ((uint)decoded.Width != expectedWidth || (uint)decoded.Height != expectedHeight)
                throw new InvalidDataException($"Decoded PNG texture dimensions {decoded.Width}x{decoded.Height} do not match metadata {expectedWidth}x{expectedHeight}.");
            if (decoded.Data.Length != expectedByteLength)
                throw new InvalidDataException($"Decoded PNG texture length {decoded.Data.Length} does not match expected {expectedByteLength} bytes.");
            return decoded.Data;
        }

        if (string.Equals(encoding, "brotli", StringComparison.OrdinalIgnoreCase))
        {
            byte[] output = new byte[expectedByteLength];
            if (System.IO.Compression.BrotliDecoder.TryDecompress(encodedBytes, output, out int written) &&
                written == expectedByteLength)
            {
                return output;
            }
            using var input = new MemoryStream(encodedBytes, writable: false);
            using var brotli = new System.IO.Compression.BrotliStream(input, System.IO.Compression.CompressionMode.Decompress);
            int total = 0;
            while (total < output.Length)
            {
                int n = brotli.Read(output, total, output.Length - total);
                if (n == 0)
                    break;
                total += n;
            }
            if (total != expectedByteLength)
                throw new InvalidDataException($"Decoded Brotli texture length {total} does not match expected {expectedByteLength} bytes.");
            return output;
        }

        throw new InvalidDataException($"Unsupported serialized Texture2D DataEncoding '{encoding}'.");
    }

    internal static void FlipRows(byte[] pixels, int width, int height)
    {
        int stride = checked(width * 4);
        var row = new byte[stride];
        for (int y = 0; y < height / 2; y++)
        {
            int top = y * stride;
            int bottom = (height - 1 - y) * stride;
            Buffer.BlockCopy(pixels, top, row, 0, stride);
            Buffer.BlockCopy(pixels, bottom, pixels, top, stride);
            Buffer.BlockCopy(row, 0, pixels, bottom, stride);
        }
    }

    private static void FlipRowsFloat(float[] pixels, int width, int height)
    {
        int stride = checked(width * 4);
        var row = new float[stride];
        for (int y = 0; y < height / 2; y++)
        {
            int top = y * stride;
            int bottom = (height - 1 - y) * stride;
            Array.Copy(pixels, top, row, 0, stride);
            Array.Copy(pixels, bottom, pixels, top, stride);
            Array.Copy(row, 0, pixels, bottom, stride);
        }
    }

    #endregion
}
