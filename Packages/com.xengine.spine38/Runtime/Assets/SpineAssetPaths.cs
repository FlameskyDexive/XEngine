using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XEngine.Spine38;

/// <summary>File-name and content sniffing for Spine 3.8 source assets.</summary>
public static class SpineAssetPaths
{
    public const string AtlasTxtSuffix = ".atlas.txt";
    public const string SkelBytesSuffix = ".skel.bytes";

    private const int MaxSniffBytes = 1024 * 1024;

    public static bool IsAtlasTxtFileName(string path)
        => Path.GetFileName(path).EndsWith(AtlasTxtSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool IsSkelBytesFileName(string path)
        => Path.GetFileName(path).EndsWith(SkelBytesSuffix, StringComparison.OrdinalIgnoreCase);

    public static string GetDisplayName(string path)
    {
        string file = Path.GetFileName(path);
        if (file.EndsWith(AtlasTxtSuffix, StringComparison.OrdinalIgnoreCase))
            return file[..^AtlasTxtSuffix.Length];
        if (file.EndsWith(SkelBytesSuffix, StringComparison.OrdinalIgnoreCase))
            return file[..^SkelBytesSuffix.Length];
        return Path.GetFileNameWithoutExtension(file);
    }

    public static string GetSkeletonStem(string path)
    {
        string file = Path.GetFileName(path);
        if (file.EndsWith(SkelBytesSuffix, StringComparison.OrdinalIgnoreCase))
            return file[..^SkelBytesSuffix.Length];
        return Path.GetFileNameWithoutExtension(file);
    }

    public static string? FindSiblingAtlas(string skeletonPath)
    {
        List<string> atlases = FindSiblingAtlases(skeletonPath);
        return atlases.Count > 0 ? atlases[0] : null;
    }

    /// <summary>
    /// Discovers one or more sibling <c>.atlas</c> / <c>.atlas.txt</c> files for a skeleton
    /// (supports exact stem match, multi-atlas prefix matches like <c>hero_1.atlas</c> / <c>hero_2.atlas</c>,
    /// and sole-atlas folder fallback).
    /// </summary>
    public static List<string> FindSiblingAtlases(string skeletonPath)
    {
        var results = new List<string>();
        string? dir = Path.GetDirectoryName(skeletonPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return results;

        string stem = GetSkeletonStem(skeletonPath);
        string exactAtlas = Path.Combine(dir, stem + ".atlas");
        if (File.Exists(exactAtlas))
            results.Add(exactAtlas);

        string exactAtlasTxt = Path.Combine(dir, stem + AtlasTxtSuffix);
        if (File.Exists(exactAtlasTxt))
            results.Add(exactAtlasTxt);

        // Multi-atlas prefix matches: e.g. boss.json + boss_0.atlas / boss_1.atlas (or boss-pma.atlas).
        string[] allAtlas = Directory.GetFiles(dir, "*.atlas");
        Array.Sort(allAtlas, StringComparer.OrdinalIgnoreCase);
        string[] allAtlasTxt = Directory.GetFiles(dir, "*" + AtlasTxtSuffix);
        Array.Sort(allAtlasTxt, StringComparer.OrdinalIgnoreCase);

        if (results.Count == 0)
        {
            string prefixDash = stem + "-";
            string prefixUnderscore = stem + "_";
            AddMatchingPrefix(allAtlas, prefixDash, prefixUnderscore, results);
            if (results.Count == 0)
                AddMatchingPrefix(allAtlasTxt, prefixDash, prefixUnderscore, results);
        }

        // Sole-atlas directory fallback (e.g. spineboy-ess.json + spineboy-pma.atlas).
        if (results.Count == 0)
        {
            if (allAtlas.Length == 1)
                results.Add(allAtlas[0]);
            else if (allAtlas.Length == 0 && allAtlasTxt.Length == 1)
                results.Add(allAtlasTxt[0]);
        }

        return results;
    }

    private static void AddMatchingPrefix(string[] candidates, string prefixA, string prefixB, List<string> dest)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            string fileName = Path.GetFileName(candidates[i]);
            if (fileName.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase))
            {
                dest.Add(candidates[i]);
            }
        }
    }

    public static bool FileLooksLikeSpineJson(string path)
        => TryReadSniffText(path, out string text) && LooksLikeSpineJson(text);

    public static bool FileLooksLikeSpine38Json(string path)
        => TryReadSniffText(path, out string text)
           && LooksLikeSpineJson(text)
           && LooksLikeSpine38Version(text);

    public static bool FileLooksLikeSpine38Version(string path)
        => TryReadSniffText(path, out string text) && LooksLikeSpine38Version(text);

    public static bool LooksLikeSpineJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        if (i >= text.Length || text[i] != '{') return false;
        return text.Contains("\"skeleton\"", StringComparison.Ordinal)
            && text.Contains("\"bones\"", StringComparison.Ordinal)
            && text.Contains("\"slots\"", StringComparison.Ordinal);
    }

    public static bool LooksLikeSpine38Version(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.Contains("\"spine\":\"3.8", StringComparison.Ordinal)
            || text.Contains("\"spine\": \"3.8", StringComparison.Ordinal);
    }

    private static bool TryReadSniffText(string path, out string text)
    {
        text = "";
        if (!File.Exists(path))
            return false;

        try
        {
            using FileStream stream = File.OpenRead(path);
            int toRead = (int)Math.Min(stream.Length, MaxSniffBytes);
            if (toRead <= 0)
                return false;

            byte[] buffer = new byte[toRead];
            int read = 0;
            while (read < toRead)
            {
                int chunk = stream.Read(buffer, read, toRead - read);
                if (chunk <= 0) break;
                read += chunk;
            }
            if (read <= 0)
                return false;

            int start = read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            text = Encoding.UTF8.GetString(buffer, start, read - start);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
