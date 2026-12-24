// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace XEngine.Runtime.Resources;

/// <summary>
/// Helper class for loading embedded resources from the XEngine.Runtime assembly.
/// Transparently decompresses build-time Brotli (<c>.br</c>) or GZip (<c>.gz</c>) embedded
/// resources into seekable streams so callers never need to know whether a resource is stored raw
/// or compressed inside the assembly.
/// </summary>
internal static class EmbeddedResources
{
    private static readonly Assembly RuntimeAssembly = Assembly.GetExecutingAssembly();
    private static readonly string[] CachedResourceNames = RuntimeAssembly.GetManifestResourceNames();

    /// <summary>
    /// Gets a seekable stream for an embedded resource by logical path.
    /// </summary>
    public static Stream GetStream(string resourcePath)
    {
        if (!TryGetResourceName(resourcePath, out string? resourceName, out CompressionKind compression) ||
            resourceName == null)
        {
            throw new FileNotFoundException($"Embedded resource '{resourcePath}' not found.");
        }

        Stream raw = RuntimeAssembly.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Failed to load embedded resource '{resourceName}'.");

        if (compression == CompressionKind.None)
            return raw;

        try
        {
            using (raw)
            using (Stream decompressor = compression == CompressionKind.Brotli
                ? new BrotliStream(raw, CompressionMode.Decompress, leaveOpen: true)
                : new GZipStream(raw, CompressionMode.Decompress, leaveOpen: true))
            {
                var output = new MemoryStream();
                decompressor.CopyTo(output);
                output.Position = 0;
                return output;
            }
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Reads an embedded resource as UTF-8 text.
    /// </summary>
    public static string ReadAllText(string resourcePath)
    {
        using Stream stream = GetStream(resourcePath);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Checks if an embedded resource exists (raw or compressed).
    /// </summary>
    public static bool Exists(string resourcePath)
    {
        return TryGetResourceName(resourcePath, out _, out _);
    }

    internal static string[] GetAllResourceNames() => CachedResourceNames;

    private static bool TryGetResourceName(
        string resourcePath,
        out string? resourceName,
        out CompressionKind compression)
    {
        resourceName = null;
        compression = CompressionKind.None;
        if (string.IsNullOrWhiteSpace(resourcePath))
            return false;

        string normalized = resourcePath.Replace('\\', '/');
        string dottedPath = "." + normalized.Replace('/', '.').TrimStart('.');
        int slash = normalized.LastIndexOf('/');
        string lastSegment = slash >= 0 ? normalized.Substring(slash + 1) : normalized;
        string dotLastSegment = "." + lastSegment;

        // 1. Prefer full dotted-path match (distinguishes subdirectory resources like ShaderLibrary/Core.hlsl).
        if (TryFindSuffix(dottedPath, out resourceName, out compression))
            return true;

        // 2. Fall back to last segment match (e.g. ".XEngineCG.hlsl" or ".Standard.shader").
        if (TryFindSuffix(dotLastSegment, out resourceName, out compression))
            return true;

        // 3. Final fallback: bare file name match.
        return TryFindSuffix(lastSegment, out resourceName, out compression);
    }

    private static bool TryFindSuffix(
        string suffix,
        out string? resourceName,
        out CompressionKind compression)
    {
        string brSuffix = suffix + ".br";
        string gzSuffix = suffix + ".gz";

        for (int i = 0; i < CachedResourceNames.Length; i++)
        {
            string candidate = CachedResourceNames[i];
            if (candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                resourceName = candidate;
                compression = CompressionKind.None;
                return true;
            }
            if (candidate.EndsWith(brSuffix, StringComparison.OrdinalIgnoreCase))
            {
                resourceName = candidate;
                compression = CompressionKind.Brotli;
                return true;
            }
            if (candidate.EndsWith(gzSuffix, StringComparison.OrdinalIgnoreCase))
            {
                resourceName = candidate;
                compression = CompressionKind.GZip;
                return true;
            }
        }

        resourceName = null;
        compression = CompressionKind.None;
        return false;
    }

    private enum CompressionKind : byte
    {
        None = 0,
        Brotli = 1,
        GZip = 2,
    }
}
