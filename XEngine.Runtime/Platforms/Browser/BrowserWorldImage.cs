// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if XENGINE_WEB
using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>Browser-owned bitmap. The native shim copies the source before returning,
/// and closes an async result even if the view was cancelled in the meantime.</summary>
internal abstract unsafe class BrowserWorldImage(int key) : IWorldImageJob
{
    private const string Library = "xengine_web_image";

    [DllImport(Library, EntryPoint = "xengine_web_begin_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BeginDecode(byte* encoded, int length, int width, int height, int flip);

    [DllImport(Library, EntryPoint = "xengine_web_check_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CheckDecode(int key);

    [DllImport(Library, EntryPoint = "xengine_web_release_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ReleaseImage(int key);

    internal static int Start(ReadOnlySpan<byte> encoded, int width, int height, bool flip)
    {
        fixed (byte* data = encoded)
            return BeginDecode(data, encoded.Length, width, height, flip ? 1 : 0);
    }

    protected int Key { get; private set; } = key;
    public bool Pending => CheckDecode(Key) == 0;
    public bool Failed => CheckDecode(Key) < 0;

    public abstract bool CopyTo(Texture2D destination, int firstRow, int rowCount);

    public void Dispose()
    {
        if (Key != 0) ReleaseImage(Key);
        Key = 0;
    }
}
#endif
