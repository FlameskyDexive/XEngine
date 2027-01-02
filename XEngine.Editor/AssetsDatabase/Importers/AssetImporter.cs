using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Runtime;

namespace XEngine.Editor.Importers;

/// <summary>
/// Attribute to register an importer for specific file extensions.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ImporterForAttribute : Attribute
{
    public string[] Extensions { get; }

    /// <summary>
    /// Importer selection priority for extensions handled by more than one importer. Higher values
    /// win. Equal priorities are reported as registration conflicts so discovery order can never
    /// silently decide which importer owns an asset type.
    /// </summary>
    public int Priority { get; set; }

    public ImporterForAttribute(params string[] extensions) => Extensions = extensions;
}

/// <summary>
/// Base class for all asset importers. Each importer handles specific file types
/// and converts raw files into runtime EngineObjects via the ImportContext.
/// During import (or when retrieved via <see cref="GetAtPath"/>), the importer is bound to its
/// asset path, GUID, <see cref="MetaSettings"/>, and <see cref="UserData"/> so user
/// <see cref="AssetPostprocessor"/> scripts can inspect and mutate strongly-typed settings.
/// </summary>
public abstract class AssetImporter
{
    /// <summary>Project-rooted asset path (e.g. <c>"Assets/Textures/Hero.png"</c> or <c>"Packages/..."</c>).</summary>
    public string AssetPath { get; internal set; } = "";

    /// <summary>Internal asset path relative to <c>Assets/</c> (or <c>Packages/...</c>).</summary>
    public string RelativeAssetPath { get; internal set; } = "";

    /// <summary>Stable asset GUID from the companion <c>.meta</c> file.</summary>
    public Guid AssetGuid { get; internal set; }

    /// <summary>Mutable Echo compound holding the importer's <c>.meta</c> settings for this import or edit session.</summary>
    public EchoObject? MetaSettings { get; internal set; }

    /// <summary>Arbitrary user-defined metadata string stored in the companion <c>.meta</c> file.</summary>
    public string UserData { get; set; } = "";

    /// <summary>Version number for cache invalidation. Bump when import logic changes.</summary>
    public abstract int Version { get; }

    /// <summary>
    /// Import a raw asset file. Push results into ctx via SetMainAsset/AddSubAsset.
    /// </summary>
    /// <returns>True if import succeeded.</returns>
    public abstract bool Import(ImportContext ctx);

    /// <summary>
    /// When an importer shares a common extension (for example <c>.json</c>), return false so
    /// discovery falls back to <see cref="DefaultImporter"/>.
    /// </summary>
    public virtual bool CanImport(string absolutePath) => true;

    /// <summary>
    /// Returns default settings for this importer type. Override to provide defaults.
    /// </summary>
    public virtual EchoObject? DefaultSettings() => null;

    /// <summary>Settings written when creating a new companion meta. Existing metas still
    /// receive only <see cref="DefaultSettings"/> as import-time missing-field fallbacks.</summary>
    public virtual EchoObject? NewAssetSettings() => DefaultSettings();

    /// <summary>Optional new-meta settings for watcher-discovered source files. Null keeps the
    /// historical watcher behavior; importers opt in when their new metadata has a distinct contract.</summary>
    public virtual EchoObject? NewWatchedAssetSettings() => null;

    /// <summary>
    /// Upgrades legacy <c>.meta</c> settings authored by an older importer version
    /// (<paramref name="fromVersion"/> &lt; <see cref="Version"/>). Implementations mutate
    /// <paramref name="settings"/> in place and return true when modified.
    /// </summary>
    public virtual bool MigrateSettings(int fromVersion, EchoObject settings, IList<string> diagnostics) => false;

    /// <summary>
    /// Thread affinity for bulk imports (project open / watcher batches). When false (default),
    /// <see cref="Import"/> may run on the background import worker: it must only do file IO,
    /// CPU parsing/decoding, and self-contained Graphics.Submit GPU uploads - never touch editor
    /// single-threaded state (EditorAssetBackend dictionaries, ThumbnailGenerator, package mounts)
    /// or run user script code. When true the import always runs inline on the main thread
    /// (importers that read main-only state or execute user callbacks).
    /// </summary>
    public virtual bool RequiresMainThread => false;

    /// <summary>
    /// When true, files handled by this importer are not real runtime assets and are excluded from
    /// build packaging (e.g. scripts, plugins, assembly definitions).
    /// </summary>
    public virtual bool IsEditorOnlyAsset => false;

    internal void BindImportState(Guid guid, string relativePath, EchoObject? settings, string? userData)
    {
        AssetGuid = guid;
        RelativeAssetPath = ToRelativeAssetPath(relativePath);
        AssetPath = ToProjectAssetPath(RelativeAssetPath);
        MetaSettings = settings;
        UserData = userData ?? "";
    }

    /// <summary>Converts an XEngine relative path (e.g. <c>"Textures/a.png"</c>) into a project-rooted path (<c>"Assets/Textures/a.png"</c>).</summary>
    public static string ToProjectAssetPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string normalized = path.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Assets", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            return normalized;
        return "Assets/" + normalized;
    }

    /// <summary>Normalizes a project-rooted (<c>"Assets/Textures/a.png"</c>) or relative (<c>"Textures/a.png"</c>) path to XEngine's internal asset entry path.</summary>
    public static string ToRelativeAssetPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string normalized = path.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            return normalized["Assets/".Length..];
        if (normalized.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            return "";
        return normalized;
    }

    /// <summary>
    /// Retrieves a bound <see cref="AssetImporter"/> for the asset at <paramref name="assetPath"/>
    /// (accepts both <c>"Assets/..."</c> and <c>Assets/</c>-relative paths).
    /// Mutate properties on the returned importer and call <see cref="SaveAndReimport"/> to persist.
    /// </summary>
    public static AssetImporter? GetAtPath(string assetPath)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || string.IsNullOrWhiteSpace(assetPath))
            return null;

        string rel = ToRelativeAssetPath(assetPath);
        AssetEntry? entry = db.GetEntry(rel);
        if (entry == null || entry.IsFolder)
            return null;

        AssetImporter importer = EditorRegistries.CreateImporterByName(entry.ImporterType) ?? new DefaultImporter();
        EchoObject? settings = null;
        string userData = "";

        if (db.TryGetSourcePath(entry.Guid, out string absolutePath))
        {
            string metaPath = MetaFile.GetMetaPath(absolutePath);
            if (File.Exists(metaPath))
            {
                try
                {
                    MetaFileData meta = MetaFile.Read(metaPath);
                    settings = meta.Settings?.Clone();
                    userData = meta.UserData;
                }
                catch { /* fall back to defaults */ }
            }
        }

        EchoObject? defaults = importer.DefaultSettings();
        if (defaults != null)
        {
            if (settings == null || settings.TagType != EchoType.Compound)
            {
                settings = defaults.Clone();
            }
            else
            {
                foreach (var kvp in defaults.Tags)
                {
                    if (!settings.TryGet(kvp.Key, out _))
                        settings[kvp.Key] = kvp.Value.Clone();
                }
            }
        }

        importer.BindImportState(entry.Guid, entry.Path, settings ?? EchoObject.NewCompound(), userData);
        return importer;
    }

    /// <summary>
    /// Persists this importer's <see cref="MetaSettings"/> and <see cref="UserData"/> to the
    /// companion <c>.meta</c> file and immediately triggers a reimport.
    /// </summary>
    public void SaveAndReimport()
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || AssetGuid == Guid.Empty)
            return;

        if (!db.TryGetSourcePath(AssetGuid, out string absolutePath) || !File.Exists(absolutePath))
            return;

        string metaPath = MetaFile.GetMetaPath(absolutePath);
        MetaFileData meta = File.Exists(metaPath)
            ? MetaFile.Read(metaPath)
            : MetaFile.CreateNew(GetType().Name, Version);

        meta.Guid = AssetGuid;
        meta.Settings = MetaSettings?.Clone();
        meta.UserData = UserData ?? "";
        MetaFile.Write(metaPath, meta);
        db.Reimport(AssetGuid);
    }

    protected EchoObject EnsureSettings()
    {
        if (MetaSettings == null || MetaSettings.TagType != EchoType.Compound)
            MetaSettings = EchoObject.NewCompound();
        return MetaSettings;
    }

    protected bool GetBoolSetting(string key, bool defaultValue)
        => MetaSettings != null && MetaSettings.TryGet(key, out EchoObject? tag) && tag.TagType == EchoType.Bool
            ? tag.BoolValue : defaultValue;

    protected void SetBoolSetting(string key, bool value)
        => EnsureSettings()[key] = new EchoObject(value);

    protected int GetIntSetting(string key, int defaultValue)
        => MetaSettings != null && MetaSettings.TryGet(key, out EchoObject? tag) && tag.TagType == EchoType.Int
            ? tag.IntValue : defaultValue;

    protected void SetIntSetting(string key, int value)
        => EnsureSettings()[key] = new EchoObject(value);

    protected float GetFloatSetting(string key, float defaultValue)
    {
        if (MetaSettings != null && MetaSettings.TryGet(key, out EchoObject? tag))
        {
            if (tag.TagType == EchoType.Float) return tag.FloatValue;
            if (tag.TagType == EchoType.Double) return (float)tag.DoubleValue;
            if (tag.TagType == EchoType.Int) return tag.IntValue;
        }
        return defaultValue;
    }

    protected void SetFloatSetting(string key, float value)
        => EnsureSettings()[key] = new EchoObject(value);

    protected string GetStringSetting(string key, string defaultValue)
        => MetaSettings != null && MetaSettings.TryGet(key, out EchoObject? tag) && tag.TagType == EchoType.String
            ? (tag.StringValue ?? defaultValue) : defaultValue;

    protected void SetStringSetting(string key, string value)
        => EnsureSettings()[key] = new EchoObject(value);
}
