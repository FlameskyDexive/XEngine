// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Runtime;
using Projects = XEngine.Editor.Projects;

namespace XEngine.GAS.Editor;

/// <summary>Shared asset discovery, creation, persistence, and panel navigation helpers for GAS editors.</summary>
internal static class GasEditorUtil
{
    public readonly struct AssetItem
    {
        public readonly Guid Guid;
        public readonly string Name;
        public readonly string RelativePath;
        public readonly Type AssetType;

        public AssetItem(Guid guid, string name, string relativePath, Type assetType)
        {
            Guid = guid;
            Name = name;
            RelativePath = relativePath;
            AssetType = assetType;
        }
    }

    public static void CollectAssetsOfType(Type type, List<AssetItem> results)
    {
        results.Clear();
        EditorAssetBackend? backend = EditorAssetBackend.Instance;
        if (backend == null)
            return;

        foreach (var entry in backend.FindAllOfType(type))
        {
            string relPath = backend.GuidToPath(entry.guid) ?? entry.name;
            results.Add(new AssetItem(entry.guid, entry.name, relPath, entry.assetType));
        }

        // Insertion sort by Name (no LINQ OrderBy).
        for (int i = 1; i < results.Count; i++)
        {
            AssetItem key = results[i];
            int j = i - 1;
            while (j >= 0 && string.Compare(results[j].Name, key.Name, StringComparison.OrdinalIgnoreCase) > 0)
            {
                results[j + 1] = results[j];
                j--;
            }
            results[j + 1] = key;
        }
    }

    public static T? FindFirstAsset<T>() where T : EngineObject
    {
        EditorAssetBackend? backend = EditorAssetBackend.Instance;
        if (backend == null)
            return null;

        foreach (var entry in backend.FindAllOfType(typeof(T)))
        {
            if (AssetDatabase.Get(entry.guid) is T found && !found.IsDisposed)
                return found;
        }
        return null;
    }

    public static T? CreateAsset<T>(string relativeDir, string fileNameWithoutExt) where T : ScriptableObject
    {
        EditorAssetBackend? backend = EditorAssetBackend.Instance;
        Projects.Project? project = Projects.Project.Current;
        if (backend == null || project == null)
            return null;

        string cleanDir = NormalizeAssetsRelativeDir(relativeDir);
        string absDir = Path.Combine(project.AssetsPath, cleanDir);
        Directory.CreateDirectory(absDir);

        string safeName = SanitizeFileName(fileNameWithoutExt);
        string candidate = safeName;
        int suffix = 1;
        while (File.Exists(Path.Combine(absDir, candidate + ".asset")))
            candidate = $"{safeName}_{suffix++}";

        string relPath = string.IsNullOrEmpty(cleanDir)
            ? candidate + ".asset"
            : cleanDir + "/" + candidate + ".asset";

        T asset = ScriptableObject.CreateInstance<T>();
        asset.Name = candidate;
        backend.CreateAsset(asset, relPath);
        return asset;
    }

    public static bool SaveAsset(EngineObject? obj)
    {
        if (obj is null || obj.IsDisposed)
            return false;

        EditorAssetBackend? backend = EditorAssetBackend.Instance;
        if (backend != null)
        {
            backend.SaveAsset(obj);
            return true;
        }

        string? path = obj.AssetPath;
        if (!string.IsNullOrEmpty(path))
        {
            EchoObject echo = Serializer.Serialize(obj, TypeMode.Aggressive);
            File.WriteAllText(path, echo.WriteToString());
            return true;
        }
        return false;
    }

    public static GasSettingsAsset? FindOrCreateSettings()
    {
        GasSettingsAsset? existing = FindFirstAsset<GasSettingsAsset>();
        if (existing is not null && !existing.IsDisposed)
            return existing;
        return CreateAsset<GasSettingsAsset>("GAS", "GasSettings");
    }

    public static GameplayTagRegistryAsset? FindOrCreateTagRegistry()
    {
        GameplayTagRegistryAsset? existing = FindFirstAsset<GameplayTagRegistryAsset>();
        if (existing is not null && !existing.IsDisposed)
            return existing;
        GasSettingsAsset? settings = FindFirstAsset<GasSettingsAsset>();
        string root = settings is not null && !settings.IsDisposed ? settings.ConfigRootPath : "Assets/GAS";
        return CreateAsset<GameplayTagRegistryAsset>(root, "GameplayTagRegistry");
    }

    public static GameplayCueTableAsset? FindOrCreateCueTable()
    {
        GameplayCueTableAsset? existing = FindFirstAsset<GameplayCueTableAsset>();
        if (existing is not null && !existing.IsDisposed)
            return existing;
        GasSettingsAsset? settings = FindFirstAsset<GasSettingsAsset>();
        string root = settings is not null && !settings.IsDisposed ? settings.ConfigRootPath : "Assets/GAS";
        return CreateAsset<GameplayCueTableAsset>(root, "GameplayCueTable");
    }

    public static string NormalizeAssetsRelativeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "GAS";
        string norm = path.Replace('\\', '/').Trim().Trim('/');
        if (norm.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            return "";
        if (norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            norm = norm.Substring("Assets/".Length);
        return norm;
    }

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "NewGasAsset";

        Span<char> buf = stackalloc char[Math.Min(name.Length, 128)];
        int w = 0;
        for (int i = 0; i < name.Length && w < buf.Length; i++)
        {
            char c = name[i];
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')
                buf[w++] = c;
            else if (char.IsWhiteSpace(c))
                buf[w++] = '_';
        }
        return w == 0 ? "NewGasAsset" : new string(buf.Slice(0, w));
    }

    public static void OpenWorkbench() => EditorApplication.Instance?.OpenPanel(typeof(GasWorkbenchWindow));
    public static void OpenAggregator() => EditorApplication.Instance?.OpenPanel(typeof(GasAssetAggregatorWindow));
    public static void OpenDebugger() => EditorApplication.Instance?.OpenPanel(typeof(GasRuntimeDebuggerWindow));

    public static void OpenTimelineEditor(TimelineAbilityAsset? asset = null)
    {
        EditorApplication? app = EditorApplication.Instance;
        if (app == null) return;
        app.OpenPanel(typeof(TimelineAbilityEditorWindow));
        if (asset is not null && !asset.IsDisposed && app.FindOpenPanel(typeof(TimelineAbilityEditorWindow)) is TimelineAbilityEditorWindow win)
            win.SetAsset(asset);
    }
}
