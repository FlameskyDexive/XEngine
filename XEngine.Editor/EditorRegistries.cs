using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using XEngine.Echo;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Thumbnails;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Editor.Theming;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Utils;

namespace XEngine.Editor;

public struct AssetMenuEntry
{
    public Type Type;
    public string Name;
    public string Extension;
    public string Icon;
    public int Order;
    public Func<EngineObject>? Factory;
}

public static class EditorRegistries
{
    #region Types

    public struct SettingsEntry
    {
        public Type Type;
        public string Name;
        public string Icon;
        public int Order;
        public bool ExportToBuild;
        public ProjectSettingsBase Instance;
    }

    public delegate bool AssetDoubleClickHandler(string relativePath, Guid guid);

    private struct SceneViewEditorEntry
    {
        public Type ComponentType;
        public Type EditorType;
        public int Priority;
    }

    private struct DropHandlerEntry
    {
        public Type AssetType;
        public int Order;
        public ISceneDropHandler Handler;
    }

    #endregion

    #region Data

    private static readonly Dictionary<Type, Type> _customEditorTypes = new();
    private static readonly Dictionary<Type, CustomEditor> _customEditorCache = new();
    private static readonly Dictionary<Type, Type> _propertyEditorTypes = new();
    private static readonly Dictionary<Type, PropertyEditor> _propertyEditorCache = new();
    private static readonly Dictionary<Type, Type> _assetEditorTypes = new();
    private static readonly Dictionary<Type, AssetImporterEditor> _assetEditorCache = new();

    private readonly record struct ImporterRegistration(Type Type, int Priority);

    private static readonly Dictionary<string, List<ImporterRegistration>> _importersByExt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Type> _importersByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> _importerRegistrationProblems = [];
    public static IEnumerable<string> RegisteredImporterExtensions => _importersByExt.Keys;
    public static IReadOnlyList<string> ImporterRegistrationProblems => _importerRegistrationProblems;

    private static readonly Dictionary<Type, string> _componentIcons = new();

    private static readonly Dictionary<Type, IThumbnailGenerator> _thumbnailGenerators = new();
    private static readonly HashSet<string> _typeIconThumbnails = new(StringComparer.Ordinal);

    internal static bool UsesTypeIcon(string? typeName)
        => typeName != null && _typeIconThumbnails.Contains(typeName);

    private static readonly List<SceneViewEditorEntry> _sceneViewEditors = [];
    private static readonly Dictionary<Type, ISceneViewEditor> _sceneViewEditorInstances = [];

    private static readonly List<DropHandlerEntry> _dropHandlers = [];

    private static readonly List<SettingsEntry> _settingsEntries = [];
    public static IReadOnlyList<SettingsEntry> SettingsEntries => _settingsEntries;

    private static readonly List<ScriptTemplate> _scriptTemplates = [];
    public static IReadOnlyList<ScriptTemplate> ScriptTemplates => _scriptTemplates;

    private static readonly Dictionary<string, string> _fileIcons = new(StringComparer.OrdinalIgnoreCase);
    private static string _defaultFileIcon = EditorIcons.File;

    private static readonly Dictionary<string, AssetDoubleClickHandler> _doubleClickHandlers = new(StringComparer.OrdinalIgnoreCase);

    private static readonly List<Action> _sceneSavedCallbacks = [];
    private static readonly List<Action> _undoRedoCallbacks = [];

    private static readonly List<MethodInfo> _initOnLoadMethods = [];

    #endregion

    #region Lifecycle

    private static bool _initialized;

    /// <summary>True once <see cref="LoadSettings"/> has populated the live instances for the
    /// current project. Cleared by <see cref="ClearAll"/> (registry rebuild on script reload),
    /// after which the next <c>OnProjectOpened</c> must reload before any save (see
    /// <see cref="CanSaveSettings"/>).</summary>
    private static bool _settingsLoaded;

    [Runtime.OnAssemblyLoad]
    public static void Reinitialize() { ClearAll(); Initialize(); OnProjectOpened(); }

    [Runtime.OnAssemblyUnload]
    public static void ClearAll()
    {
        _initialized = false;
        _settingsLoaded = false;

        _customEditorTypes.Clear(); _customEditorCache.Clear();
        _propertyEditorTypes.Clear(); _propertyEditorCache.Clear();
        _assetEditorTypes.Clear(); _assetEditorCache.Clear();

        _importersByExt.Clear();
        _importersByName.Clear();
        _importerRegistrationProblems.Clear();
        AssetPostprocessorPipeline.Clear();
        AssetModificationProcessorPipeline.Clear();

        _componentIcons.Clear();
        _thumbnailGenerators.Clear();
        _typeIconThumbnails.Clear();

        SceneViewPanel.DeactivateSceneViewEditor();
        _sceneViewEditors.Clear();
        _sceneViewEditorInstances.Clear();
        _dropHandlers.Clear();

        _settingsEntries.Clear();

        MenuItemAttribute.Clear();
        _scriptTemplates.Clear();

        _fileIcons.Clear();
        _defaultFileIcon = EditorIcons.File;
        _doubleClickHandlers.Clear();

        foreach (var del in _sceneSavedCallbacks) EditorSceneManager.OnSceneSaved -= del;
        _sceneSavedCallbacks.Clear();
        foreach (var del in _undoRedoCallbacks) Undo.OnUndoRedo -= del;
        _undoRedoCallbacks.Clear();

        _initOnLoadMethods.Clear();
    }

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        Core.StartupTrace.Time("Registries.Scan", InitializeCore);
    }

    private static void InitializeCore()
    {
        RegisterBuiltInFileIcons();

        var methodFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        foreach (var type in EditorUtils.GetAllTypes())
        {
            // A single type/method with unresolvable reflection metadata (e.g. an attribute referencing
            // a mismatched assembly version - seen from test-host assemblies like
            // Microsoft.TestPlatform.CoreUtilities, which XEngine never intended to scan in the first
            // place) must not abort scanning every other type in the AppDomain.
            try
            {
                ScanCustomEditor(type);
                ScanPropertyEditor(type);
                ScanAssetEditor(type);
                ScanImporter(type);
                AssetPostprocessorPipeline.ScanType(type);
                AssetModificationProcessorPipeline.ScanType(type);
                ScanComponentIcon(type);
                ScanThumbnailGenerator(type);
                ScanSceneViewEditor(type);
                ScanSceneDropHandler(type);
                ScanProjectSettings(type);
                ScanAssetMenuEntry(type);

                foreach (var method in type.GetMethods(methodFlags))
                {
                    MenuItemAttribute.Scan(method);
                    ScanScriptTemplate(method);
                    ScanFileIconMethod(method);
                    ScanDoubleClickHandler(method);
                    ScanEditorCallback(method);
                    ScanInitializeOnLoad(method);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"EditorRegistries: skipped scanning '{type.FullName}': {ex.Message}");
            }
        }

        // Resolve once after all registrations, including project overrides. The Project grid
        // already has assembly-qualified names and should never resolve a Type per visible row.
        foreach (var (target, generator) in _thumbnailGenerators)
            if (generator is TypeIconThumbnailGenerator && target.AssemblyQualifiedName is { } name)
                _typeIconThumbnails.Add(name);

        _scriptTemplates.Sort((a, b) =>
        {
            int c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        _sceneViewEditors.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        _dropHandlers.Sort((a, b) => a.Order.CompareTo(b.Order));
        _settingsEntries.Sort((a, b) => a.Order.CompareTo(b.Order));
        AssetPostprocessorPipeline.SortDiscovered();
        AssetModificationProcessorPipeline.SortDiscovered();

        foreach (var del in _sceneSavedCallbacks) EditorSceneManager.OnSceneSaved += del;
        foreach (var del in _undoRedoCallbacks) Undo.OnUndoRedo += del;

        foreach (var m in _initOnLoadMethods)
        {
            try { m.Invoke(null, null); }
            catch (Exception ex) { Debug.LogError($"[InitializeOnLoad] {m.DeclaringType?.Name}.{m.Name}: {ex.InnerException?.Message ?? ex.Message}"); }
        }

        Debug.Log($"EditorRegistries: {_customEditorTypes.Count} custom editors, {_propertyEditorTypes.Count} property editors, " +
                  $"{_assetEditorTypes.Count} asset editors, {_importersByName.Count} importers, " +
                  $"{_thumbnailGenerators.Count} thumbnail generators, {_settingsEntries.Count} settings.");
    }

    #endregion

    #region Scanners

    private static void ScanCustomEditor(Type type)
    {
        if (!typeof(CustomEditor).IsAssignableFrom(type) || type.IsAbstract) return;
        var target = type.GetCustomAttribute<CustomEditorAttribute>()?.TargetType;
        if (target != null) _customEditorTypes[target] = type;
    }

    private static void ScanPropertyEditor(Type type)
    {
        if (!typeof(PropertyEditor).IsAssignableFrom(type) || type.IsAbstract) return;
        var target = type.GetCustomAttribute<CustomPropertyEditorAttribute>()?.TargetType;
        if (target != null) _propertyEditorTypes[target] = type;
    }

    private static void ScanAssetEditor(Type type)
    {
        if (!typeof(AssetImporterEditor).IsAssignableFrom(type) || type.IsAbstract) return;
        var target = type.GetCustomAttribute<CustomAssetEditorAttribute>()?.TargetType;
        if (target != null) _assetEditorTypes[target] = type;
    }

    private static void ScanImporter(Type type)
    {
        if (!typeof(AssetImporter).IsAssignableFrom(type) || type.IsAbstract) return;
        var attr = type.GetCustomAttribute<ImporterForAttribute>();
        if (attr == null) return;
        _importersByName[type.Name] = type;
        foreach (var ext in attr.Extensions)
        {
            string normalized = NormalizeExt(ext);
            var candidate = new ImporterRegistration(type, attr.Priority);
            if (!_importersByExt.TryGetValue(normalized, out List<ImporterRegistration>? registrations))
            {
                _importersByExt[normalized] = [candidate];
                continue;
            }

            bool duplicate = false;
            ImporterRegistration? samePriority = null;
            for (int i = 0; i < registrations.Count; i++)
            {
                if (registrations[i].Type == candidate.Type)
                {
                    duplicate = true;
                    break;
                }
                if (samePriority == null && registrations[i].Priority == candidate.Priority)
                    samePriority = registrations[i];
            }
            if (duplicate)
                continue;

            registrations.Add(candidate);
            registrations.Sort(CompareImporterRegistrations);

            if (samePriority is { } conflict)
            {
                string existingName = conflict.Type.FullName ?? conflict.Type.Name;
                string candidateName = candidate.Type.FullName ?? candidate.Type.Name;
                string winnerName = string.Compare(candidateName, existingName, StringComparison.Ordinal) < 0
                    ? candidateName
                    : existingName;
                string problem = $"Importer registration conflict for '{normalized}': '{existingName}' and "
                    + $"'{candidateName}' both use priority {candidate.Priority}. Deterministic winner: '{winnerName}'.";
                _importerRegistrationProblems.Add(problem);
                Debug.LogError(problem);
            }
        }
    }

    private static int CompareImporterRegistrations(ImporterRegistration left, ImporterRegistration right)
    {
        int priorityCompare = right.Priority.CompareTo(left.Priority);
        if (priorityCompare != 0)
            return priorityCompare;
        string leftName = left.Type.FullName ?? left.Type.Name;
        string rightName = right.Type.FullName ?? right.Type.Name;
        return string.Compare(leftName, rightName, StringComparison.Ordinal);
    }

    private static void ScanComponentIcon(Type type)
    {
        var attr = type.GetCustomAttribute<ComponentIconAttribute>(inherit: false);
        if (attr != null && !string.IsNullOrEmpty(attr.Icon))
            _componentIcons[type] = attr.Icon;
    }

    private static void ScanThumbnailGenerator(Type type)
    {
        if (type.IsAbstract || !typeof(IThumbnailGenerator).IsAssignableFrom(type)) return;
        var attr = type.GetCustomAttribute<CustomThumbnailGeneratorAttribute>();
        if (attr == null) return;
        try { _thumbnailGenerators[attr.TargetType] = (IThumbnailGenerator)Activator.CreateInstance(type)!; }
        catch { }
    }

    private static void ScanSceneViewEditor(Type type)
    {
        if (type.IsInterface || type.IsAbstract || !typeof(ISceneViewEditor).IsAssignableFrom(type)) return;
        var attr = type.GetCustomAttribute<SceneViewEditorForAttribute>();
        if (attr == null) return;
        try
        {
            var instance = (ISceneViewEditor)Activator.CreateInstance(type)!;
            _sceneViewEditorInstances[type] = instance;
            _sceneViewEditors.Add(new SceneViewEditorEntry { ComponentType = attr.ComponentType, EditorType = type, Priority = instance.Priority });
        }
        catch { }
    }

    private static void ScanSceneDropHandler(Type type)
    {
        if (type.IsAbstract || !typeof(ISceneDropHandler).IsAssignableFrom(type)) return;
        var attr = type.GetCustomAttribute<SceneDropHandlerAttribute>();
        if (attr == null) return;
        _dropHandlers.Add(new DropHandlerEntry
        {
            AssetType = attr.TargetType,
            Order = attr.Order,
            Handler = (ISceneDropHandler)Activator.CreateInstance(type)!,
        });
    }

    private static void ScanProjectSettings(Type type)
    {
        if (type.IsAbstract || !typeof(ProjectSettingsBase).IsAssignableFrom(type)) return;
        var attr = type.GetCustomAttribute<ProjectSettingsAttribute>();
        if (attr == null) return;
        _settingsEntries.Add(new SettingsEntry
        {
            Type = type,
            Name = attr.Name,
            Icon = attr.Icon,
            Order = attr.Order,
            ExportToBuild = attr.ExportToBuild,
            Instance = (ProjectSettingsBase)Activator.CreateInstance(type)!,
        });
    }

    private static void ScanAssetMenuEntry(Type type)
    {
        if (type.IsAbstract || !typeof(EngineObject).IsAssignableFrom(type)) return;
        var attr = type.GetCustomAttribute<CreateAssetMenuAttribute>();
        if (attr == null) return;
        var entry = new AssetMenuEntry
        {
            Type = type,
            Name = attr.Name,
            Extension = attr.Extension,
            Icon = attr.Icon,
            Order = attr.Order,
        };
        MenuItemAttribute.Register("Assets/Create/" + attr.Name, () =>
        {
            var task = new Core.Tasks.CreateAssetTask();
            task.TaskType = Core.Tasks.CreateAssetTask.AssetType.Asset;
            task.BeginCreateTask(entry, AssetCreateMenu.GetCurrentFolder());
        }, attr.Order, attr.Icon);
    }

    private static void ScanScriptTemplate(MethodInfo method)
    {
        var attr = method.GetCustomAttribute<ScriptTemplateAttribute>();
        if (attr == null) return;
        if (method.ReturnType != typeof(string) || method.GetParameters() is not { Length: 1 } p || p[0].ParameterType != typeof(string))
        {
            Debug.LogWarning($"EditorRegistries: {method.DeclaringType?.Name}.{method.Name} must be 'string Generate(string className)'");
            return;
        }
        try
        {
            var del = (Func<string, string>)Delegate.CreateDelegate(typeof(Func<string, string>), method);
            _scriptTemplates.Add(new ScriptTemplate(attr.Name, attr.Description, attr.Icon, attr.Order, del));
        }
        catch (Exception ex) { Debug.LogWarning($"EditorRegistries: failed to bind script template {method.Name}: {ex.Message}"); }
    }

    private static void ScanFileIconMethod(MethodInfo method)
    {
        foreach (var attr in method.GetCustomAttributes<FileIconAttribute>())
        {
            if (method.ReturnType != typeof(string) || method.GetParameters().Length != 0) continue;
            try
            {
                var icon = (string?)method.Invoke(null, null);
                if (string.IsNullOrEmpty(icon)) continue;
                foreach (var ext in attr.Extensions) RegisterFileIcon(ext, icon!);
            }
            catch (Exception ex) { Debug.LogWarning($"EditorRegistries: FileIcon method {method.Name} threw: {ex.Message}"); }
        }

        if (method.GetCustomAttribute<FileIconProviderAttribute>() != null
            && method.ReturnType == typeof(void) && method.GetParameters().Length == 0)
        {
            try { method.Invoke(null, null); }
            catch (Exception ex) { Debug.LogWarning($"EditorRegistries: FileIconProvider {method.Name} threw: {ex.Message}"); }
        }
    }

    private static void ScanDoubleClickHandler(MethodInfo method)
    {
        foreach (var attr in method.GetCustomAttributes<AssetDoubleClickHandlerAttribute>())
        {
            if (method.ReturnType != typeof(bool)) continue;
            var pars = method.GetParameters();
            if (pars.Length != 2 || pars[0].ParameterType != typeof(string) || pars[1].ParameterType != typeof(Guid)) continue;
            try
            {
                var del = (AssetDoubleClickHandler)Delegate.CreateDelegate(typeof(AssetDoubleClickHandler), method);
                foreach (var ext in attr.Extensions) RegisterDoubleClickHandler(ext, del);
            }
            catch (Exception ex) { Debug.LogWarning($"EditorRegistries: failed to bind double-click handler {method.Name}: {ex.Message}"); }
        }
    }

    private static void ScanEditorCallback(MethodInfo method)
    {
        if (method.ReturnType != typeof(void) || method.GetParameters().Length != 0) return;
        if (method.GetCustomAttribute<OnSceneSavedAttribute>() != null)
        {
            var del = (Action)Delegate.CreateDelegate(typeof(Action), method);
            _sceneSavedCallbacks.Add(del);
        }
        if (method.GetCustomAttribute<OnUndoRedoAttribute>() != null)
        {
            var del = (Action)Delegate.CreateDelegate(typeof(Action), method);
            _undoRedoCallbacks.Add(del);
        }
    }

    private static void ScanInitializeOnLoad(MethodInfo method)
    {
        if (method.GetCustomAttribute<InitializeOnLoadAttribute>() == null) return;
        if (method.GetParameters().Length != 0) return;
        _initOnLoadMethods.Add(method);
    }

    #endregion

    #region Lookups

    public static CustomEditor? GetCustomEditor(Type type) => LookupEditor(type, _customEditorTypes, _customEditorCache);
    public static PropertyEditor? GetPropertyEditor(Type type) => LookupEditor(type, _propertyEditorTypes, _propertyEditorCache, checkInterfaces: true);
    public static AssetImporterEditor? GetAssetEditor(Type type) => LookupEditor(type, _assetEditorTypes, _assetEditorCache);

    /// <summary>
    /// Resolves an asset editor registered against an importer type (<c>[CustomAssetEditor(typeof(SomeImporter))]</c>)
    /// by importer name, e.g. <c>entry.ImporterType</c>. Editors keyed this way model Unity's import-settings
    /// inspectors (Model Import Settings), which must win over the asset-type editor: a model imports as a plain
    /// PrefabAsset, so a type lookup would hand .fbx/.gltf files the generic prefab editor. Shares the per-type
    /// instance cache with <see cref="GetAssetEditor"/> so every caller observes the same editor instance.
    /// </summary>
    public static AssetImporterEditor? GetAssetEditorForImporter(string? importerName)
    {
        if (string.IsNullOrEmpty(importerName)) return null;
        return _importersByName.TryGetValue(importerName, out Type? importerType)
            ? GetAssetEditor(importerType)
            : null;
    }

    private static T? LookupEditor<T>(Type targetType, Dictionary<Type, Type> types, Dictionary<Type, T> cache, bool checkInterfaces = false) where T : class
    {
        if (cache.TryGetValue(targetType, out var cached)) return cached;
        for (var t = targetType; t != null; t = t.BaseType)
        {
            if (!types.TryGetValue(t, out var editorType)) continue;
            return cache[targetType] = (T)Activator.CreateInstance(editorType)!;
        }
        if (checkInterfaces)
            foreach (var iface in targetType.GetInterfaces())
                if (types.TryGetValue(iface, out var editorType))
                    return cache[targetType] = (T)Activator.CreateInstance(editorType)!;
        return null;
    }

    public static AssetImporter? GetImporter(string extension)
    {
        if (_importersByExt.TryGetValue(NormalizeExt(extension), out List<ImporterRegistration>? registrations)
            && registrations.Count > 0)
            return (AssetImporter)Activator.CreateInstance(registrations[0].Type)!;
        return null;
    }

    public static AssetImporter? GetImporterForFile(string absolutePath)
    {
        string ext = Path.GetExtension(absolutePath);
        if (string.IsNullOrEmpty(ext)) return null;
        if (!_importersByExt.TryGetValue(NormalizeExt(ext), out List<ImporterRegistration>? registrations))
            return null;

        for (int i = 0; i < registrations.Count; i++)
        {
            var importer = (AssetImporter)Activator.CreateInstance(registrations[i].Type)!;
            if (importer.CanImport(absolutePath))
                return importer;
        }
        return null;
    }

    public static string GetImporterTypeName(string extension)
        => _importersByExt.TryGetValue(NormalizeExt(extension), out List<ImporterRegistration>? registrations)
            && registrations.Count > 0
            ? registrations[0].Type.Name
            : "DefaultImporter";

    public static string GetImporterTypeNameForFile(string absolutePath)
        => GetImporterForFile(absolutePath)?.GetType().Name ?? "DefaultImporter";

    public static AssetImporter? CreateImporterByName(string typeName)
    {
        if (_importersByName.TryGetValue(typeName, out var type))
            return (AssetImporter)Activator.CreateInstance(type)!;
        return null;
    }

    private static string NormalizeExt(string ext)
        => ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();

    public static string GetComponentIcon(MonoBehaviour component) => GetComponentIcon(component.GetType());

    public static string GetComponentIcon(Type componentType)
        => TryGetComponentIcon(componentType, out var icon) ? icon : EditorIcons.PuzzlePiece;

    // Distinguish an explicit attribute (including an intentional PuzzlePiece) from the fallback.
    internal static bool TryGetComponentIcon(Type componentType, out string icon)
    {
        for (var cur = componentType; cur != null && cur != typeof(object); cur = cur.BaseType)
            if (_componentIcons.TryGetValue(cur, out icon!)) return true;
        icon = EditorIcons.PuzzlePiece;
        return false;
    }

    public static IThumbnailGenerator? GetThumbnailGenerator(Type type)
    {
        if (_thumbnailGenerators.TryGetValue(type, out var gen)) return gen;
        for (var t = type.BaseType; t != null && t != typeof(object); t = t.BaseType)
            if (_thumbnailGenerators.TryGetValue(t, out gen)) return gen;
        return null;
    }

    public static ISceneViewEditor? FindSceneViewEditor(GameObject go)
    {
        foreach (var entry in _sceneViewEditors)
            if (go.GetComponent(entry.ComponentType) != null)
                return _sceneViewEditorInstances[entry.EditorType];
        return null;
    }

    public static ISceneDropHandler? FindSceneDropHandler(Type? assetType)
    {
        if (assetType == null) return null;
        foreach (var entry in _dropHandlers)
            if (entry.AssetType.IsAssignableFrom(assetType)) return entry.Handler;
        return null;
    }

    #endregion

    #region Settings

    public static T GetSettings<T>() where T : ProjectSettingsBase
    {
        foreach (var entry in _settingsEntries)
            if (entry.Instance is T t) return t;

        if (!_initialized)
        {
            Initialize();
            foreach (var entry in _settingsEntries)
                if (entry.Instance is T t) return t;
        }

        Debug.LogWarning($"Settings type {typeof(T).Name} not registered; returning a transient default.");
        return (T)Activator.CreateInstance(typeof(T))!;
    }

    public static void SaveSettings()
    {
        var project = Project.Current;
        if (project == null) return;
        if (!CanSaveSettings()) return;
        Directory.CreateDirectory(project.ProjectSettingsPath);
        foreach (var entry in _settingsEntries) SaveSettings(entry);
    }

    public static void SaveSettings(SettingsEntry entry)
    {
        var project = Project.Current;
        if (project == null) return;
        if (!CanSaveSettings()) return;
        string path = Path.Combine(project.ProjectSettingsPath, $"{entry.Name}.yaml");
        try
        {
            var echo = XEngine.Echo.Serializer.Serialize(entry.Instance, TypeMode.Auto);
            File.WriteAllText(path, echo.WriteToYaml());
        }
        catch (Exception ex) { Debug.LogError($"Failed to save settings '{entry.Name}': {ex.Message}"); }
    }

    /// <summary>
    /// Guard against saving before <see cref="LoadSettings"/> has run for the current registries:
    /// the live instances still hold unloaded defaults, so an early save (e.g.
    /// <see cref="Settings.BuildSettings.GetOrCreateProfile"/> during startup assembly loading,
    /// which happens before <c>OnProjectOpened</c>) would persist those defaults and wipe every
    /// user-authored value on disk. Skips the save instead; the data is re-saved legitimately the
    /// next time a loaded session persists.
    /// </summary>
    private static bool CanSaveSettings()
    {
        if (_settingsLoaded) return true;
        Debug.LogWarning("[Settings] SaveSettings skipped: project settings have not been loaded yet " +
                         "(saving now would persist unloaded defaults and wipe the files on disk).");
        return false;
    }

    public static void OnProjectOpened()
    {
        foreach (var entry in _settingsEntries)
            entry.Instance.ResetToDefaults();
        LoadSettings();

        // Settings must be loaded first: the migration reads the legacy PlatformProfiles list it is
        // converting, and writes the resulting ActiveProfileGuid back through SaveSettings.
        try { BuildProfileMigration.Migrate(GetSettings<BuildSettings>()); }
        catch (Exception ex) { Debug.LogError($"[Build Profiles] Migration failed: {ex.Message}"); }
    }

    /// <summary>
    /// Reloads all project settings from <c>ProjectSettings/*.yaml</c> into live instances and
    /// calls <see cref="ProjectSettingsBase.Apply"/> on each. Call after importing or modifying
    /// ProjectSettings files on disk (e.g. .xenginepackage import) so in-memory settings stay in sync.
    /// </summary>
    public static void ReloadSettings()
    {
        if (Project.Current == null) return;
        Initialize();
        LoadSettings();
        foreach (var entry in _settingsEntries)
        {
            if (entry.Instance is Projects.Settings.TagsAndLayersSettings tl)
                tl.EditVersion++;
        }
    }

    private static void LoadSettings()
    {
        var project = Project.Current;
        if (project == null) return;
        foreach (var entry in _settingsEntries)
        {
            string yamlPath = Path.Combine(project.ProjectSettingsPath, $"{entry.Name}.yaml");
            bool loaded = false;
            if (File.Exists(yamlPath))
            {
                try
                {
                    var serialized = EchoObject.ReadFromYaml(File.ReadAllText(yamlPath));
                    var data = (ProjectSettingsBase?)XEngine.Echo.Serializer.Deserialize(serialized, entry.Type);
                    if (data != null)
                    {
                        CopySettingsFields(data, entry.Instance);
                        Debug.Log($"Loaded settings: {entry.Name}");
                        loaded = true;
                    }
                }
                catch (Exception ex) { Debug.LogError($"Failed to load settings '{entry.Name}': {ex.Message}"); }
            }
            if (!loaded) entry.Instance.ResetToDefaults();
            entry.Instance.Apply();
        }

        _settingsLoaded = true;
    }

    internal static void CopySettingsFields(object source, object target)
    {
        var type = source.GetType();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            field.SetValue(target, field.GetValue(source));
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (prop.CanRead && prop.CanWrite)
                prop.SetValue(target, prop.GetValue(source));
    }

    #endregion

    #region File Icons

    public static string GetFileIcon(string fileName) => GetFileIconForExtension(Path.GetExtension(fileName ?? ""));

    public static string GetFileIconForExtension(string extension)
        => !string.IsNullOrEmpty(extension) && _fileIcons.TryGetValue(extension, out var icon) ? icon : _defaultFileIcon;

    public static void RegisterFileIcon(string extension, string icon)
    {
        if (string.IsNullOrEmpty(extension) || string.IsNullOrEmpty(icon)) return;
        _fileIcons[extension] = icon;
    }

    public static void RegisterFileIcons(string icon, params string[] extensions)
    {
        foreach (var ext in extensions) RegisterFileIcon(ext, icon);
    }

    private static void RegisterBuiltInFileIcons()
    {
        RegisterFileIcon(".cs", EditorIconBindings.CSharpScript);
        RegisterFileIcons(EditorIcons.FileCode, ".js", ".ts", ".py", ".lua");
        RegisterFileIcons(EditorIcons.WandMagicSparkles, ".shader", ".glsl", ".hlsl", ".shadergraph", ".vfx");
        RegisterFileIcons(EditorIcons.FileImage, ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tga", ".psd", ".hdr");
        RegisterFileIcons(EditorIcons.FileAudio, ".mp3", ".wav", ".ogg", ".flac");
        RegisterFileIcons(EditorIcons.FileVideo, ".mp4", ".avi", ".mkv", ".mov");
        RegisterFileIcons(EditorIcons.VectorSquare, ".fbx", ".obj", ".gltf", ".glb", ".dae", ".mesh");
        RegisterFileIcons(EditorIcons.Cubes, ".scene", ".prefab");
        RegisterFileIcons(EditorIcons.Palette, ".mat", ".material");
        RegisterFileIcons(EditorIcons.Film, ".controller", ".overridecontroller", ".motion", ".mask", ".anim", ".transition", ".transitionlibrary");
        RegisterFileIcons(EditorIcons.Palette, ".pipeline", ".renderer", ".volumeprofile", ".postprofile");
        RegisterFileIcons(EditorIcons.Hammer, ".buildprofile");
        RegisterFileIcons(EditorIcons.FilePdf, ".pdf");
        RegisterFileIcons(EditorIcons.FileLines, ".txt", ".md", ".log", ".json", ".xml", ".yaml", ".yml");
        RegisterFileIcons(EditorIcons.FileZipper, ".zip", ".rar", ".7z", ".tar", ".gz", ".xenginepackage");
        RegisterFileIcons(EditorIcons.Gear, ".exe", ".dll", ".so");
    }

    #endregion

    #region Double-Click

    public static void RegisterDoubleClickHandler(string extension, AssetDoubleClickHandler handler)
    {
        if (string.IsNullOrEmpty(extension) || handler == null) return;
        _doubleClickHandlers[extension] = handler;
    }

    public static bool DispatchDoubleClick(string relativePath, Guid guid)
    {
        string ext = Path.GetExtension(relativePath ?? "").ToLowerInvariant();
        if (_doubleClickHandlers.TryGetValue(ext, out var handler))
        {
            try { return handler(relativePath!, guid); }
            catch (Exception ex) { Debug.LogError($"EditorRegistries: double-click handler for {ext} threw: {ex.Message}"); }
        }
        return false;
    }

    #endregion
}
