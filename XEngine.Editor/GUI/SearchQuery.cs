// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

namespace XEngine.Editor.GUI;

/// <summary>
/// Parsed asset-search query speaking Unity's Project-search dialect: bare words are
/// case-insensitive name substrings (AND), <c>t:Type</c> filters by type identity (OR),
/// <c>l:Label</c> filters by asset label (OR across filters, case-insensitive substring matching).
/// </summary>
public sealed class SearchQuery
{
    public readonly List<string> Names = new();
    public readonly List<string> Types = new();
    public readonly List<string> Labels = new();
    public AssetImportLogFlags ImportLogFlags { get; private set; }

    public bool IsEmpty => Names.Count == 0 && Types.Count == 0 && Labels.Count == 0 && ImportLogFlags == AssetImportLogFlags.None;

    public static SearchQuery Parse(string? text)
    {
        var query = new SearchQuery();
        if (string.IsNullOrWhiteSpace(text)) return query;
        foreach (string raw in Tokens(text))
        {
            if (raw.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
            {
                string value = DecodeToken(raw[2..]);
                if (value.Length > 0) query.Types.Add(value);
            }
            else if (raw.StartsWith("l:", StringComparison.OrdinalIgnoreCase))
            {
                string value = DecodeToken(raw[2..]);
                if (value.Length > 0) query.Labels.Add(value);
            }
            else if (TryImportLogToken(raw, out var flags))
                query.ImportLogFlags = flags;
            else
            {
                string value = DecodeToken(raw);
                if (value.Length > 0) query.Names.Add(value);
            }
        }
        return query;
    }

    internal static bool TryImportLogToken(string token, out AssetImportLogFlags flags)
    {
        flags = AssetImportLogFlags.None;
        // Unity7 SearchUtility uses exact lowercase keywords; the final recognized i token wins.
        if (!token.StartsWith("i:", StringComparison.Ordinal) && !token.StartsWith("i=", StringComparison.Ordinal)) return false;
        flags = token[2..] switch
        {
            "errors" => AssetImportLogFlags.Error,
            "warnings" => AssetImportLogFlags.Warning,
            "all" => AssetImportLogFlags.Error | AssetImportLogFlags.Warning,
            _ => AssetImportLogFlags.None,
        };
        return flags != AssetImportLogFlags.None;
    }

    public bool MatchesImportLog(AssetImportLogFlags flags)
        => ImportLogFlags == AssetImportLogFlags.None || (ImportLogFlags & flags) != 0;

    // Retain completed tokens' spelling so changing one filter preserves other terms.
    internal static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        int start = -1;
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (start < 0)
            {
                if (char.IsWhiteSpace(c)) continue;
                start = i;
            }
            if (quoted && c == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\')) { i++; continue; }
            if (c == '"') quoted = !quoted;
            if (!quoted && char.IsWhiteSpace(c))
            {
                tokens.Add(text[start..i]);
                start = -1;
            }
        }
        if (start >= 0)
        {
            string token = text[start..];
            if (quoted)
            {
                // Menu additions must start a new term, even during unfinished typing.
                // Preserve a final unpaired backslash before adding the closing quote.
                int trailingSlashes = 0;
                for (int i = token.Length - 1; i >= 0 && token[i] == '\\'; i--) trailingSlashes++;
                if ((trailingSlashes & 1) != 0) token += "\\";
                token += "\"";
            }
            tokens.Add(token);
        }
        return tokens;
    }

    internal static string DecodeToken(string raw)
    {
        if (!raw.Contains('"')) return raw;
        var value = new StringBuilder(raw.Length);
        bool quoted = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (quoted && c == '\\' && i + 1 < raw.Length && (raw[i + 1] == '"' || raw[i + 1] == '\\'))
            { value.Append(raw[++i]); continue; }
            if (c == '"') { quoted = !quoted; continue; }
            value.Append(c);
        }
        return value.ToString();
    }

    internal static string FilterToken(string prefix, string value)
    {
        foreach (char c in value)
            if (char.IsWhiteSpace(c) || c == '"' || c == '\\')
                return prefix + "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return prefix + value;
    }

    public bool Matches(string name, string typeLabel, IReadOnlyList<string>? labels, string? extension = null, Type? assetType = null)
    {
        for (int i = 0; i < Names.Count; i++)
            if (!name.Contains(Names[i], StringComparison.OrdinalIgnoreCase))
                return false;

        if (Types.Count != 0)
        {
            bool any = false;
            for (int i = 0; i < Types.Count; i++)
                if (MatchesType(Types[i], typeLabel, extension, assetType)) { any = true; break; }
            if (!any) return false;
        }

        if (Labels.Count != 0)
        {
            bool any = false;
            if (labels != null)
                for (int i = 0; i < Labels.Count && !any; i++)
                    for (int j = 0; j < labels.Count; j++)
                        if (labels[j].Contains(Labels[i], StringComparison.OrdinalIgnoreCase)) { any = true; break; }
            if (!any) return false;
        }
        return true;
    }

    private static bool MatchesType(string filter, string typeLabel, string? extension, Type? assetType)
    {
        // Model is an importer category, not the PrefabAsset runtime class of an FBX root.
        // Sub-assets omit extension and therefore retain their own independent type identity.
        if (filter.Equals("Model", StringComparison.OrdinalIgnoreCase) && extension != null)
            return IsModelExtension(extension);
        if (filter.Equals("Prefab", StringComparison.OrdinalIgnoreCase) && IsModelExtension(extension)) return false;
        if (typeLabel.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        for (var type = assetType?.BaseType; type != null; type = type.BaseType)
            if (type.Name.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        // Unity display groups retain their query spelling while matching engine equivalents.
        return filter.Equals("Prefab", StringComparison.OrdinalIgnoreCase)
                && (typeLabel.Equals("PrefabAsset", StringComparison.OrdinalIgnoreCase)
                    || typeLabel.Equals("PrefabNormal", StringComparison.OrdinalIgnoreCase)
                    || typeLabel.Equals("PrefabModel", StringComparison.OrdinalIgnoreCase))
            || filter.Equals("Scene", StringComparison.OrdinalIgnoreCase)
                && typeLabel.Equals("SceneAsset", StringComparison.OrdinalIgnoreCase)
            || filter.Equals("Font", StringComparison.OrdinalIgnoreCase)
                && typeLabel.Equals("FontAsset", StringComparison.OrdinalIgnoreCase)
            || filter.Equals("Texture", StringComparison.OrdinalIgnoreCase)
                && (typeLabel.Equals("Texture2D", StringComparison.OrdinalIgnoreCase)
                    || typeLabel.Equals("Cubemap", StringComparison.OrdinalIgnoreCase)
                    || typeLabel.Equals("RenderTexture", StringComparison.OrdinalIgnoreCase))
            || filter.Equals("Script", StringComparison.OrdinalIgnoreCase)
                && (typeLabel.Equals("ScriptAsset", StringComparison.OrdinalIgnoreCase)
                    || typeLabel.Equals("MonoScript", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase))
            || filter.Equals("Shader", StringComparison.OrdinalIgnoreCase)
                && typeLabel.Equals("ShaderGraphAsset", StringComparison.OrdinalIgnoreCase)
            || filter.Equals("VisualEffectAsset", StringComparison.OrdinalIgnoreCase)
                && typeLabel.Equals("VfxGraphAsset", StringComparison.OrdinalIgnoreCase)
            || filter.Equals("PhysicsMaterial", StringComparison.OrdinalIgnoreCase)
                && typeLabel.Equals("PhysicMaterial", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsModelExtension(string? extension)
        => string.Equals(extension, ".fbx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".obj", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase);
}
