// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if XENGINE_WEB
using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Backends.WebGPU;

public sealed unsafe partial class WebGPUGraphicsDevice : IWorldImageDevice
{
    [DllImport("xengine_webgpu", EntryPoint = "xengine_webgpu_begin_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BeginDecode(byte* encoded, int length, int width, int height);

    [DllImport("xengine_webgpu", EntryPoint = "xengine_webgpu_check_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CheckDecode(int key);

    [DllImport("xengine_webgpu", EntryPoint = "xengine_webgpu_write_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CopyImage(int key, nint queue, nint texture, int y, int rows);

    [DllImport("xengine_webgpu", EntryPoint = "xengine_webgpu_release_image", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ReleaseImage(int key);

    private sealed class DecodedImage(WebGPUGraphicsDevice device, int key) : IWorldImageJob
    {
        private int _key = key;
        public bool Pending => CheckDecode(_key) == 0;
        public bool Failed => CheckDecode(_key) < 0;

        public bool CopyTo(Texture2D destination, int firstRow, int rowCount)
            => device.Textures.TryGetValue(destination.Handle.Handle, out var resource)
                && CopyImage(_key, device.NativeQueue, resource.Texture, firstRow, rowCount) != 0;

        public void Dispose()
        {
            if (_key != 0) ReleaseImage(_key);
            _key = 0;
        }
    }

    IWorldImageJob? IWorldImageDevice.BeginImage(ReadOnlySpan<byte> encoded, int width, int height)
    {
        fixed (byte* data = encoded)
        {
            int key = BeginDecode(data, encoded.Length, width, height);
            return key == 0 ? null : new DecodedImage(this, key);
        }
    }
}
#endif
