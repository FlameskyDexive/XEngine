// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace XEngine.Editor.Packaging;

/// <summary>
/// Path sanitization, Zip-Slip protection, cross-platform reserved-name validation, case-collision
/// detection, and streaming SHA-256 helpers for .xenginepackage archives.
/// </summary>
public static class PackagePathSafety
{
    private static readonly HashSet<string> s_windowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<char> s_forbiddenSegmentChars = new()
    {
        '<', '>', ':', '"', '|', '?', '*'
    };

    /// <summary>
    /// Validates and normalizes an asset-relative path (relative to <c>Assets/</c>) using forward slashes.
    /// Rejects rooted paths, <c>..</c> traversal, control/illegal characters, Windows reserved names,
    /// and trailing <c>.meta</c>.
    /// </summary>
    public static bool TryNormalizeAssetPath(string? rawPath, out string normalized, out string? error, bool allowMetaSuffix = false)
    {
        normalized = "";
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Path is empty.";
            return false;
        }

        string candidate = rawPath.Replace('\\', '/').Trim();
        while (candidate.StartsWith("./", StringComparison.Ordinal))
            candidate = candidate[2..];

        if (candidate.Length == 0)
        {
            error = "Path is empty.";
            return false;
        }

        if (candidate[0] == '/' || Path.IsPathRooted(rawPath) || Path.IsPathRooted(candidate))
        {
            error = $"Rooted path is not allowed: '{rawPath}'.";
            return false;
        }

        // Reject Windows drive prefix like "C:foo" even when Path.IsPathRooted behaves differently on POSIX.
        if (candidate.Length >= 2 && char.IsAsciiLetter(candidate[0]) && candidate[1] == ':')
        {
            error = $"Drive-qualified path is not allowed: '{rawPath}'.";
            return false;
        }

        string[] segments = candidate.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || seg == "." || seg == "..")
            {
                error = $"Invalid path segment '{seg}' in '{rawPath}'.";
                return false;
            }

            if (seg.EndsWith(' ') || seg.EndsWith('.'))
            {
                error = $"Path segment cannot end with space or dot: '{seg}'.";
                return false;
            }

            for (int c = 0; c < seg.Length; c++)
            {
                char ch = seg[c];
                if (ch < 32 || s_forbiddenSegmentChars.Contains(ch))
                {
                    error = $"Illegal character in path segment '{seg}'.";
                    return false;
                }
            }

            int dot = seg.IndexOf('.');
            string stem = dot >= 0 ? seg[..dot] : seg;
            if (s_windowsReservedNames.Contains(stem))
            {
                error = $"Windows reserved device name is not allowed: '{seg}'.";
                return false;
            }
        }

        string result = string.Join('/', segments);
        if (!allowMetaSuffix && result.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Asset path must not target a .meta file directly: '{result}'.";
            return false;
        }

        normalized = result;
        return true;
    }

    /// <summary>
    /// Validates and normalizes an optional import root prefix (empty is allowed and means Assets root).
    /// </summary>
    public static bool TryNormalizeOptionalRootPrefix(string? rawPrefix, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        if (string.IsNullOrWhiteSpace(rawPrefix))
            return true;

        string trimmed = rawPrefix.Replace('\\', '/').Trim().Trim('/');
        if (trimmed.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["Assets/".Length..];
        else if (trimmed.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            return true;

        if (trimmed.Length == 0)
            return true;

        return TryNormalizeAssetPath(trimmed, out normalized, out error);
    }

    /// <summary>
    /// Validates a single settings file name (must be a flat <c>*.yaml</c> file with no subdirectories).
    /// </summary>
    public static bool TryNormalizeSettingsFileName(string? rawFileName, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        if (string.IsNullOrWhiteSpace(rawFileName))
        {
            error = "Settings file name is empty.";
            return false;
        }

        if (rawFileName.Contains('/') || rawFileName.Contains('\\'))
        {
            error = $"Settings file name must not contain directory separators: '{rawFileName}'.";
            return false;
        }

        if (!TryNormalizeAssetPath(rawFileName, out string clean, out error))
            return false;

        if (!clean.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Settings file must have .yaml extension: '{clean}'.";
            return false;
        }

        normalized = clean;
        return true;
    }

    /// <summary>
    /// Resolves <paramref name="normalizedRelPath"/> underneath <paramref name="rootDir"/>, rejecting
    /// Zip-Slip escapes and symlink/reparse-point traversal along existing ancestors.
    /// </summary>
    public static bool TryResolveSafeChildPath(string rootDir, string normalizedRelPath, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;

        if (string.IsNullOrWhiteSpace(rootDir))
        {
            error = "Root directory is empty.";
            return false;
        }

        if (!TryNormalizeAssetPath(normalizedRelPath, out string cleanRel, out error, allowMetaSuffix: true))
            return false;

        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        string rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        string combined = Path.GetFullPath(Path.Combine(fullRoot, cleanRel.Replace('/', Path.DirectorySeparatorChar)));

        if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Path escapes destination root: '{normalizedRelPath}'.";
            return false;
        }

        // Check existing path chain for symlinks / junctions / reparse points.
        if (Directory.Exists(fullRoot) && IsReparsePoint(fullRoot))
        {
            error = $"Destination root is a reparse point/symlink: '{fullRoot}'.";
            return false;
        }

        string current = fullRoot;
        string[] segments = cleanRel.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (Path.Exists(current) && IsReparsePoint(current))
            {
                error = $"Target path traverses a symlink/reparse point: '{current}'.";
                return false;
            }
        }

        fullPath = combined;
        return true;
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Detects paths in a package that differ only by case (e.g. <c>Foo/Bar.png</c> and <c>foo/bar.png</c>),
    /// which collide on Windows/macOS filesystems.
    /// </summary>
    public static List<(string FirstPath, string ConflictingPath)> FindCaseInsensitivePathCollisions(IEnumerable<string> normalizedPaths)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var collisions = new List<(string, string)>();
        foreach (string path in normalizedPaths)
        {
            if (seen.TryGetValue(path, out string? existing))
            {
                collisions.Add((existing, path));
            }
            else
            {
                seen[path] = path;
            }
        }
        return collisions;
    }

    /// <summary>Computes lowercase hex SHA-256 of a file using streaming IO (no full-file RAM buffer).</summary>
    public static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan);
        return ComputeStreamSha256Hex(stream);
    }

    /// <summary>Computes lowercase hex SHA-256 of a stream sequentially.</summary>
    public static string ComputeStreamSha256Hex(Stream stream)
    {
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Computes lowercase hex SHA-256 of an in-memory span.</summary>
    public static string ComputeBytesSha256Hex(ReadOnlySpan<byte> data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexStringLower(hash);
    }
}
