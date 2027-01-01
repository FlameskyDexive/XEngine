// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using XEngine.Editor.Projects.Build;

namespace XEngine.LocalSql.Editor.Build;

/// <summary>
/// Post-build verifier ensuring the target player platform ships the exact SHA-256-pinned
/// SQLite3 Multiple Ciphers native binary from <c>Native/native-manifest.json</c>.
/// </summary>
public sealed class LocalSqlBuildPostProcessor : IBuildPostProcessor
{
    public string Owner => "com.xengine.localsql";

    public List<string> Process(BuildPostContext context)
    {
        var errors = new List<string>();
        if (!LocalSqlEditorUtil.TryLocatePackage(out string packageRoot, errors))
            return errors;

        string manifestPath = Path.Combine(packageRoot, "Native", "native-manifest.json");
        if (!File.Exists(manifestPath))
        {
            errors.Add("com.xengine.localsql Native/native-manifest.json is missing.");
            return errors;
        }

        string platformKey = context.Platform.ToLowerInvariant() switch
        {
            "windows" or "win64" or "win-x64" or "xengine.desktop" => "windows-x64",
            "xengine.harmonyos" or "harmonyos" => "harmonyos-arm64",
            _ => string.Empty,
        };
        if (string.IsNullOrEmpty(platformKey))
            return errors;

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (!doc.RootElement.TryGetProperty("platforms", out JsonElement platforms) ||
            !platforms.TryGetProperty(platformKey, out JsonElement entry))
        {
            errors.Add($"native-manifest.json has no entry for '{platformKey}'.");
            return errors;
        }

        string libRel = entry.GetProperty("library").GetString() ?? string.Empty;
        string pinnedSha = entry.GetProperty("sha256").GetString() ?? string.Empty;

        string output = File.Exists(context.OutputDirectory)
            ? Path.GetDirectoryName(context.OutputDirectory) ?? context.OutputDirectory
            : context.OutputDirectory;

        string binaryToCheck = platformKey == "windows-x64"
            ? Path.Combine(output, "runtimes", "win-x64", "native", Path.GetFileName(libRel))
            : Path.Combine(packageRoot, libRel.Replace('/', Path.DirectorySeparatorChar));

        if (!File.Exists(binaryToCheck))
        {
            errors.Add($"Missing native library '{binaryToCheck}' for platform '{context.Platform}'.");
            return errors;
        }

        string actualSha = LocalSqlEditorUtil.ComputeSha256(binaryToCheck);
        if (!string.Equals(actualSha, pinnedSha, StringComparison.OrdinalIgnoreCase))
            errors.Add($"SHA-256 mismatch for '{libRel}': expected {pinnedSha}, got {actualSha}.");

        return errors;
    }
}
