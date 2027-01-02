// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using XEngine.Runtime.AssetStreaming;

namespace XEngine.Editor.Build.Profiles;

/// <summary>
/// The writer supplies an independent list of pages referenced by the assets in this build.
/// Multiple assets can share one page. A file left behind by an older build is never enough
/// to add a page to the expected set.
/// </summary>
internal sealed class WorldPageClosure
{
    private readonly Dictionary<string, WorldPageInfo> _pages = new(StringComparer.Ordinal);

    internal int Count => _pages.Count;
    internal bool Contains(string relative) => _pages.ContainsKey(relative);

    internal void Record(WorldPageInfo page)
    {
        lock (_pages)
        {
            string path = page.Path;
            if (_pages.TryGetValue(path, out var other)
                && (other.StoredBytes != page.StoredBytes || other.Checksum != page.Checksum))
                throw new InvalidDataException($"Inconsistent world page references for {path}.");
            _pages[path] = page;
        }
    }

    internal void Verify(string payloadRoot)
    {
        if (_pages.Count == 0) return; // Existing asset/package rules still apply to all entries.
        string content = Path.Combine(payloadRoot, "Content");
        string directory = Path.Combine(content, "WorldPages");
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Expected a WorldPages directory in Content.");
        var missing = new HashSet<string>(_pages.Keys, StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFileSystemEntries(directory))
        {
            string path = Path.GetRelativePath(content, file).Replace('\\', '/');
            if (!missing.Remove(path) || (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException($"Unexpected world page entry: Content/{path}");
            WorldPageInfo page = _pages[path];
            using var input = File.OpenRead(file);
            if (input.Length != page.StoredBytes || new Guid(SHA256.HashData(input).AsSpan(0, 16)) != page.Id)
                throw new InvalidDataException($"Damaged world page: Content/{path}");
        }
        foreach (string path in missing)
            throw new InvalidDataException($"Missing world page: Content/{path}");
    }
}
