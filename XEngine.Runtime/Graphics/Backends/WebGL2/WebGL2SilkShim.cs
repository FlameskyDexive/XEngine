// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

// Lean, source-owned WebGL2 / OpenGL ES 3.0 binding used exclusively on browser-wasm
// (IsBrowserTarget=true). Replaces the 2.74 MiB Silk.NET.OpenGL + Silk.NET.Core NuGet
// assemblies with direct cached function pointers resolved from WebGL2CanvasSurface
// (emscripten_webgl_get_proc_address), keeping all shared OpenGL backend helpers
// source-compatible with Desktop OpenGL without duplicating command execution logic.
#if XENGINE_WEB

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using XEngine.Vector;

namespace Silk.NET.Core.Contexts
{
    public interface INativeContext : IDisposable
    {
        nint GetProcAddress(string proc, int? slot = null);
        bool TryGetProcAddress(string proc, out nint addr, int? slot = null);
    }
}

namespace Silk.NET.OpenGL
{
    using Silk.NET.Core.Contexts;

    public enum BlendEquationModeEXT : int
    {
        FuncAdd = 0x8006,
        Min = 0x8007,
        Max = 0x8008,
        FuncSubtract = 0x800A,
        FuncReverseSubtract = 0x800B,
    }

    public enum BlendingFactor : int
    {
        Zero = 0x0,
        One = 0x1,
        SrcColor = 0x300,
        OneMinusSrcColor = 0x301,
        SrcAlpha = 0x302,
        OneMinusSrcAlpha = 0x303,
        DstAlpha = 0x304,
        OneMinusDstAlpha = 0x305,
        DstColor = 0x306,
        OneMinusDstColor = 0x307,
        SrcAlphaSaturate = 0x308,
        ConstantColor = 0x8001,
        OneMinusConstantColor = 0x8002,
        ConstantAlpha = 0x8003,
        OneMinusConstantAlpha = 0x8004,
    }

    public enum BlitFramebufferFilter : int
    {
        Nearest = 0x2600,
        Linear = 0x2601,
    }

    public enum BufferTargetARB : int
    {
        ArrayBuffer = 0x8892,
        ElementArrayBuffer = 0x8893,
        PixelUnpackBuffer = 0x88EC,
        UniformBuffer = 0x8A11,
        DrawIndirectBuffer = 0x8F3F,
        ShaderStorageBuffer = 0x90D2,
    }

    public enum BufferUsageARB : int
    {
        StaticDraw = 0x88E4,
        DynamicDraw = 0x88E8,
    }

    [Flags]
    public enum ClearBufferMask : int
    {
        DepthBufferBit = 0x100,
        StencilBufferBit = 0x400,
        ColorBufferBit = 0x4000,
    }

    public enum DebugSource : int
    {
        DebugSourceApplication = 0x824A,
    }

    public enum DepthFunction : int
    {
        Never = 0x200,
        Less = 0x201,
        Equal = 0x202,
        Lequal = 0x203,
        Greater = 0x204,
        Notequal = 0x205,
        Gequal = 0x206,
        Always = 0x207,
    }

    public enum DrawElementsType : int
    {
        UnsignedShort = 0x1403,
        UnsignedInt = 0x1405,
    }

    public enum EnableCap : int
    {
        CullFace = 0xB44,
        DepthTest = 0xB71,
        StencilTest = 0xB90,
        Blend = 0xBE2,
        ScissorTest = 0xC11,
    }

    public enum FramebufferAttachment : int
    {
        DepthStencilAttachment = 0x821A,
        ColorAttachment0 = 0x8CE0,
        DepthAttachment = 0x8D00,
    }

    public enum FramebufferTarget : int
    {
        ReadFramebuffer = 0x8CA8,
        DrawFramebuffer = 0x8CA9,
        Framebuffer = 0x8D40,
    }

    public enum FrontFaceDirection : int
    {
        CW = 0x900,
        Ccw = 0x901,
    }

    public enum GLEnum : int
    {
        None = 0x0,
        Lequal = 0x203,
        UnpackRowLength = 0xCF2,
        UnpackSkipRows = 0xCF3,
        UnpackSkipPixels = 0xCF4,
        UnpackAlignment = 0xCF5,
        MaxTextureSize = 0xD33,
        Extensions = 0x1F03,
        Nearest = 0x2600,
        Linear = 0x2601,
        NearestMipmapNearest = 0x2700,
        LinearMipmapNearest = 0x2701,
        NearestMipmapLinear = 0x2702,
        LinearMipmapLinear = 0x2703,
        TextureMagFilter = 0x2800,
        TextureMinFilter = 0x2801,
        TextureWrapS = 0x2802,
        TextureWrapT = 0x2803,
        Repeat = 0x2901,
        TextureWrapR = 0x8072,
        ClampToBorder = 0x812D,
        ClampToEdge = 0x812F,
        TextureMaxLevel = 0x813D,
        NumExtensions = 0x821D,
        MirroredRepeat = 0x8370,
        UnsignedInt248 = 0x84FA,
        MaxCubeMapTextureSize = 0x851C,
        TextureCompareMode = 0x884C,
        TextureCompareFunc = 0x884D,
        CompareRefToTexture = 0x884E,
        MaxTextureImageUnits = 0x8872,
        PixelUnpackBufferBinding = 0x88EF,
        MaxArrayTextureLayers = 0x88FF,
        FramebufferComplete = 0x8CD5,
        MaxColorAttachments = 0x8CDF,
        ColorAttachment0 = 0x8CE0,
        ColorAttachment1 = 0x8CE1,
        ColorAttachment2 = 0x8CE2,
        ColorAttachment3 = 0x8CE3,
        ColorAttachment4 = 0x8CE4,
        ColorAttachment5 = 0x8CE5,
        ColorAttachment6 = 0x8CE6,
        ColorAttachment7 = 0x8CE7,
        ColorAttachment8 = 0x8CE8,
        ColorAttachment9 = 0x8CE9,
        ColorAttachment10 = 0x8CEA,
        ColorAttachment11 = 0x8CEB,
        ColorAttachment12 = 0x8CEC,
        ColorAttachment13 = 0x8CED,
        ColorAttachment14 = 0x8CEE,
        ColorAttachment15 = 0x8CEF,
        ColorAttachment16 = 0x8CF0,
        ColorAttachment17 = 0x8CF1,
        ColorAttachment18 = 0x8CF2,
        ColorAttachment19 = 0x8CF3,
        ColorAttachment20 = 0x8CF4,
        ColorAttachment21 = 0x8CF5,
        ColorAttachment22 = 0x8CF6,
        ColorAttachment23 = 0x8CF7,
        ColorAttachment24 = 0x8CF8,
        ColorAttachment25 = 0x8CF9,
        ColorAttachment26 = 0x8CFA,
        ColorAttachment27 = 0x8CFB,
        ColorAttachment28 = 0x8CFC,
        ColorAttachment29 = 0x8CFD,
        ColorAttachment30 = 0x8CFE,
        ColorAttachment31 = 0x8CFF,
    }

    public enum InternalFormat : int
    {
        Rgba8 = 0x8058,
        DepthComponent16 = 0x81A5,
        DepthComponent24 = 0x81A6,
        R8 = 0x8229,
        R16f = 0x822D,
        R32f = 0x822E,
        RG16f = 0x822F,
        RG32f = 0x8230,
        R8ui = 0x8232,
        R32i = 0x8235,
        R32ui = 0x8236,
        RG32i = 0x823B,
        RG32ui = 0x823C,
        Rgba32f = 0x8814,
        Rgb32f = 0x8815,
        Rgba16f = 0x881A,
        Rgb16f = 0x881B,
        Depth24Stencil8 = 0x88F0,
        Srgb8Alpha8 = 0x8C43,
        DepthComponent32f = 0x8CAC,
        Rgba32ui = 0x8D70,
        Rgb32ui = 0x8D71,
        Rgba32i = 0x8D82,
        Rgb32i = 0x8D83,
    }

    public enum PixelFormat : int
    {
        DepthComponent = 0x1902,
        Red = 0x1903,
        Rgb = 0x1907,
        Rgba = 0x1908,
        RG = 0x8227,
        RGInteger = 0x8228,
        DepthStencil = 0x84F9,
        RedInteger = 0x8D94,
        RgbInteger = 0x8D98,
        RgbaInteger = 0x8D99,
    }

    public enum PixelStoreParameter : int
    {
        UnpackRowLength = 0xCF2,
        UnpackSkipRows = 0xCF3,
        UnpackSkipPixels = 0xCF4,
        UnpackAlignment = 0xCF5,
    }

    public enum PixelType : int
    {
        UnsignedByte = 0x1401,
        UnsignedShort = 0x1403,
        Int = 0x1404,
        UnsignedInt = 0x1405,
        Float = 0x1406,
        HalfFloat = 0x140B,
    }

    public enum PolygonMode : int
    {
        Line = 0x1B01,
        Fill = 0x1B02,
    }

    public enum PrimitiveType : int
    {
        Points = 0x0,
        Lines = 0x1,
        LineLoop = 0x2,
        LineStrip = 0x3,
        Triangles = 0x4,
        TriangleStrip = 0x5,
        TriangleFan = 0x6,
    }

    public enum ProgramPropertyARB : int
    {
        LinkStatus = 0x8B82,
        InfoLogLength = 0x8B84,
        ActiveUniforms = 0x8B86,
    }

    public enum ShaderParameterName : int
    {
        CompileStatus = 0x8B81,
        InfoLogLength = 0x8B84,
    }

    public enum ShaderType : int
    {
        FragmentShader = 0x8B30,
        VertexShader = 0x8B31,
        GeometryShader = 0x8DD9,
    }

    public enum StencilFunction : int
    {
        Never = 0x200,
        Less = 0x201,
        Equal = 0x202,
        Lequal = 0x203,
        Greater = 0x204,
        Notequal = 0x205,
        Gequal = 0x206,
        Always = 0x207,
    }

    public enum StencilOp : int
    {
        Zero = 0x0,
        Invert = 0x150A,
        Keep = 0x1E00,
        Replace = 0x1E01,
        Incr = 0x1E02,
        Decr = 0x1E03,
        IncrWrap = 0x8507,
        DecrWrap = 0x8508,
    }

    public enum TextureMagFilter : int
    {
        Nearest = 0x2600,
        Linear = 0x2601,
    }

    public enum TextureMinFilter : int
    {
        Nearest = 0x2600,
        Linear = 0x2601,
        NearestMipmapNearest = 0x2700,
        LinearMipmapNearest = 0x2701,
        NearestMipmapLinear = 0x2702,
        LinearMipmapLinear = 0x2703,
    }

    public enum TextureTarget : int
    {
        Texture2D = 0xDE1,
        Texture3D = 0x806F,
        TextureCubeMap = 0x8513,
        TextureCubeMapPositiveX = 0x8515,
        Texture2DArray = 0x8C1A,
        Texture2DMultisample = 0x9100,
    }

    public enum TextureUnit : int
    {
        Texture0 = 0x84C0,
    }

    public enum TriangleFace : int
    {
        Front = 0x404,
        Back = 0x405,
        FrontAndBack = 0x408,
    }

    public enum UniformBlockPName : int
    {
        DataSize = 0x8A40,
    }

    public enum UniformType : int
    {
        Float = 0x1406,
    }

    /// <summary>
    /// Direct WebGL2 / GLES 3.0 entry-point binding for <c>browser-wasm</c>.
    /// All wasm32 integer, enum, boolean, and pointer parameters share the <c>i32</c> ABI,
    /// matching the interp-to-native trampolines seeded in <c>WasmGlInterpTrampolines</c>.
    /// </summary>
    public sealed unsafe class GL : IDisposable
    {
        private readonly INativeContext _ctx;
        private HashSet<string>? _extensions;

        // Cached function pointers resolved once from INativeContext.GetProcAddress.
        private readonly delegate* unmanaged[Cdecl]<int, void> _activeTexture;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _attachShader;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _bindBuffer;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _bindBufferBase;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _bindFramebuffer;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _bindTexture;
        private readonly delegate* unmanaged[Cdecl]<int, void> _bindVertexArray;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _blendEquationSeparate;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _blendFuncSeparate;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, void> _blitFramebuffer;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _bufferData;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _bufferSubData;
        private readonly delegate* unmanaged[Cdecl]<int, int> _checkFramebufferStatus;
        private readonly delegate* unmanaged[Cdecl]<int, void> _clear;
        private readonly delegate* unmanaged[Cdecl]<float, float, float, float, void> _clearColor;
        private readonly delegate* unmanaged[Cdecl]<float, void> _clearDepthf;
        private readonly delegate* unmanaged[Cdecl]<double, void> _clearDepth;
        private readonly delegate* unmanaged[Cdecl]<int, void> _clearStencil;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _colorMask;
        private readonly delegate* unmanaged[Cdecl]<int, void> _compileShader;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, void> _compressedTexImage2D;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void> _compressedTexSubImage2D;
        private readonly delegate* unmanaged[Cdecl]<int> _createProgram;
        private readonly delegate* unmanaged[Cdecl]<int, int> _createShader;
        private readonly delegate* unmanaged[Cdecl]<int, void> _cullFace;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _deleteBuffers;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _deleteFramebuffers;
        private readonly delegate* unmanaged[Cdecl]<int, void> _deleteProgram;
        private readonly delegate* unmanaged[Cdecl]<int, void> _deleteShader;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _deleteTextures;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _deleteVertexArrays;
        private readonly delegate* unmanaged[Cdecl]<int, void> _depthFunc;
        private readonly delegate* unmanaged[Cdecl]<int, void> _depthMask;
        private readonly delegate* unmanaged[Cdecl]<int, void> _disable;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _drawArrays;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _drawBuffers;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _drawElements;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, void> _drawElementsBaseVertex;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, void> _drawElementsInstanced;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void> _drawElementsInstancedBaseVertexBaseInstance;
        private readonly delegate* unmanaged[Cdecl]<int, void> _enable;
        private readonly delegate* unmanaged[Cdecl]<int, void> _enableVertexAttribArray;
        private readonly delegate* unmanaged[Cdecl]<void> _finish;
        private readonly delegate* unmanaged[Cdecl]<void> _flush;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, void> _framebufferTexture2D;
        private readonly delegate* unmanaged[Cdecl]<int, void> _frontFace;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _genBuffers;
        private readonly delegate* unmanaged[Cdecl]<int, void> _generateMipmap;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _genFramebuffers;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _genTextures;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _genVertexArrays;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void> _getActiveUniform;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _getActiveUniformBlockiv;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _getFloatv;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _getIntegerv;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _getProgramiv;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _getProgramInfoLog;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _getShaderiv;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _getShaderInfoLog;
        private readonly delegate* unmanaged[Cdecl]<int, int> _getString;
        private readonly delegate* unmanaged[Cdecl]<int, int, int> _getStringi;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, void> _getTexImage;
        private readonly delegate* unmanaged[Cdecl]<int, int, int> _getUniformBlockIndex;
        private readonly delegate* unmanaged[Cdecl]<int, int, int> _getUniformLocation;
        private readonly delegate* unmanaged[Cdecl]<int, void> _linkProgram;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _pixelStorei;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _polygonMode;
        private readonly delegate* unmanaged[Cdecl]<void> _popDebugGroup;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _pushDebugGroup;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void> _readPixels;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _scissor;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _shaderSource;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _stencilFunc;
        private readonly delegate* unmanaged[Cdecl]<int, void> _stencilMask;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _stencilOp;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void> _texImage2D;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, void> _texImage3D;
        private readonly delegate* unmanaged[Cdecl]<int, int, float, void> _texParameterf;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _texParameteri;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void> _texSubImage2D;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, int, void> _texSubImage3D;
        private readonly delegate* unmanaged[Cdecl]<int, float, void> _uniform1f;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _uniform1fv;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _uniform1i;
        private readonly delegate* unmanaged[Cdecl]<int, float, float, void> _uniform2f;
        private readonly delegate* unmanaged[Cdecl]<int, float, float, float, void> _uniform3f;
        private readonly delegate* unmanaged[Cdecl]<int, float, float, float, float, void> _uniform4f;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _uniform4fv;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, void> _uniformBlockBinding;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _uniformMatrix4fv;
        private readonly delegate* unmanaged[Cdecl]<int, void> _useProgram;
        private readonly delegate* unmanaged[Cdecl]<int, int, void> _vertexAttribDivisor;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, void> _vertexAttribIPointer;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, int, int, void> _vertexAttribPointer;
        private readonly delegate* unmanaged[Cdecl]<int, int, int, int, void> _viewport;

        private GL(INativeContext ctx)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _activeTexture = (delegate* unmanaged[Cdecl]<int, void>)Proc("glActiveTexture");
            _attachShader = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glAttachShader");
            _bindBuffer = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glBindBuffer");
            _bindBufferBase = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glBindBufferBase");
            _bindFramebuffer = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glBindFramebuffer");
            _bindTexture = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glBindTexture");
            _bindVertexArray = (delegate* unmanaged[Cdecl]<int, void>)Proc("glBindVertexArray");
            _blendEquationSeparate = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glBlendEquationSeparate");
            _blendFuncSeparate = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glBlendFuncSeparate");
            _blitFramebuffer = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, void>)Proc("glBlitFramebuffer");
            _bufferData = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glBufferData");
            _bufferSubData = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glBufferSubData");
            _checkFramebufferStatus = (delegate* unmanaged[Cdecl]<int, int>)Proc("glCheckFramebufferStatus");
            _clear = (delegate* unmanaged[Cdecl]<int, void>)Proc("glClear");
            _clearColor = (delegate* unmanaged[Cdecl]<float, float, float, float, void>)Proc("glClearColor");
            _clearDepthf = (delegate* unmanaged[Cdecl]<float, void>)Proc("glClearDepthf");
            _clearDepth = (delegate* unmanaged[Cdecl]<double, void>)Proc("glClearDepth");
            _clearStencil = (delegate* unmanaged[Cdecl]<int, void>)Proc("glClearStencil");
            _colorMask = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glColorMask");
            _compileShader = (delegate* unmanaged[Cdecl]<int, void>)Proc("glCompileShader");
            _compressedTexImage2D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, void>)Proc("glCompressedTexImage2D");
            _compressedTexSubImage2D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void>)Proc("glCompressedTexSubImage2D");
            _createProgram = (delegate* unmanaged[Cdecl]<int>)Proc("glCreateProgram");
            _createShader = (delegate* unmanaged[Cdecl]<int, int>)Proc("glCreateShader");
            _cullFace = (delegate* unmanaged[Cdecl]<int, void>)Proc("glCullFace");
            _deleteBuffers = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glDeleteBuffers");
            _deleteFramebuffers = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glDeleteFramebuffers");
            _deleteProgram = (delegate* unmanaged[Cdecl]<int, void>)Proc("glDeleteProgram");
            _deleteShader = (delegate* unmanaged[Cdecl]<int, void>)Proc("glDeleteShader");
            _deleteTextures = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glDeleteTextures");
            _deleteVertexArrays = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glDeleteVertexArrays");
            _depthFunc = (delegate* unmanaged[Cdecl]<int, void>)Proc("glDepthFunc");
            _depthMask = (delegate* unmanaged[Cdecl]<int, void>)Proc("glDepthMask");
            _disable = (delegate* unmanaged[Cdecl]<int, void>)Proc("glDisable");
            _drawArrays = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glDrawArrays");
            _drawBuffers = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glDrawBuffers");
            _drawElements = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glDrawElements");
            _drawElementsBaseVertex = (delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)Proc("glDrawElementsBaseVertex");
            _drawElementsInstanced = (delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)Proc("glDrawElementsInstanced");
            _drawElementsInstancedBaseVertexBaseInstance = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void>)Proc("glDrawElementsInstancedBaseVertexBaseInstance");
            _enable = (delegate* unmanaged[Cdecl]<int, void>)Proc("glEnable");
            _enableVertexAttribArray = (delegate* unmanaged[Cdecl]<int, void>)Proc("glEnableVertexAttribArray");
            _finish = (delegate* unmanaged[Cdecl]<void>)Proc("glFinish");
            _flush = (delegate* unmanaged[Cdecl]<void>)Proc("glFlush");
            _framebufferTexture2D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)Proc("glFramebufferTexture2D");
            _frontFace = (delegate* unmanaged[Cdecl]<int, void>)Proc("glFrontFace");
            _genBuffers = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGenBuffers");
            _generateMipmap = (delegate* unmanaged[Cdecl]<int, void>)Proc("glGenerateMipmap");
            _genFramebuffers = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGenFramebuffers");
            _genTextures = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGenTextures");
            _genVertexArrays = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGenVertexArrays");
            _getActiveUniform = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void>)Proc("glGetActiveUniform");
            _getActiveUniformBlockiv = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glGetActiveUniformBlockiv");
            _getFloatv = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGetFloatv");
            _getIntegerv = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glGetIntegerv");
            _getProgramiv = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glGetProgramiv");
            _getProgramInfoLog = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glGetProgramInfoLog");
            _getShaderiv = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glGetShaderiv");
            _getShaderInfoLog = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glGetShaderInfoLog");
            _getString = (delegate* unmanaged[Cdecl]<int, int>)Proc("glGetString");
            _getStringi = (delegate* unmanaged[Cdecl]<int, int, int>)Proc("glGetStringi");
            _getTexImage = (delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)Proc("glGetTexImage");
            _getUniformBlockIndex = (delegate* unmanaged[Cdecl]<int, int, int>)Proc("glGetUniformBlockIndex");
            _getUniformLocation = (delegate* unmanaged[Cdecl]<int, int, int>)Proc("glGetUniformLocation");
            _linkProgram = (delegate* unmanaged[Cdecl]<int, void>)Proc("glLinkProgram");
            _pixelStorei = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glPixelStorei");
            _polygonMode = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glPolygonMode");
            _popDebugGroup = (delegate* unmanaged[Cdecl]<void>)Proc("glPopDebugGroup");
            _pushDebugGroup = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glPushDebugGroup");
            _readPixels = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, void>)Proc("glReadPixels");
            _scissor = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glScissor");
            _shaderSource = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glShaderSource");
            _stencilFunc = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glStencilFunc");
            _stencilMask = (delegate* unmanaged[Cdecl]<int, void>)Proc("glStencilMask");
            _stencilOp = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glStencilOp");
            _texImage2D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void>)Proc("glTexImage2D");
            _texImage3D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, void>)Proc("glTexImage3D");
            _texParameterf = (delegate* unmanaged[Cdecl]<int, int, float, void>)Proc("glTexParameterf");
            _texParameteri = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glTexParameteri");
            _texSubImage2D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, void>)Proc("glTexSubImage2D");
            _texSubImage3D = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, int, int, int, int, int, void>)Proc("glTexSubImage3D");
            _uniform1f = (delegate* unmanaged[Cdecl]<int, float, void>)Proc("glUniform1f");
            _uniform1fv = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glUniform1fv");
            _uniform1i = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glUniform1i");
            _uniform2f = (delegate* unmanaged[Cdecl]<int, float, float, void>)Proc("glUniform2f");
            _uniform3f = (delegate* unmanaged[Cdecl]<int, float, float, float, void>)Proc("glUniform3f");
            _uniform4f = (delegate* unmanaged[Cdecl]<int, float, float, float, float, void>)Proc("glUniform4f");
            _uniform4fv = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glUniform4fv");
            _uniformBlockBinding = (delegate* unmanaged[Cdecl]<int, int, int, void>)Proc("glUniformBlockBinding");
            _uniformMatrix4fv = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glUniformMatrix4fv");
            _useProgram = (delegate* unmanaged[Cdecl]<int, void>)Proc("glUseProgram");
            _vertexAttribDivisor = (delegate* unmanaged[Cdecl]<int, int, void>)Proc("glVertexAttribDivisor");
            _vertexAttribIPointer = (delegate* unmanaged[Cdecl]<int, int, int, int, int, void>)Proc("glVertexAttribIPointer");
            _vertexAttribPointer = (delegate* unmanaged[Cdecl]<int, int, int, int, int, int, void>)Proc("glVertexAttribPointer");
            _viewport = (delegate* unmanaged[Cdecl]<int, int, int, int, void>)Proc("glViewport");
        }

        public static GL GetApi(INativeContext ctx) => new(ctx);

        public void Dispose() { }

        private nint Proc(string name) => _ctx.TryGetProcAddress(name, out nint addr) ? addr : nint.Zero;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Ptr(void* p) => unchecked((int)(nint)p);

        public void ActiveTexture(TextureUnit texture)
        {
            if (_activeTexture != null) _activeTexture((int)texture);
        }

        public void AttachShader(uint program, uint shader)
        {
            if (_attachShader != null) _attachShader((int)program, (int)shader);
        }

        public void BindBuffer(BufferTargetARB target, uint buffer)
        {
            if (_bindBuffer != null) _bindBuffer((int)target, (int)buffer);
        }

        public void BindBufferBase(BufferTargetARB target, uint index, uint buffer)
        {
            if (_bindBufferBase != null) _bindBufferBase((int)target, (int)index, (int)buffer);
        }

        public void BindFramebuffer(FramebufferTarget target, uint framebuffer)
        {
            if (_bindFramebuffer != null) _bindFramebuffer((int)target, (int)framebuffer);
        }

        public void BindTexture(TextureTarget target, uint texture)
        {
            if (_bindTexture != null) _bindTexture((int)target, (int)texture);
        }

        public void BindVertexArray(uint array)
        {
            if (_bindVertexArray != null) _bindVertexArray((int)array);
        }

        public void BlendEquationSeparate(BlendEquationModeEXT modeRGB, BlendEquationModeEXT modeAlpha)
        {
            if (_blendEquationSeparate != null) _blendEquationSeparate((int)modeRGB, (int)modeAlpha);
        }

        public void BlendFuncSeparate(BlendingFactor sfactorRGB, BlendingFactor dfactorRGB, BlendingFactor sfactorAlpha, BlendingFactor dfactorAlpha)
        {
            if (_blendFuncSeparate != null) _blendFuncSeparate((int)sfactorRGB, (int)dfactorRGB, (int)sfactorAlpha, (int)dfactorAlpha);
        }

        public void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearBufferMask mask, BlitFramebufferFilter filter)
        {
            if (_blitFramebuffer != null) _blitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, (int)mask, (int)filter);
        }

        public void BufferData(BufferTargetARB target, nuint size, void* data, BufferUsageARB usage)
        {
            if (_bufferData != null) _bufferData((int)target, unchecked((int)size), Ptr(data), (int)usage);
        }

        public void BufferSubData(BufferTargetARB target, nint offset, nuint size, void* data)
        {
            if (_bufferSubData != null) _bufferSubData((int)target, unchecked((int)offset), unchecked((int)size), Ptr(data));
        }

        public GLEnum CheckFramebufferStatus(FramebufferTarget target)
            => _checkFramebufferStatus != null ? (GLEnum)_checkFramebufferStatus((int)target) : GLEnum.None;

        public void Clear(ClearBufferMask mask)
        {
            if (_clear != null) _clear((int)mask);
        }

        public void Clear(uint mask)
        {
            if (_clear != null) _clear((int)mask);
        }

        public void ClearColor(float red, float green, float blue, float alpha)
        {
            if (_clearColor != null) _clearColor(red, green, blue, alpha);
        }

        public void ClearDepth(float depth)
        {
            if (_clearDepthf != null) _clearDepthf(depth);
            else if (_clearDepth != null) _clearDepth(depth);
        }

        public void ClearDepth(double depth)
        {
            if (_clearDepthf != null) _clearDepthf((float)depth);
            else if (_clearDepth != null) _clearDepth(depth);
        }

        public void ClearStencil(int s)
        {
            if (_clearStencil != null) _clearStencil(s);
        }

        public void ColorMask(bool red, bool green, bool blue, bool alpha)
        {
            if (_colorMask != null) _colorMask(red ? 1 : 0, green ? 1 : 0, blue ? 1 : 0, alpha ? 1 : 0);
        }

        public void CompileShader(uint shader)
        {
            if (_compileShader != null) _compileShader((int)shader);
        }

        public void CompressedTexImage2D(TextureTarget target, int level, InternalFormat internalformat, uint width, uint height, int border, uint imageSize, void* data)
        {
            if (_compressedTexImage2D != null) _compressedTexImage2D((int)target, level, (int)internalformat, (int)width, (int)height, border, (int)imageSize, Ptr(data));
        }

        public void CompressedTexSubImage2D(GLEnum target, int level, int xoffset, int yoffset, uint width, uint height, GLEnum format, uint imageSize, void* data)
        {
            if (_compressedTexSubImage2D != null) _compressedTexSubImage2D((int)target, level, xoffset, yoffset, (int)width, (int)height, (int)format, (int)imageSize, Ptr(data));
        }

        public uint CreateProgram() => _createProgram != null ? (uint)_createProgram() : 0u;

        public uint CreateShader(ShaderType type) => _createShader != null ? (uint)_createShader((int)type) : 0u;

        public void CullFace(TriangleFace mode)
        {
            if (_cullFace != null) _cullFace((int)mode);
        }

        public void DeleteBuffer(uint buffer)
        {
            if (_deleteBuffers != null) _deleteBuffers(1, Ptr(&buffer));
        }

        public void DeleteFramebuffer(uint framebuffer)
        {
            if (_deleteFramebuffers != null) _deleteFramebuffers(1, Ptr(&framebuffer));
        }

        public void DeleteProgram(uint program)
        {
            if (_deleteProgram != null) _deleteProgram((int)program);
        }

        public void DeleteShader(uint shader)
        {
            if (_deleteShader != null) _deleteShader((int)shader);
        }

        public void DeleteTexture(uint texture)
        {
            if (_deleteTextures != null) _deleteTextures(1, Ptr(&texture));
        }

        public void DeleteVertexArray(uint array)
        {
            if (_deleteVertexArrays != null) _deleteVertexArrays(1, Ptr(&array));
        }

        public void DepthFunc(DepthFunction func)
        {
            if (_depthFunc != null) _depthFunc((int)func);
        }

        public void DepthMask(bool flag)
        {
            if (_depthMask != null) _depthMask(flag ? 1 : 0);
        }

        public void Disable(EnableCap cap)
        {
            if (_disable != null) _disable((int)cap);
        }

        public void DrawArrays(PrimitiveType mode, int first, uint count)
        {
            if (_drawArrays != null) _drawArrays((int)mode, first, (int)count);
        }

        public void DrawBuffers(uint n, ReadOnlySpan<GLEnum> bufs)
        {
            if (_drawBuffers == null || bufs.IsEmpty) return;
            fixed (GLEnum* ptr = bufs)
                _drawBuffers((int)n, Ptr(ptr));
        }

        public void DrawBuffers(uint n, GLEnum[] bufs)
        {
            if (_drawBuffers == null || bufs == null || bufs.Length == 0) return;
            fixed (GLEnum* ptr = bufs)
                _drawBuffers((int)n, Ptr(ptr));
        }

        public void DrawElements(PrimitiveType mode, uint count, DrawElementsType type, void* indices)
        {
            if (_drawElements != null) _drawElements((int)mode, (int)count, (int)type, Ptr(indices));
        }

        public void DrawElementsBaseVertex(PrimitiveType mode, uint count, DrawElementsType type, void* indices, int basevertex)
        {
            if (_drawElementsBaseVertex != null) _drawElementsBaseVertex((int)mode, (int)count, (int)type, Ptr(indices), basevertex);
        }

        public void DrawElementsInstanced(PrimitiveType mode, uint count, DrawElementsType type, void* indices, uint instancecount)
        {
            if (_drawElementsInstanced != null) _drawElementsInstanced((int)mode, (int)count, (int)type, Ptr(indices), (int)instancecount);
        }

        public void DrawElementsInstancedBaseVertexBaseInstance(PrimitiveType mode, uint count, DrawElementsType type, void* indices, uint instancecount, int basevertex, uint baseinstance)
        {
            if (_drawElementsInstancedBaseVertexBaseInstance != null)
                _drawElementsInstancedBaseVertexBaseInstance((int)mode, (int)count, (int)type, Ptr(indices), (int)instancecount, basevertex, (int)baseinstance);
        }

        public void Enable(EnableCap cap)
        {
            if (_enable != null) _enable((int)cap);
        }

        public void EnableVertexAttribArray(uint index)
        {
            if (_enableVertexAttribArray != null) _enableVertexAttribArray((int)index);
        }

        public void Finish()
        {
            if (_finish != null) _finish();
        }

        public void Flush()
        {
            if (_flush != null) _flush();
        }

        public void FramebufferTexture2D(FramebufferTarget target, FramebufferAttachment attachment, TextureTarget textarget, uint texture, int level)
        {
            if (_framebufferTexture2D != null) _framebufferTexture2D((int)target, (int)attachment, (int)textarget, (int)texture, level);
        }

        public void FrontFace(FrontFaceDirection mode)
        {
            if (_frontFace != null) _frontFace((int)mode);
        }

        public uint GenBuffer()
        {
            uint id = 0;
            if (_genBuffers != null) _genBuffers(1, Ptr(&id));
            return id;
        }

        public void GenerateMipmap(TextureTarget target)
        {
            if (_generateMipmap != null) _generateMipmap((int)target);
        }

        public uint GenFramebuffer()
        {
            uint id = 0;
            if (_genFramebuffers != null) _genFramebuffers(1, Ptr(&id));
            return id;
        }

        public uint GenTexture()
        {
            uint id = 0;
            if (_genTextures != null) _genTextures(1, Ptr(&id));
            return id;
        }

        public uint GenVertexArray()
        {
            uint id = 0;
            if (_genVertexArrays != null) _genVertexArrays(1, Ptr(&id));
            return id;
        }

        public string GetActiveUniform(uint program, uint index, out int size, out UniformType type)
        {
            size = 0;
            type = default;
            if (_getActiveUniform == null) return string.Empty;
            const int bufSize = 256;
            byte* nameBuf = stackalloc byte[bufSize];
            int length = 0;
            int uSize = 0;
            int uType = 0;
            _getActiveUniform((int)program, (int)index, bufSize, Ptr(&length), Ptr(&uSize), Ptr(&uType), Ptr(nameBuf));
            size = uSize;
            type = (UniformType)uType;
            if (length <= 0) return string.Empty;
            return Encoding.UTF8.GetString(nameBuf, Math.Min(length, bufSize - 1));
        }

        public void GetActiveUniformBlock(uint program, uint uniformBlockIndex, UniformBlockPName pname, out int paramsValue)
        {
            int val = 0;
            if (_getActiveUniformBlockiv != null)
                _getActiveUniformBlockiv((int)program, (int)uniformBlockIndex, (int)pname, Ptr(&val));
            paramsValue = val;
        }

        public void GetFloat(GLEnum pname, out float data)
        {
            float val = 0f;
            if (_getFloatv != null) _getFloatv((int)pname, Ptr(&val));
            data = val;
        }

        public int GetInteger(GLEnum pname)
        {
            int val = 0;
            if (_getIntegerv != null) _getIntegerv((int)pname, Ptr(&val));
            return val;
        }

        public void GetProgram(uint program, ProgramPropertyARB pname, out int paramsValue)
        {
            int val = 0;
            if (_getProgramiv != null) _getProgramiv((int)program, (int)pname, Ptr(&val));
            paramsValue = val;
        }

        public void GetProgramInfoLog(uint program, out string info)
        {
            GetProgram(program, ProgramPropertyARB.InfoLogLength, out int len);
            if (len <= 0 || _getProgramInfoLog == null)
            {
                info = string.Empty;
                return;
            }
            int cap = Math.Min(len + 1, 8192);
            byte[] buf = new byte[cap];
            fixed (byte* ptr = buf)
            {
                uint written = 0;
                _getProgramInfoLog((int)program, cap, Ptr(&written), Ptr(ptr));
                info = written == 0 ? string.Empty : Encoding.UTF8.GetString(buf, 0, (int)Math.Min(written, (uint)cap));
            }
        }

        public void GetProgramInfoLog(uint program, uint bufSize, out uint length, byte* infoLog)
        {
            uint written = 0;
            if (_getProgramInfoLog != null)
                _getProgramInfoLog((int)program, (int)bufSize, Ptr(&written), Ptr(infoLog));
            length = written;
        }

        public void GetShader(uint shader, ShaderParameterName pname, out int paramsValue)
        {
            int val = 0;
            if (_getShaderiv != null) _getShaderiv((int)shader, (int)pname, Ptr(&val));
            paramsValue = val;
        }

        public void GetShaderInfoLog(uint shader, out string info)
        {
            GetShader(shader, ShaderParameterName.InfoLogLength, out int len);
            if (len <= 0 || _getShaderInfoLog == null)
            {
                info = string.Empty;
                return;
            }
            int cap = Math.Min(len + 1, 8192);
            byte[] buf = new byte[cap];
            fixed (byte* ptr = buf)
            {
                uint written = 0;
                _getShaderInfoLog((int)shader, cap, Ptr(&written), Ptr(ptr));
                info = written == 0 ? string.Empty : Encoding.UTF8.GetString(buf, 0, (int)Math.Min(written, (uint)cap));
            }
        }

        public void GetShaderInfoLog(uint shader, uint bufSize, out uint length, byte* infoLog)
        {
            uint written = 0;
            if (_getShaderInfoLog != null)
                _getShaderInfoLog((int)shader, (int)bufSize, Ptr(&written), Ptr(infoLog));
            length = written;
        }

        public void GetTexImage(TextureTarget target, int level, PixelFormat format, PixelType type, void* pixels)
        {
            if (_getTexImage != null) _getTexImage((int)target, level, (int)format, (int)type, Ptr(pixels));
        }

        public uint GetUniformBlockIndex(uint program, string uniformBlockName)
        {
            if (_getUniformBlockIndex == null || string.IsNullOrEmpty(uniformBlockName))
                return 0xFFFFFFFFu;
            int maxLen = Encoding.UTF8.GetMaxByteCount(uniformBlockName.Length) + 1;
            if (maxLen <= 256)
            {
                byte* buf = stackalloc byte[maxLen];
                int n = Encoding.UTF8.GetBytes(uniformBlockName, new Span<byte>(buf, maxLen - 1));
                buf[n] = 0;
                return (uint)_getUniformBlockIndex((int)program, Ptr(buf));
            }
            byte[] heap = new byte[maxLen];
            int len = Encoding.UTF8.GetBytes(uniformBlockName, heap);
            heap[len] = 0;
            fixed (byte* ptr = heap)
                return (uint)_getUniformBlockIndex((int)program, Ptr(ptr));
        }

        public int GetUniformLocation(uint program, string name)
        {
            if (_getUniformLocation == null || string.IsNullOrEmpty(name))
                return -1;
            int maxLen = Encoding.UTF8.GetMaxByteCount(name.Length) + 1;
            if (maxLen <= 256)
            {
                byte* buf = stackalloc byte[maxLen];
                int n = Encoding.UTF8.GetBytes(name, new Span<byte>(buf, maxLen - 1));
                buf[n] = 0;
                return _getUniformLocation((int)program, Ptr(buf));
            }
            byte[] heap = new byte[maxLen];
            int len = Encoding.UTF8.GetBytes(name, heap);
            heap[len] = 0;
            fixed (byte* ptr = heap)
                return _getUniformLocation((int)program, Ptr(ptr));
        }

        public bool IsExtensionPresent(string extension)
        {
            if (string.IsNullOrEmpty(extension))
                return false;
            if (_extensions == null)
            {
                _extensions = new HashSet<string>(StringComparer.Ordinal);
                if (_getStringi != null)
                {
                    int count = GetInteger(GLEnum.NumExtensions);
                    for (int i = 0; i < count; i++)
                    {
                        int raw = _getStringi((int)GLEnum.Extensions, i);
                        string? ext = Marshal.PtrToStringUTF8((nint)(uint)raw);
                        if (!string.IsNullOrEmpty(ext))
                            _extensions.Add(ext);
                    }
                }
                if (_extensions.Count == 0 && _getString != null)
                {
                    int raw = _getString((int)GLEnum.Extensions);
                    string? all = Marshal.PtrToStringUTF8((nint)(uint)raw);
                    if (!string.IsNullOrEmpty(all))
                    {
                        foreach (string part in all.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            _extensions.Add(part);
                    }
                }
            }
            if (_extensions.Contains(extension))
                return true;
            if (extension.StartsWith("GL_", StringComparison.Ordinal))
                return _extensions.Contains(extension.Substring(3));
            return _extensions.Contains("GL_" + extension);
        }

        public void LinkProgram(uint program)
        {
            if (_linkProgram != null) _linkProgram((int)program);
        }

        public void PixelStore(PixelStoreParameter pname, int param)
        {
            if (_pixelStorei != null) _pixelStorei((int)pname, param);
        }

        public void PolygonMode(TriangleFace face, PolygonMode mode)
        {
            if (_polygonMode != null) _polygonMode((int)face, (int)mode);
        }

        public void PopDebugGroup()
        {
            if (_popDebugGroup != null) _popDebugGroup();
        }

        public void PushDebugGroup(DebugSource source, uint id, uint length, string message)
        {
            if (_pushDebugGroup == null || message == null) return;
            byte[] utf8 = Encoding.UTF8.GetBytes(message);
            fixed (byte* ptr = utf8)
                _pushDebugGroup((int)source, (int)id, utf8.Length, Ptr(ptr));
        }

        public void ReadPixels(int x, int y, uint width, uint height, PixelFormat format, PixelType type, void* pixels)
        {
            if (_readPixels != null) _readPixels(x, y, (int)width, (int)height, (int)format, (int)type, Ptr(pixels));
        }

        public void Scissor(int x, int y, uint width, uint height)
        {
            if (_scissor != null) _scissor(x, y, (int)width, (int)height);
        }

        public void ShaderSource(uint shader, string source)
        {
            if (_shaderSource == null) return;
            byte[] utf8 = Encoding.UTF8.GetBytes(source ?? string.Empty);
            int len = utf8.Length;
            fixed (byte* strPtr = utf8)
            {
                int strAddr = Ptr(strPtr);
                _shaderSource((int)shader, 1, Ptr(&strAddr), Ptr(&len));
            }
        }

        public void StencilFunc(StencilFunction func, int @ref, uint mask)
        {
            if (_stencilFunc != null) _stencilFunc((int)func, @ref, (int)mask);
        }

        public void StencilMask(uint mask)
        {
            if (_stencilMask != null) _stencilMask((int)mask);
        }

        public void StencilOp(StencilOp fail, StencilOp zfail, StencilOp zpass)
        {
            if (_stencilOp != null) _stencilOp((int)fail, (int)zfail, (int)zpass);
        }

        public void TexImage2D(TextureTarget target, int level, InternalFormat internalformat, uint width, uint height, int border, PixelFormat format, PixelType type, void* pixels)
        {
            if (_texImage2D != null) _texImage2D((int)target, level, (int)internalformat, (int)width, (int)height, border, (int)format, (int)type, Ptr(pixels));
        }

        public void TexImage3D(TextureTarget target, int level, InternalFormat internalformat, uint width, uint height, uint depth, int border, PixelFormat format, PixelType type, void* pixels)
        {
            if (_texImage3D != null) _texImage3D((int)target, level, (int)internalformat, (int)width, (int)height, (int)depth, border, (int)format, (int)type, Ptr(pixels));
        }

        public void TexParameter(TextureTarget target, GLEnum pname, int param)
        {
            if (_texParameteri != null) _texParameteri((int)target, (int)pname, param);
        }

        public void TexParameter(TextureTarget target, GLEnum pname, float param)
        {
            if (_texParameterf != null) _texParameterf((int)target, (int)pname, param);
        }

        public void TexSubImage2D(TextureTarget target, int level, int xoffset, int yoffset, uint width, uint height, PixelFormat format, PixelType type, void* pixels)
        {
            if (_texSubImage2D != null) _texSubImage2D((int)target, level, xoffset, yoffset, (int)width, (int)height, (int)format, (int)type, Ptr(pixels));
        }

        public void TexSubImage3D(TextureTarget target, int level, int xoffset, int yoffset, int zoffset, uint width, uint height, uint depth, PixelFormat format, PixelType type, void* pixels)
        {
            if (_texSubImage3D != null) _texSubImage3D((int)target, level, xoffset, yoffset, zoffset, (int)width, (int)height, (int)depth, (int)format, (int)type, Ptr(pixels));
        }

        public void Uniform1(int location, float v0)
        {
            if (_uniform1f != null) _uniform1f(location, v0);
        }

        public void Uniform1(int location, int v0)
        {
            if (_uniform1i != null) _uniform1i(location, v0);
        }

        public void Uniform1(int location, uint count, in float value)
        {
            if (_uniform1fv == null) return;
            fixed (float* ptr = &value)
                _uniform1fv(location, (int)count, Ptr(ptr));
        }

        public void Uniform2(int location, Vector2 value)
        {
            if (_uniform2f != null) _uniform2f(location, value.X, value.Y);
        }

        public void Uniform2(int location, Float2 value)
        {
            if (_uniform2f != null) _uniform2f(location, value.X, value.Y);
        }

        public void Uniform3(int location, Vector3 value)
        {
            if (_uniform3f != null) _uniform3f(location, value.X, value.Y, value.Z);
        }

        public void Uniform3(int location, Float3 value)
        {
            if (_uniform3f != null) _uniform3f(location, value.X, value.Y, value.Z);
        }

        public void Uniform4(int location, Vector4 value)
        {
            if (_uniform4f != null) _uniform4f(location, value.X, value.Y, value.Z, value.W);
        }

        public void Uniform4(int location, Float4 value)
        {
            if (_uniform4f != null) _uniform4f(location, value.X, value.Y, value.Z, value.W);
        }

        public void Uniform4(int location, uint count, in float value)
        {
            if (_uniform4fv == null) return;
            fixed (float* ptr = &value)
                _uniform4fv(location, (int)count, Ptr(ptr));
        }

        public void UniformBlockBinding(uint program, uint uniformBlockIndex, uint uniformBlockBinding)
        {
            if (_uniformBlockBinding != null) _uniformBlockBinding((int)program, (int)uniformBlockIndex, (int)uniformBlockBinding);
        }

        public void UniformMatrix4(int location, uint count, bool transpose, in float value)
        {
            if (_uniformMatrix4fv == null) return;
            fixed (float* ptr = &value)
                _uniformMatrix4fv(location, (int)count, transpose ? 1 : 0, Ptr(ptr));
        }

        public void UseProgram(uint program)
        {
            if (_useProgram != null) _useProgram((int)program);
        }

        public void VertexAttribDivisor(uint index, uint divisor)
        {
            if (_vertexAttribDivisor != null) _vertexAttribDivisor((int)index, (int)divisor);
        }

        public void VertexAttribIPointer(uint index, int size, GLEnum type, uint stride, void* pointer)
        {
            if (_vertexAttribIPointer != null) _vertexAttribIPointer((int)index, size, (int)type, (int)stride, Ptr(pointer));
        }

        public void VertexAttribPointer(uint index, int size, GLEnum type, bool normalized, uint stride, void* pointer)
        {
            if (_vertexAttribPointer != null) _vertexAttribPointer((int)index, size, (int)type, normalized ? 1 : 0, (int)stride, Ptr(pointer));
        }

        public void Viewport(int x, int y, uint width, uint height)
        {
            if (_viewport != null) _viewport(x, y, (int)width, (int)height);
        }
    }
}
#endif
