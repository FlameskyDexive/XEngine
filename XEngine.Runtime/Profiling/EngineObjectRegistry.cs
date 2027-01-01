// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Profiling;

/// <summary>One live <see cref="EngineObject"/> observed during a memory snapshot.</summary>
public readonly record struct MemoryEngineObjectEntry(
    int InstanceId,
    string TypeName,
    string Name,
    string AssetPath,
    Guid AssetId,
    long EstimatedBytes,
    bool IsDisposedZombie,
    bool IsUntrackedRuntime,
    int TextureWidth,
    int TextureHeight,
    bool HasMipmaps,
    string TextureFormat);

/// <summary>
/// Lightweight weak-reference registry of all live <see cref="EngineObject"/> instances.
/// Never roots objects (GC collects normally), periodically compacts dead weak slots, and
/// surfaces both untracked runtime GPU leaks and disposed-but-still-rooted zombie objects.
/// </summary>
public static class EngineObjectRegistry
{
    private const int InitialCompactionThreshold = 2048;

    private static readonly object s_gate = new();
    private static readonly List<WeakReference<EngineObject>> s_entries = new(512);
    private static int s_nextCompactionAt = InitialCompactionThreshold;

    internal static void Register(EngineObject obj)
    {
        lock (s_gate)
        {
            if (s_entries.Count >= s_nextCompactionAt)
                CompactLocked();
            s_entries.Add(new WeakReference<EngineObject>(obj));
        }
    }

    /// <summary>Returns the number of currently tracked weak slots (may include recently collected objects).</summary>
    public static int TrackedSlotCount
    {
        get
        {
            lock (s_gate) return s_entries.Count;
        }
    }

    /// <summary>Compacts dead weak references and returns a full snapshot of all live <see cref="EngineObject"/>s.</summary>
    public static MemoryEngineObjectEntry[] CaptureSnapshot()
    {
        List<EngineObject> alive;
        lock (s_gate)
        {
            alive = new List<EngineObject>(s_entries.Count);
            int write = 0;
            for (int i = 0; i < s_entries.Count; i++)
            {
                WeakReference<EngineObject> wr = s_entries[i];
                if (wr.TryGetTarget(out EngineObject? target) && target != null)
                {
                    s_entries[write++] = wr;
                    alive.Add(target);
                }
            }
            if (write < s_entries.Count)
                s_entries.RemoveRange(write, s_entries.Count - write);
            s_nextCompactionAt = Math.Max(InitialCompactionThreshold, s_entries.Count * 2);
        }

        var result = new MemoryEngineObjectEntry[alive.Count];
        for (int i = 0; i < alive.Count; i++)
        {
            EngineObject obj = alive[i];
            bool disposed = obj.IsDisposed;
            long bytes = disposed ? obj.CachedPayloadBytes : AssetMemory.EstimateBytes(obj);
            bool isGpuResource = obj is Texture or RenderTexture or Mesh or AudioClip;
            bool untrackedRuntime = !disposed && isGpuResource && obj.AssetID == Guid.Empty;

            int texW = 0, texH = 0;
            bool hasMips = false;
            string texFmt = string.Empty;
            if (!disposed)
            {
                if (obj is Texture2D t2)
                {
                    texW = (int)t2.Width;
                    texH = (int)t2.Height;
                    hasMips = t2.IsMipmapped;
                    texFmt = t2.ImageFormat.ToString();
                }
                else if (obj is RenderTexture rt)
                {
                    texW = rt.Width;
                    texH = rt.Height;
                    hasMips = false;
                    texFmt = rt.InternalTextures is { Length: > 0 } && rt.InternalTextures[0] != null
                        ? rt.InternalTextures[0].ImageFormat.ToString()
                        : (rt.InternalDepth != null ? rt.InternalDepth.ImageFormat.ToString() : "RenderTexture");
                }
                else if (obj is Cubemap cm)
                {
                    texW = (int)cm.Size;
                    texH = (int)cm.Size;
                    hasMips = cm.MipLevels > 1;
                    texFmt = cm.ImageFormat.ToString();
                }
            }

            result[i] = new MemoryEngineObjectEntry(
                obj.InstanceID,
                obj.GetType().Name,
                obj.Name ?? string.Empty,
                obj.AssetPath ?? string.Empty,
                obj.AssetID,
                Math.Max(0, bytes),
                disposed,
                untrackedRuntime,
                texW,
                texH,
                hasMips,
                texFmt);
        }
        return result;
    }

    private static void CompactLocked()
    {
        int write = 0;
        for (int i = 0; i < s_entries.Count; i++)
        {
            WeakReference<EngineObject> wr = s_entries[i];
            if (wr.TryGetTarget(out _))
                s_entries[write++] = wr;
        }
        if (write < s_entries.Count)
            s_entries.RemoveRange(write, s_entries.Count - write);
        s_nextCompactionAt = Math.Max(InitialCompactionThreshold, s_entries.Count * 2);
    }
}
