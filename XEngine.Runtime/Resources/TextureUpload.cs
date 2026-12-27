// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Resources;

// Producers decode on the asset thread. Only the frame pump and explicit blocking loads
// consume pixels. Metal owns the staged pixels after command submission.
internal sealed class TextureUpload(Texture2D target, Memory<byte> pixels, int mipCount,
    bool generateMips, TextureMin min, TextureMag mag)
{
    private const int ChunkBytes = 512 * 1024;
    private static readonly ConcurrentQueue<TextureUpload> s_queue = new();
    private int _offset;
    private int _mip;

    // Submit only reads from this memory and drops its reference on completion.
    // Never wait for a synchronous join on another thread just to retain source pixels.
    internal ReadOnlyMemory<byte> BorrowPixels()
    {
        if (mipCount != 0 || !Monitor.TryEnter(this)) return default;
        try { return Finished ? default : pixels; }
        finally { Monitor.Exit(this); }
    }

    internal void Enqueue() => s_queue.Enqueue(this);

    internal static void Tick()
    {
        if (s_queue.IsEmpty) return;
        long start = Stopwatch.GetTimestamp();
        int budget = Math.Max(1, AssetLoadingConfig.TextureUploadBytesPerFrame);
        int remaining = budget;
        while (s_queue.TryPeek(out var upload))
        {
            try
            {
                int used = upload.Submit(Math.Min(ChunkBytes, remaining), remaining == budget, blocking: false);
                if (used < 0) break; // No more complete rows or mip levels fit this frame.
                remaining -= used;
            }
            catch (Exception ex)
            {
                Debug.LogError($"Texture upload failed: {ex}");
            }
            if (upload.Finished) s_queue.TryDequeue(out _);
            if (remaining <= 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= AssetLoadingConfig.TextureUploadBudgetMilliseconds)
                break;
        }
    }

    private bool Finished => target.IsDisposed || target.PendingUpload != this;

    // An EnsureLoaded caller may join a partially uploaded request on a different thread.
    internal void Complete()
    {
        while (!Finished) Submit(int.MaxValue, true, blocking: true);
    }

    private int Submit(int budget, bool allowOversize, bool blocking)
    {
        // An explicit synchronous caller may be finishing a large upload on the
        // loader thread. Never spend the frame waiting to acquire its lock.
        if (blocking) Monitor.Enter(this);
        else if (!Monitor.TryEnter(this)) return -1;
        try
        {
            if (Finished) return 0;
            try
            {
                int bytes;
                if (mipCount != 0)
                {
                    uint width = Math.Max(1u, target.Width >> _mip);
                    uint height = Math.Max(1u, target.Height >> _mip);
                    bytes = Texture.GetDataSize(target.ImageFormat, width, height);
                    if (!allowOversize && bytes > budget) return -1;
                    Graphics.CompressedTexImage2D(target.Handle, _mip++, width, height, pixels.Span.Slice(_offset, bytes));
                }
                else
                {
                    int stride = checked((int)target.Width * Texture.GetBytesPerPixel(target.ImageFormat));
                    if (!allowOversize && stride > budget) return -1;
                    int rows = Math.Min((pixels.Length - _offset) / stride, Math.Max(1, budget / stride));
                    bytes = rows * stride;
                    var data = pixels.Slice(_offset, bytes);
                    if (!blocking && Graphics.BackendDevice?.Backend == GraphicsBackend.Metal)
                    {
                        // EncodeUpdateTexture2D copies the source into command storage.
                        // Metal retains its blit resource and later mip/draw submissions
                        // use the same ordered queue. No CPU fence per strip is needed.
                        using var cmd = Graphics.GetCommandBuffer("Texture.StreamRows");
                        cmd.EncodeUpdateTexture2D(target.Handle, 0, 0, _offset / stride,
                            target.Width, (uint)rows, data.Span);
                        Graphics.Submit(cmd);
                    }
                    else
                        target.SetData(data, 0, _offset / stride, target.Width, (uint)rows);
                }
                _offset += bytes;
                if (_offset == pixels.Length)
                {
                    if (generateMips && mipCount == 0) target.GenerateMipmaps();
                    target.SetTextureFilters(min, mag);
                    pixels = default;
                    target.PendingUpload = null;
                }
                return bytes;
            }
            catch
            {
                target.Dispose();
                throw;
            }
        }
        finally { Monitor.Exit(this); }
    }

    internal void ReleasePixels()
    {
        lock (this)
        {
            pixels = default;
            if (target.PendingUpload == this) target.PendingUpload = null;
        }
    }

    internal static void Clear()
    {
        while (s_queue.TryDequeue(out var upload)) upload.Discard();
    }

    private void Discard()
    {
        lock (this)
            if (!Finished) target.Dispose();
    }
}
