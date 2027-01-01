// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using XEngine.Editor.Projects.Build;

namespace XEngine.LocalSql.Editor.Build;

/// <summary>
/// HarmonyOS Stage-project contributor copying <c>libxengine_sqlite3mc.so</c> into
/// <c>entry/libs/&lt;abi&gt;/</c> and validating its SHA-256 against <c>Native/native-manifest.json</c>.
/// </summary>
public sealed class LocalSqlHarmonyOSContributor : IHarmonyOSStageProjectContributor
{
    public string Owner => "com.xengine.localsql";

    public List<string> Contribute(HarmonyOSStageProjectContext context)
    {
        var errors = new List<string>();
        if (!LocalSqlEditorUtil.TryLocatePackage(out string packageRoot, errors))
            return errors;

        string manifestKey = string.Equals(context.Abi, "x86_64", StringComparison.OrdinalIgnoreCase)
            ? "harmonyos-x86_64"
            : "harmonyos-arm64";
        string stageAbiDir = string.Equals(context.Abi, "x86_64", StringComparison.OrdinalIgnoreCase)
            ? "x86_64"
            : "arm64-v8a";

        string manifestPath = Path.Combine(packageRoot, "Native", "native-manifest.json");
        if (!File.Exists(manifestPath))
        {
            errors.Add("com.xengine.localsql Native/native-manifest.json is missing.");
            return errors;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (!doc.RootElement.TryGetProperty("platforms", out JsonElement platforms) ||
            !platforms.TryGetProperty(manifestKey, out JsonElement entry))
        {
            errors.Add($"native-manifest.json has no entry for '{manifestKey}'. Run Native/build-harmonyos.ps1.");
            return errors;
        }

        string libRel = entry.GetProperty("library").GetString() ?? string.Empty;
        string pinnedSha = entry.GetProperty("sha256").GetString() ?? string.Empty;
        string srcPath = Path.Combine(packageRoot, libRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(srcPath))
        {
            errors.Add($"Missing HarmonyOS native library '{srcPath}'. Run Native/build-harmonyos.ps1.");
            return errors;
        }

        string actualSha = LocalSqlEditorUtil.ComputeSha256(srcPath);
        if (!string.Equals(actualSha, pinnedSha, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"HarmonyOS native library SHA-256 mismatch: expected {pinnedSha}, got {actualSha}.");
            return errors;
        }

        string targetDir = Path.Combine(context.StageProjectDirectory, "entry", "libs", stageAbiDir);
        Directory.CreateDirectory(targetDir);
        File.Copy(srcPath, Path.Combine(targetDir, "libxengine_sqlite3mc.so"), overwrite: true);
        return errors;
    }
}
