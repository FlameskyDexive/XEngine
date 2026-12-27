// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Editor.Projects;

namespace XEngine.Editor.Packaging;

/// <summary>
/// Central registry of current XEngine asset schema versions stamped into exported
/// <c>.xenginepackage</c> manifests and consulted during import compatibility analysis and migration.
/// Bump a key here whenever a breaking Echo document layout change requires an
/// <see cref="IPackageAssetMigrator"/> step.
/// </summary>
public static class PackageSchemaRegistry
{
    public const int CurrentEchoFormatVersion = 1;

    public const string MaterialColorEncodingKey = "material.colorEncoding";
    public const string PrefabSchemaKey = "prefab.schema";
    public const string SceneSchemaKey = "scene.schema";
    public const string ShaderGraphSchemaKey = "shaderGraph.schema";
    public const string VfxGraphSchemaKey = "vfxGraph.schema";
    public const string AnimatorSchemaKey = "animator.schema";
    public const string ProjectSettingsSchemaKey = "projectSettings.schema";

    private static readonly Dictionary<string, int> s_currentSchemas = new(StringComparer.Ordinal)
    {
        [MaterialColorEncodingKey] = 2,
        [PrefabSchemaKey] = 1,
        [SceneSchemaKey] = 3,
        [ShaderGraphSchemaKey] = 1,
        [VfxGraphSchemaKey] = 1,
        [AnimatorSchemaKey] = 1,
        [ProjectSettingsSchemaKey] = 1,
    };

    public static IReadOnlyDictionary<string, int> CurrentSchemas => s_currentSchemas;

    /// <summary>
    /// Builds a <see cref="PackageEngineInfo"/> populated from the running editor version and
    /// current asset schema table.
    /// </summary>
    public static PackageEngineInfo CreateCurrentEngineInfo(string? minEngineVersionOverride = null)
    {
        string canonical = EditorApplication.CanonicalEngineVersion;
        string display = EditorApplication.EngineVersion;
        string? minVer = null;

        if (!string.IsNullOrWhiteSpace(minEngineVersionOverride))
        {
            minVer = EngineVersion.TryParse(minEngineVersionOverride, out var parsedMin)
                ? parsedMin.Canonical
                : minEngineVersionOverride.Trim();
        }
        else if (EngineVersion.TryParse(canonical, out var current))
        {
            // Default minimum engine baseline: same Major.Minor line (e.g. 1.2.5-f1 -> 1.2.0).
            minVer = $"{current.Major}.{current.Minor}.0";
        }

        var schemas = new Dictionary<string, int>(s_currentSchemas.Count, StringComparer.Ordinal);
        foreach (var kvp in s_currentSchemas)
            schemas[kvp.Key] = kvp.Value;

        return new PackageEngineInfo
        {
            ExportedVersion = canonical,
            ExportedDisplayVersion = display,
            MinEngineVersion = minVer,
            EchoFormatVersion = CurrentEchoFormatVersion,
            SchemaVersions = schemas,
        };
    }
}
