// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace XEngine.Editor.Packaging;

public readonly record struct ResolvedCompanionFile(string RelativePath, string ArchiveName, string AbsolutePath);

public sealed class CompanionResolutionResult
{
    /// <summary>Untracked sidecar files packaged inside the owner asset's <c>companions/</c> bucket.</summary>
    public List<ResolvedCompanionFile> Companions { get; } = new();

    /// <summary>Tracked asset paths referenced via text directives (e.g. shader #include, glTF URI, OBJ mtllib)
    /// that should be promoted to normal asset dependencies rather than duplicated as companions.</summary>
    public List<string> TrackedAssetDependencies { get; } = new();
}

/// <summary>
/// Explicitly resolves sidecar/companion files and text-directive file references for multi-file
/// asset formats (.gltf, .obj, .shader/.slang/.hlsl/.glsl, Spine skeletons).
/// Replaces heuristic directory scanning so unrelated files in the same folder are never bundled.
/// </summary>
public static partial class PackageCompanionResolver
{
    [GeneratedRegex("\"uri\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex GltfUriRegex();

    [GeneratedRegex(@"^\s*#\s*include\s+""([^""]+)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ShaderIncludeRegex();

    public static CompanionResolutionResult Resolve(
        string assetsRoot,
        string absoluteAssetPath,
        Func<string, bool> isTrackedAsset)
    {
        var result = new CompanionResolutionResult();
        if (string.IsNullOrWhiteSpace(assetsRoot) || string.IsNullOrWhiteSpace(absoluteAssetPath) || !File.Exists(absoluteAssetPath))
            return result;

        string fullAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetsRoot));
        string assetDir = Path.GetDirectoryName(Path.GetFullPath(absoluteAssetPath)) ?? fullAssetsRoot;
        string ext = Path.GetExtension(absoluteAssetPath).ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(absoluteAssetPath);
        string fileName = Path.GetFileName(absoluteAssetPath);

        var candidateAbsPaths = new List<string>();
        var seenAbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(absoluteAssetPath)
        };

        void TryAddCandidate(string candidatePath)
        {
            try
            {
                string full = Path.GetFullPath(candidatePath);
                if (!File.Exists(full)) return;
                if (full.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return;
                if (PackagePathSafety.IsReparsePoint(full)) return;
                if (!IsStrictlyInside(full, fullAssetsRoot)) return;
                if (seenAbs.Add(full))
                    candidateAbsPaths.Add(full);
            }
            catch { /* ignore malformed relative references */ }
        }

        switch (ext)
        {
            case ".gltf":
                TryAddCandidate(Path.Combine(assetDir, baseName + ".bin"));
                try
                {
                    string gltfText = File.ReadAllText(absoluteAssetPath);
                    foreach (Match match in GltfUriRegex().Matches(gltfText))
                    {
                        string uri = match.Groups[1].Value;
                        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                            || uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                            || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            continue;
                        TryAddCandidate(Path.Combine(assetDir, Uri.UnescapeDataString(uri)));
                    }
                }
                catch { }
                break;

            case ".obj":
                var mtlFiles = new List<string>();
                string defaultMtl = Path.Combine(assetDir, baseName + ".mtl");
                if (File.Exists(defaultMtl))
                {
                    TryAddCandidate(defaultMtl);
                    mtlFiles.Add(defaultMtl);
                }
                try
                {
                    foreach (string line in File.ReadLines(absoluteAssetPath))
                    {
                        if (line.StartsWith("mtllib ", StringComparison.OrdinalIgnoreCase))
                        {
                            string mtlName = line["mtllib ".Length..].Trim();
                            if (mtlName.Length > 0)
                            {
                                string mtlPath = Path.Combine(assetDir, mtlName);
                                if (File.Exists(mtlPath))
                                {
                                    TryAddCandidate(mtlPath);
                                    mtlFiles.Add(mtlPath);
                                }
                            }
                        }
                    }

                    // Also inspect referenced .mtl files for map_* textures.
                    for (int i = 0; i < mtlFiles.Count; i++)
                    {
                        string mtlDir = Path.GetDirectoryName(mtlFiles[i]) ?? assetDir;
                        foreach (string mtlLine in File.ReadLines(mtlFiles[i]))
                        {
                            string trimmed = mtlLine.Trim();
                            if (!trimmed.StartsWith("map_", StringComparison.OrdinalIgnoreCase)
                                && !trimmed.StartsWith("bump ", StringComparison.OrdinalIgnoreCase)
                                && !trimmed.StartsWith("disp ", StringComparison.OrdinalIgnoreCase))
                                continue;

                            int space = trimmed.LastIndexOf(' ');
                            if (space > 0 && space + 1 < trimmed.Length)
                            {
                                string texToken = trimmed[(space + 1)..].Trim();
                                if (texToken.Length > 0)
                                    TryAddCandidate(Path.Combine(mtlDir, texToken));
                            }
                        }
                    }
                }
                catch { }
                break;

            case ".shader":
            case ".slang":
            case ".hlsl":
            case ".glsl":
            case ".cginc":
                try
                {
                    string shaderText = File.ReadAllText(absoluteAssetPath);
                    foreach (Match match in ShaderIncludeRegex().Matches(shaderText))
                    {
                        string inc = match.Groups[1].Value.Trim();
                        if (inc.Length == 0 || Path.IsPathRooted(inc)) continue;

                        string relToShader = Path.Combine(assetDir, inc);
                        if (File.Exists(relToShader))
                            TryAddCandidate(relToShader);
                        else
                        {
                            string relToAssets = Path.Combine(fullAssetsRoot, inc);
                            if (File.Exists(relToAssets))
                                TryAddCandidate(relToAssets);
                        }
                    }
                }
                catch { }
                break;

            case ".skel":
            case ".bytes":
            case ".json":
                // Spine skeletons often pair "<name>.skel.bytes" or "<name>.json" with "<name>.atlas" / "<name>.atlas.txt".
                string spineStem = fileName.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase)
                    ? fileName[..^".skel.bytes".Length]
                    : baseName;
                if (fileName.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase) || ext == ".skel")
                {
                    TryAddCandidate(Path.Combine(assetDir, spineStem + ".atlas"));
                    TryAddCandidate(Path.Combine(assetDir, spineStem + ".atlas.txt"));
                }
                break;
        }

        for (int i = 0; i < candidateAbsPaths.Count; i++)
        {
            string abs = candidateAbsPaths[i];
            string relToAssets = Path.GetRelativePath(fullAssetsRoot, abs).Replace('\\', '/');
            if (!PackagePathSafety.TryNormalizeAssetPath(relToAssets, out string cleanRel, out _))
                continue;

            if (isTrackedAsset(cleanRel))
            {
                result.TrackedAssetDependencies.Add(cleanRel);
            }
            else
            {
                // Keep archive name relative to asset directory when under it; otherwise use Assets-relative path.
                string archiveName = IsStrictlyInside(abs, assetDir)
                    ? Path.GetRelativePath(assetDir, abs).Replace('\\', '/')
                    : cleanRel;
                if (PackagePathSafety.TryNormalizeAssetPath(archiveName, out string cleanArchive, out _, allowMetaSuffix: true))
                    result.Companions.Add(new ResolvedCompanionFile(cleanRel, cleanArchive, abs));
            }
        }

        return result;
    }

    private static bool IsStrictlyInside(string fullPath, string fullRoot)
    {
        string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
