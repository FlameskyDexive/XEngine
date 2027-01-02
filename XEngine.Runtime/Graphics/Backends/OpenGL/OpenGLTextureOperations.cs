// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Silk.NET.OpenGL;

namespace XEngine.Runtime.Backends.OpenGL;

/// <summary>OpenGL texture format mapping and mutation kept behind the backend boundary.</summary>
internal static unsafe class OpenGLTextureOperations
{
    public static void Create(GL gl, GraphicsTexture texture) => texture.Handle = gl.GenTexture();

    public static void Bind(GL gl, GraphicsTexture texture) =>
        gl.BindTexture(GetTarget(texture.Type), texture.Handle);

    public static void BindToUnit(GL gl, int unit, GraphicsTexture texture)
    {
        gl.ActiveTexture((TextureUnit)((uint)TextureUnit.Texture0 + unit));
        Bind(gl, texture);
    }

    public static void GenerateMipmap(GL gl, GraphicsTexture texture)
    {
        Bind(gl, texture);
        gl.GenerateMipmap(GetTarget(texture.Type));
    }

    public static void SetWrap(GL gl, GraphicsTexture texture, byte axis, TextureWrap wrap, bool isWebGL2 = false)
    {
        GLEnum parameter = axis switch
        {
            0 => GLEnum.TextureWrapS,
            1 => GLEnum.TextureWrapT,
            2 => GLEnum.TextureWrapR,
            _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, null),
        };
        GLEnum value = ResolveWrapEnum(wrap, isWebGL2);

        Bind(gl, texture);
        gl.TexParameter(GetTarget(texture.Type), parameter, (int)value);
    }

    internal static GLEnum ResolveWrapEnum(TextureWrap wrap, bool isWebGL2) => wrap switch
    {
        TextureWrap.Repeat => GLEnum.Repeat,
        TextureWrap.ClampToEdge => GLEnum.ClampToEdge,
        TextureWrap.MirroredRepeat => GLEnum.MirroredRepeat,
        // WebGL2 / OpenGL ES 3.0 does not support GL_CLAMP_TO_BORDER.
        TextureWrap.ClampToBorder => isWebGL2 ? GLEnum.ClampToEdge : GLEnum.ClampToBorder,
        _ => throw new ArgumentOutOfRangeException(nameof(wrap), wrap, null),
    };

    public static void SetFilters(GL gl, GraphicsTexture texture, TextureMin min, TextureMag mag)
    {
        GLEnum minFilter = min switch
        {
            TextureMin.Nearest => GLEnum.Nearest,
            TextureMin.Linear => GLEnum.Linear,
            TextureMin.NearestMipmapNearest => GLEnum.NearestMipmapNearest,
            TextureMin.LinearMipmapNearest => GLEnum.LinearMipmapNearest,
            TextureMin.NearestMipmapLinear => GLEnum.NearestMipmapLinear,
            TextureMin.LinearMipmapLinear => GLEnum.LinearMipmapLinear,
            _ => throw new ArgumentOutOfRangeException(nameof(min), min, null),
        };
        GLEnum magFilter = mag switch
        {
            TextureMag.Nearest => GLEnum.Nearest,
            TextureMag.Linear => GLEnum.Linear,
            _ => throw new ArgumentOutOfRangeException(nameof(mag), mag, null),
        };

        TextureTarget target = GetTarget(texture.Type);
        Bind(gl, texture);
        gl.TexParameter(target, GLEnum.TextureMinFilter, (int)minFilter);
        gl.TexParameter(target, GLEnum.TextureMagFilter, (int)magFilter);
    }

    public static void SetCompareMode(GL gl, GraphicsTexture texture, bool enabled)
    {
        TextureTarget target = GetTarget(texture.Type);
        Bind(gl, texture);
        if (enabled)
        {
            gl.TexParameter(target, GLEnum.TextureCompareMode, (int)GLEnum.CompareRefToTexture);
            gl.TexParameter(target, GLEnum.TextureCompareFunc, (int)GLEnum.Lequal);
        }
        else
        {
            gl.TexParameter(target, GLEnum.TextureCompareMode, (int)GLEnum.None);
        }
    }

    public static void Allocate2D(
        GL gl,
        GraphicsTexture texture,
        int face,
        int mip,
        uint width,
        uint height,
        int border,
        ReadOnlySpan<byte> data)
    {
        TextureTarget target = face >= 0
            ? TextureTarget.TextureCubeMapPositiveX + face
            : GetTarget(texture.Type);
        if (mip == 0)
        {
            texture.AllocatedWidth = width;
            texture.AllocatedHeight = height;
        }
        Bind(gl, texture);
        if (IsCompressedFormat(texture.ImageFormat))
        {
            InternalFormat compressedFormat = GetCompressedInternalFormat(texture.ImageFormat);
            fixed (byte* dataPtr = data)
            {
                gl.CompressedTexImage2D(
                    target,
                    mip,
                    compressedFormat,
                    width,
                    height,
                    0,
                    (uint)data.Length,
                    data.Length == 0 ? null : dataPtr);
            }
            return;
        }

        GetFormat(texture.ImageFormat, out InternalFormat internalFormat, out PixelType pixelType, out PixelFormat pixelFormat);
        fixed (byte* dataPtr = data)
        {
            gl.TexImage2D(
                target,
                mip,
                internalFormat,
                width,
                height,
                border,
                pixelFormat,
                pixelType,
                data.Length == 0 ? null : dataPtr);
        }
    }

    public static void Allocate3D(
        GL gl,
        GraphicsTexture texture,
        int mip,
        uint width,
        uint height,
        uint depth,
        ReadOnlySpan<byte> data)
    {
        GetFormat(texture.ImageFormat, out InternalFormat internalFormat, out PixelType pixelType, out PixelFormat pixelFormat);
        TextureTarget target = GetTarget(texture.Type);
        Bind(gl, texture);
        fixed (byte* dataPtr = data)
        {
            gl.TexImage3D(
                target,
                mip,
                internalFormat,
                width,
                height,
                depth,
                0,
                pixelFormat,
                pixelType,
                data.Length == 0 ? null : dataPtr);
        }
    }

    public static void Update2D(
        GL gl,
        GraphicsTexture texture,
        int mip,
        int x,
        int y,
        uint width,
        uint height,
        ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
            return;

        TextureTarget target = GetTarget(texture.Type);
        Bind(gl, texture);
        if (IsCompressedFormat(texture.ImageFormat))
        {
            GLEnum compressedFormat = (GLEnum)GetCompressedInternalFormat(texture.ImageFormat);
            fixed (byte* dataPtr = data)
                gl.CompressedTexSubImage2D((GLEnum)target, mip, x, y, width, height, compressedFormat, (uint)data.Length, dataPtr);
            return;
        }

        GetFormat(texture.ImageFormat, out _, out PixelType pixelType, out PixelFormat pixelFormat);
        fixed (byte* dataPtr = data)
            gl.TexSubImage2D(target, mip, x, y, width, height, pixelFormat, pixelType, dataPtr);
    }

    public static void Update3D(
        GL gl,
        GraphicsTexture texture,
        int mip,
        int x,
        int y,
        int z,
        uint width,
        uint height,
        uint depth,
        ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
            return;

        GetFormat(texture.ImageFormat, out _, out PixelType pixelType, out PixelFormat pixelFormat);
        TextureTarget target = GetTarget(texture.Type);
        Bind(gl, texture);
        fixed (byte* dataPtr = data)
            gl.TexSubImage3D(target, mip, x, y, z, width, height, depth, pixelFormat, pixelType, dataPtr);
    }

    public static void Read(GL gl, GraphicsTexture texture, int face, int mip, void* destination, bool isWebGL2 = false)
    {
        if (isWebGL2)
        {
            ReadViaFramebuffer(gl, texture, face, mip, destination);
            return;
        }

        GetFormat(texture.ImageFormat, out _, out PixelType pixelType, out PixelFormat pixelFormat);
        TextureTarget target = face >= 0
            ? TextureTarget.TextureCubeMapPositiveX + face
            : GetTarget(texture.Type);
        Bind(gl, texture);
        gl.GetTexImage(target, mip, pixelFormat, pixelType, destination);
    }

    private static void ReadViaFramebuffer(GL gl, GraphicsTexture texture, int face, int mip, void* destination)
    {
        if (IsCompressedFormat(texture.ImageFormat) || texture.Type is TextureType.Texture3D or TextureType.Texture2DArray)
            throw new NotSupportedException($"WebGL2 texture readback is not supported for {texture.Type} / {texture.ImageFormat}.");

        GetFormat(texture.ImageFormat, out _, out PixelType pixelType, out PixelFormat pixelFormat);
        TextureTarget target = face >= 0
            ? TextureTarget.TextureCubeMapPositiveX + face
            : TextureTarget.Texture2D;
        uint width = Math.Max(1u, texture.AllocatedWidth >> mip);
        uint height = Math.Max(1u, texture.AllocatedHeight >> mip);

        uint fbo = gl.GenFramebuffer();
        try
        {
            gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, fbo);
            gl.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.ColorAttachment0, target, texture.Handle, mip);
            gl.ReadPixels(0, 0, width, height, pixelFormat, pixelType, destination);
        }
        finally
        {
            gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
            gl.DeleteFramebuffer(fbo);
        }
    }

    internal static bool IsCompressedFormat(TextureImageFormat format) => format is
        TextureImageFormat.Etc2Rgb8 or
        TextureImageFormat.Etc2Rgba8 or
        TextureImageFormat.Etc2Rgb8Srgb or
        TextureImageFormat.Etc2Rgba8Srgb or
        TextureImageFormat.Astc4x4 or
        TextureImageFormat.Astc4x4Srgb or
        TextureImageFormat.Astc6x6 or
        TextureImageFormat.Astc6x6Srgb or
        TextureImageFormat.Astc8x8 or
        TextureImageFormat.Astc8x8Srgb;

    internal static InternalFormat GetCompressedInternalFormat(TextureImageFormat format) => format switch
    {
        TextureImageFormat.Etc2Rgb8 => (InternalFormat)0x9274,      // GL_COMPRESSED_RGB8_ETC2
        TextureImageFormat.Etc2Rgb8Srgb => (InternalFormat)0x9275,  // GL_COMPRESSED_SRGB8_ETC2
        TextureImageFormat.Etc2Rgba8 => (InternalFormat)0x9278,     // GL_COMPRESSED_RGBA8_ETC2_EAC
        TextureImageFormat.Etc2Rgba8Srgb => (InternalFormat)0x9279, // GL_COMPRESSED_SRGB8_ALPHA8_ETC2_EAC
        TextureImageFormat.Astc4x4 => (InternalFormat)0x93B0,       // GL_COMPRESSED_RGBA_ASTC_4x4_KHR
        TextureImageFormat.Astc4x4Srgb => (InternalFormat)0x93D0,   // GL_COMPRESSED_SRGB8_ALPHA8_ASTC_4x4_KHR
        TextureImageFormat.Astc6x6 => (InternalFormat)0x93B4,       // GL_COMPRESSED_RGBA_ASTC_6x6_KHR
        TextureImageFormat.Astc6x6Srgb => (InternalFormat)0x93D4,   // GL_COMPRESSED_SRGB8_ALPHA8_ASTC_6x6_KHR
        TextureImageFormat.Astc8x8 => (InternalFormat)0x93B7,       // GL_COMPRESSED_RGBA_ASTC_8x8_KHR
        TextureImageFormat.Astc8x8Srgb => (InternalFormat)0x93D7,   // GL_COMPRESSED_SRGB8_ALPHA8_ASTC_8x8_KHR
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a block-compressed format."),
    };

    internal static TextureTarget GetTarget(TextureType type) => type switch
    {
        TextureType.Texture2D => TextureTarget.Texture2D,
        TextureType.Texture3D => TextureTarget.Texture3D,
        TextureType.TextureCubeMap => TextureTarget.TextureCubeMap,
        TextureType.Texture2DArray => TextureTarget.Texture2DArray,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    internal static void GetFormat(
        TextureImageFormat imageFormat,
        out InternalFormat internalFormat,
        out PixelType pixelType,
        out PixelFormat pixelFormat)
    {
        pixelType = imageFormat switch
        {
            TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb or TextureImageFormat.Byte or TextureImageFormat.R8Unorm => PixelType.UnsignedByte,
            TextureImageFormat.Float or TextureImageFormat.Float2 or TextureImageFormat.Float3 or TextureImageFormat.Float4 => PixelType.Float,
            TextureImageFormat.Short or TextureImageFormat.Short2 or TextureImageFormat.Short3 or TextureImageFormat.Short4 => PixelType.HalfFloat,
            TextureImageFormat.Int or TextureImageFormat.Int2 or TextureImageFormat.Int3 or TextureImageFormat.Int4 => PixelType.Int,
            TextureImageFormat.UnsignedShort or TextureImageFormat.UnsignedShort2 or TextureImageFormat.UnsignedShort3 or TextureImageFormat.UnsignedShort4 => PixelType.UnsignedShort,
            TextureImageFormat.UnsignedInt or TextureImageFormat.UnsignedInt2 or TextureImageFormat.UnsignedInt3 or TextureImageFormat.UnsignedInt4 => PixelType.UnsignedInt,
            // WebGL2 / ES 3.0 requires exact depth internalFormat <-> type pairing:
            // DEPTH_COMPONENT16 -> UNSIGNED_SHORT, DEPTH_COMPONENT24 -> UNSIGNED_INT, DEPTH_COMPONENT32F -> FLOAT.
            TextureImageFormat.Depth16f => PixelType.UnsignedShort,
            TextureImageFormat.Depth24f => PixelType.UnsignedInt,
            TextureImageFormat.Depth32f => PixelType.Float,
            TextureImageFormat.Depth24Stencil8 => (PixelType)GLEnum.UnsignedInt248,
            _ => throw new ArgumentOutOfRangeException(nameof(imageFormat), imageFormat, null),
        };

        internalFormat = imageFormat switch
        {
            TextureImageFormat.Color4b => InternalFormat.Rgba8,
            TextureImageFormat.Color4bSrgb => InternalFormat.Srgb8Alpha8,
            TextureImageFormat.Byte => InternalFormat.R8ui,
            TextureImageFormat.R8Unorm => InternalFormat.R8,
            TextureImageFormat.Float => InternalFormat.R32f,
            TextureImageFormat.Float2 => InternalFormat.RG32f,
            TextureImageFormat.Float3 => InternalFormat.Rgb32f,
            TextureImageFormat.Float4 => InternalFormat.Rgba32f,
            TextureImageFormat.Short => InternalFormat.R16f,
            TextureImageFormat.Short2 => InternalFormat.RG16f,
            TextureImageFormat.Short3 => InternalFormat.Rgb16f,
            TextureImageFormat.Short4 => InternalFormat.Rgba16f,
            TextureImageFormat.Int => InternalFormat.R32i,
            TextureImageFormat.Int2 => InternalFormat.RG32i,
            TextureImageFormat.Int3 => InternalFormat.Rgb32i,
            TextureImageFormat.Int4 => InternalFormat.Rgba32i,
            TextureImageFormat.UnsignedShort => InternalFormat.R16f,
            TextureImageFormat.UnsignedShort2 => InternalFormat.RG16f,
            TextureImageFormat.UnsignedShort3 => InternalFormat.Rgb16f,
            TextureImageFormat.UnsignedShort4 => InternalFormat.Rgba16f,
            TextureImageFormat.UnsignedInt => InternalFormat.R32ui,
            TextureImageFormat.UnsignedInt2 => InternalFormat.RG32ui,
            TextureImageFormat.UnsignedInt3 => InternalFormat.Rgb32ui,
            TextureImageFormat.UnsignedInt4 => InternalFormat.Rgba32ui,
            TextureImageFormat.Depth16f => InternalFormat.DepthComponent16,
            TextureImageFormat.Depth24f => InternalFormat.DepthComponent24,
            TextureImageFormat.Depth32f => InternalFormat.DepthComponent32f,
            TextureImageFormat.Depth24Stencil8 => InternalFormat.Depth24Stencil8,
            _ => throw new ArgumentOutOfRangeException(nameof(imageFormat), imageFormat, null),
        };

        pixelFormat = imageFormat switch
        {
            TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb => PixelFormat.Rgba,
            TextureImageFormat.Byte => PixelFormat.RedInteger,
            TextureImageFormat.R8Unorm => PixelFormat.Red,
            TextureImageFormat.Short or TextureImageFormat.Float or TextureImageFormat.UnsignedShort => PixelFormat.Red,
            TextureImageFormat.Short2 or TextureImageFormat.Float2 or TextureImageFormat.UnsignedShort2 => PixelFormat.RG,
            TextureImageFormat.Short3 or TextureImageFormat.Float3 or TextureImageFormat.UnsignedShort3 => PixelFormat.Rgb,
            TextureImageFormat.Short4 or TextureImageFormat.Float4 or TextureImageFormat.UnsignedShort4 => PixelFormat.Rgba,
            TextureImageFormat.Int => PixelFormat.RgbaInteger,
            TextureImageFormat.Int2 or TextureImageFormat.UnsignedInt2 => PixelFormat.RGInteger,
            TextureImageFormat.Int3 or TextureImageFormat.UnsignedInt3 => PixelFormat.RgbInteger,
            TextureImageFormat.Int4 or TextureImageFormat.UnsignedInt4 => PixelFormat.RgbaInteger,
            TextureImageFormat.UnsignedInt => PixelFormat.RedInteger,
            TextureImageFormat.Depth16f or TextureImageFormat.Depth24f or TextureImageFormat.Depth32f => PixelFormat.DepthComponent,
            TextureImageFormat.Depth24Stencil8 => PixelFormat.DepthStencil,
            _ => throw new ArgumentOutOfRangeException(nameof(imageFormat), imageFormat, null),
        };
    }
}
