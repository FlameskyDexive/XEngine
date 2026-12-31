// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if XENGINE_WEB
using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Platforms.Browser;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Backends.WebGPU;

public sealed partial class WebGPUGraphicsDevice : IWorldImageDevice
{
    [DllImport("xengine_webgpu", EntryPoint = "xengine_webgpu_write_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CopyImage(int key, nint queue, nint texture, int y, int rows);

    private sealed class DecodedImage(WebGPUGraphicsDevice device, int key) : BrowserWorldImage(key)
    {
        public override bool CopyTo(Texture2D destination, int firstRow, int rowCount)
            => device.Textures.TryGetValue(destination.Handle.Handle, out var resource)
                && CopyImage(Key, device.QueueForWrite(), resource.Texture, firstRow, rowCount) != 0;
    }

    IWorldImageJob? IWorldImageDevice.BeginImage(ReadOnlySpan<byte> encoded, int width, int height)
    {
        int key = BrowserWorldImage.Start(encoded, width, height, flip: false);
        return key == 0 ? null : new DecodedImage(this, key);
    }
}
#endif
