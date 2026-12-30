// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if XENGINE_WEB
using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Platforms.Browser;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Backends.WebGL2;

public sealed partial class WebGL2GraphicsDevice : IWorldImageDevice
{
    [DllImport("xengine_webgl2", EntryPoint = "xengine_webgl2_write_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CopyImage(int key, uint texture, int y, int rows);

    private sealed class DecodedImage(int key) : BrowserWorldImage(key)
    {
        public override bool CopyTo(Texture2D destination, int firstRow, int rowCount)
            => CopyImage(Key, destination.Handle.Handle, firstRow, rowCount) != 0;
    }

    IWorldImageJob? IWorldImageDevice.BeginImage(ReadOnlySpan<byte> encoded, int width, int height)
    {
        int key = BrowserWorldImage.Start(encoded, width, height, flip: true);
        return key == 0 ? null : new DecodedImage(key);
    }
}
#endif
