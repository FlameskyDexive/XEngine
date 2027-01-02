// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Tilemaps.Editor;

// Matching only runs on edits and source changes. No GPU readback, scene traversal or rewriting brushes.
internal sealed class TileAtlasRemap
{
    private const int Bytes = 16;
    internal readonly int[] Targets;
    private readonly byte[] _next;
    internal readonly int Count;

    internal static byte[] Read(AssetRef<Texture2D> atlas, int cols, int rows)
    {
        if (atlas.IsExplicitNull || Project.Current is not { } project) return [];
        var file = new FileInfo(Path.Combine(project.CachePath, $"{atlas.AssetID}.asset"));
        if (!file.Exists) return [];
        try
        {
            var data = EchoObject.ReadFromBinary(file);
            if ((TextureImageFormat)data["ImageFormat"].IntValue is not
                (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb)) return [];
            return Fingerprint(data["Data"].ByteArrayValue, (int)data["Width"].UIntValue,
                (int)data["Height"].UIntValue, cols, rows);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static byte[] Fingerprint(byte[] rgba, int width, int height, int cols, int rows)
    {
        if (cols <= 0 || rows <= 0 || width <= 0 || height <= 0 || width % cols != 0 || height % rows != 0 ||
            (long)width * height * 4 != rgba.Length || (long)cols * rows > 1048576) return [];
        var result = new byte[cols * rows * Bytes];
        int w = width / cols, h = height / rows;
        var tile = new byte[8 + w * h * 4];
        BitConverter.TryWriteBytes(tile.AsSpan(), w);
        BitConverter.TryWriteBytes(tile.AsSpan(4), h);
        Span<byte> hash = stackalloc byte[32];
        for (int i = 0; i < cols * rows; i++)
        {
            int first = ((height - 1 - i / cols * h) * width + i % cols * w) * 4;
            for (int y = 0; y < h; y++)
                rgba.AsSpan(first - y * width * 4, w * 4).CopyTo(tile.AsSpan(8 + y * w * 4));
            SHA256.HashData(tile, hash);
            hash[..Bytes].CopyTo(result.AsSpan(i * Bytes));
        }
        return result;
    }

    internal TileAtlasRemap(int oldCount, TileAtlasLayout? layout, byte[] previous, int count, byte[] next)
    {
        _next = next;
        Count = count;
        Targets = new int[layout is { Slots.Length: > 0 } ? layout.Slots.Length : oldCount];
        Array.Fill(Targets, -1);
        var unique = new Dictionary<Guid, int>();
        if (next.Length == count * Bytes)
            for (int i = 0; i < count; i++)
            {
                var key = new Guid(next.AsSpan(i * Bytes, Bytes));
                if (!unique.TryAdd(key, i)) unique[key] = -1;
            }
        for (int id = 0; id < Targets.Length; id++)
        {
            int slot = layout?.Resolve(id) ?? id;
            if (slot < 0) { Targets[id] = -2; continue; } // already intentionally empty
            if (slot >= previous.Length / Bytes) continue;
            var original = previous.AsSpan(slot * Bytes, Bytes);
            if (slot < next.Length / Bytes && original.SequenceEqual(next.AsSpan(slot * Bytes, Bytes)))
                Targets[id] = slot;
            else if (unique.TryGetValue(new Guid(original), out int match)) Targets[id] = match;
        }
    }

    internal int Missing => Array.IndexOf(Targets, -1);
    internal int UnresolvedCount
    {
        get
        {
            int unresolved = 0;
            foreach (int slot in Targets) if (slot == -1) unresolved++;
            return unresolved;
        }
    }

    internal TileAtlasLayout Finish()
    {
        if (Missing >= 0) throw new InvalidOperationException("Resolve missing tiles before applying.");
        var claimed = new bool[Count];
        int length = Targets.Length + Count;
        foreach (int target in Targets)
            if (target >= 0 && !claimed[target]) { claimed[target] = true; length--; }
        int[] slots = new int[length];
        int offset = 0;
        foreach (int target in Targets) slots[offset++] = Math.Max(-1, target);
        for (int i = 0; i < Count; i++) if (!claimed[i]) slots[offset++] = i;
        bool identity = true;
        for (int i = 0; i < length; i++) if (slots[i] != i) { identity = false; break; }
        return new TileAtlasLayout { Slots = identity ? [] : slots, Fingerprints = _next };
    }
}
