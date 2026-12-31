// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Reflection;

using XEngine.Runtime;

namespace XEngine.Editor.Importers;

/// <summary>Result returned by <see cref="AssetModificationProcessor.OnWillMoveAsset"/>.</summary>
public enum AssetMoveResult
{
    /// <summary>The processor did not handle the move; the editor should move the asset normally.</summary>
    DidNotMove = 0,
    /// <summary>The move failed or was rejected by the processor; abort the move.</summary>
    FailedMove = 1,
    /// <summary>The processor moved the asset on disk itself; the editor should only update its index.</summary>
    DidMove = 2,
}

/// <summary>Result returned by <see cref="AssetModificationProcessor.OnWillDeleteAsset"/>.</summary>
public enum AssetDeleteResult
{
    /// <summary>The processor did not handle the delete; the editor should delete the asset normally.</summary>
    DidNotDelete = 0,
    /// <summary>The delete failed or was rejected by the processor; abort the delete.</summary>
    FailedDelete = 1,
    /// <summary>The processor deleted the asset on disk itself; the editor should only clean its index.</summary>
    DidDelete = 2,
}

/// <summary>Options passed to <see cref="AssetModificationProcessor.OnWillDeleteAsset"/>.</summary>
public enum RemoveAssetOptions
{
    MoveAssetToTrash = 0,
    DeleteAssets = 2,
}

/// <summary>
/// Unity-aligned base class that lets editor scripts intercept asset creation, saving, moving,
/// and deletion (for example, version-control checkouts, read-only asset guards, or save filters).
/// Subclasses are discovered automatically by <see cref="EditorRegistries"/> and cleared on
/// script assembly unload. Both virtual overrides and Unity-style static methods are supported.
/// </summary>
public abstract class AssetModificationProcessor
{
    /// <summary>Called before a new asset is created on disk. Receives a Unity-style path (<c>"Assets/..."</c>).</summary>
    public virtual void OnWillCreateAsset(string assetPath) { }

    /// <summary>
    /// Called before one or more assets are saved. Return the subset of paths that should be written
    /// to disk (removing a path cancels saving that asset).
    /// </summary>
    public virtual string[] OnWillSaveAssets(string[] paths) => paths;

    /// <summary>Called before an asset or folder is moved or renamed.</summary>
    public virtual AssetMoveResult OnWillMoveAsset(string sourcePath, string destinationPath) => AssetMoveResult.DidNotMove;

    /// <summary>Called before an asset is deleted.</summary>
    public virtual AssetDeleteResult OnWillDeleteAsset(string assetPath, RemoveAssetOptions options) => AssetDeleteResult.DidNotDelete;
}

/// <summary>
/// Discovers, orders, and dispatches <see cref="AssetModificationProcessor"/> subclasses across
/// editor asset mutation and direct-save chokepoints. Cleared in <see cref="EditorRegistries.ClearAll"/>
/// on <see cref="OnAssemblyUnloadAttribute"/> so collectible user ALCs are never pinned.
/// </summary>
public static class AssetModificationProcessorPipeline
{
    [Flags]
    private enum Hooks
    {
        None = 0,
        WillCreate = 1 << 0,
        WillSave = 1 << 1,
        WillMove = 1 << 2,
        WillDelete = 1 << 3,
    }

    private sealed class Descriptor
    {
        public required Type Type { get; init; }
        public required Hooks InstanceHooks { get; init; }
        public MethodInfo? StaticWillCreate { get; init; }
        public MethodInfo? StaticWillSave { get; init; }
        public MethodInfo? StaticWillMove { get; init; }
        public MethodInfo? StaticWillDelete { get; init; }
    }

    private static readonly List<Descriptor> s_discovered = [];
    private static List<Descriptor>? s_testOverride;

    private static List<Descriptor> ActiveDescriptors => s_testOverride ?? s_discovered;

    internal static int RegisteredCount => ActiveDescriptors.Count;

    internal static void Clear()
    {
        s_discovered.Clear();
    }

    internal static void ScanType(Type type)
    {
        if (type.IsAbstract || type.IsGenericTypeDefinition) return;
        if (!typeof(AssetModificationProcessor).IsAssignableFrom(type)) return;
        if (type.GetCustomAttribute<ManualPostprocessorRegistrationAttribute>() != null) return;

        Descriptor? desc = BuildDescriptor(type);
        if (desc != null)
            s_discovered.Add(desc);
    }

    internal static void SortDiscovered()
    {
        s_discovered.Sort(CompareDescriptors);
    }

    /// <summary>
    /// Isolates tests to an explicit set of <see cref="AssetModificationProcessor"/> types
    /// (including types annotated with <see cref="ManualPostprocessorRegistrationAttribute"/>).
    /// </summary>
    public static IDisposable PushTestScope(params Type[] processorTypes)
    {
        List<Descriptor>? previous = s_testOverride;
        var list = new List<Descriptor>(processorTypes.Length);
        for (int i = 0; i < processorTypes.Length; i++)
        {
            Descriptor? desc = BuildDescriptor(processorTypes[i]);
            if (desc != null)
                list.Add(desc);
        }
        list.Sort(CompareDescriptors);
        s_testOverride = list;
        return new TestScopeToken(previous);
    }

    private sealed class TestScopeToken(List<Descriptor>? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            s_testOverride = previous;
        }
    }

    private static int CompareDescriptors(Descriptor a, Descriptor b)
        => string.Compare(a.Type.FullName, b.Type.FullName, StringComparison.Ordinal);

    private static Descriptor? BuildDescriptor(Type type)
    {
        if (type.IsAbstract || !typeof(AssetModificationProcessor).IsAssignableFrom(type))
            return null;

        Hooks instanceHooks = Hooks.None;
        if (Overrides(type, nameof(AssetModificationProcessor.OnWillCreateAsset))) instanceHooks |= Hooks.WillCreate;
        if (Overrides(type, nameof(AssetModificationProcessor.OnWillSaveAssets))) instanceHooks |= Hooks.WillSave;
        if (Overrides(type, nameof(AssetModificationProcessor.OnWillMoveAsset))) instanceHooks |= Hooks.WillMove;
        if (Overrides(type, nameof(AssetModificationProcessor.OnWillDeleteAsset))) instanceHooks |= Hooks.WillDelete;

        const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MethodInfo? staticCreate = null;
        MethodInfo? staticSave = null;
        MethodInfo? staticMove = null;
        MethodInfo? staticDelete = null;

        MethodInfo[] staticMethods = type.GetMethods(staticFlags);
        for (int i = 0; i < staticMethods.Length; i++)
        {
            MethodInfo m = staticMethods[i];
            ParameterInfo[] p = m.GetParameters();
            if (m.Name == nameof(AssetModificationProcessor.OnWillCreateAsset)
                && p.Length == 1 && p[0].ParameterType == typeof(string))
            {
                staticCreate = m;
            }
            else if (m.Name == nameof(AssetModificationProcessor.OnWillSaveAssets)
                && m.ReturnType == typeof(string[])
                && p.Length == 1 && p[0].ParameterType == typeof(string[]))
            {
                staticSave = m;
            }
            else if (m.Name == nameof(AssetModificationProcessor.OnWillMoveAsset)
                && m.ReturnType == typeof(AssetMoveResult)
                && p.Length == 2 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string))
            {
                staticMove = m;
            }
            else if (m.Name == nameof(AssetModificationProcessor.OnWillDeleteAsset)
                && m.ReturnType == typeof(AssetDeleteResult)
                && p.Length == 2 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(RemoveAssetOptions))
            {
                staticDelete = m;
            }
        }

        if (instanceHooks == Hooks.None && staticCreate == null && staticSave == null && staticMove == null && staticDelete == null)
            return null;

        return new Descriptor
        {
            Type = type,
            InstanceHooks = instanceHooks,
            StaticWillCreate = staticCreate,
            StaticWillSave = staticSave,
            StaticWillMove = staticMove,
            StaticWillDelete = staticDelete,
        };
    }

    private static bool Overrides(Type type, string methodName)
    {
        MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public);
        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (m.Name == methodName && m.GetBaseDefinition().DeclaringType == typeof(AssetModificationProcessor))
                return m.DeclaringType != typeof(AssetModificationProcessor);
        }
        return false;
    }

    private static AssetModificationProcessor? Instantiate(Descriptor d)
    {
        try
        {
            return Activator.CreateInstance(d.Type) as AssetModificationProcessor;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AssetModificationProcessor] Failed to instantiate '{d.Type.FullName}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Notifies all registered processors that an asset is about to be created.</summary>
    public static void NotifyWillCreateAsset(string relativeOrUnityPath)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0 || string.IsNullOrWhiteSpace(relativeOrUnityPath)) return;

        string unityPath = AssetImporter.ToUnityAssetPath(relativeOrUnityPath);
        for (int i = 0; i < descriptors.Count; i++)
        {
            Descriptor d = descriptors[i];
            if ((d.InstanceHooks & Hooks.WillCreate) != 0)
            {
                AssetModificationProcessor? instance = Instantiate(d);
                if (instance != null)
                {
                    try { instance.OnWillCreateAsset(unityPath); }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillCreateAsset('{unityPath}') threw: {ex.Message}\n{ex.StackTrace}");
                    }
                }
            }

            if (d.StaticWillCreate != null)
            {
                try { d.StaticWillCreate.Invoke(null, [unityPath]); }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillCreateAsset('{unityPath}') threw: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }
    }

    /// <summary>
    /// Filters the list of assets about to be saved through all registered processors.
    /// Returns the Unity-style asset paths approved for saving.
    /// </summary>
    public static string[] FilterWillSaveAssets(string[] relativeOrUnityPaths)
    {
        if (relativeOrUnityPaths == null || relativeOrUnityPaths.Length == 0)
            return Array.Empty<string>();

        var current = new string[relativeOrUnityPaths.Length];
        for (int i = 0; i < relativeOrUnityPaths.Length; i++)
            current[i] = AssetImporter.ToUnityAssetPath(relativeOrUnityPaths[i]);

        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return current;

        for (int i = 0; i < descriptors.Count; i++)
        {
            if (current.Length == 0) break;
            Descriptor d = descriptors[i];

            if ((d.InstanceHooks & Hooks.WillSave) != 0)
            {
                AssetModificationProcessor? instance = Instantiate(d);
                if (instance != null)
                {
                    try
                    {
                        current = instance.OnWillSaveAssets(current) ?? Array.Empty<string>();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillSaveAssets threw: {ex.Message}\n{ex.StackTrace}");
                    }
                }
            }

            if (current.Length == 0) break;

            if (d.StaticWillSave != null)
            {
                try
                {
                    current = (d.StaticWillSave.Invoke(null, [current]) as string[]) ?? Array.Empty<string>();
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillSaveAssets threw: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }

        return current;
    }

    /// <summary>Convenience check for single-asset saves. Returns true if the path survived filtering.</summary>
    public static bool AllowSaveAsset(string relativeOrUnityPath)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(relativeOrUnityPath)) return true;

        string unityPath = AssetImporter.ToUnityAssetPath(relativeOrUnityPath);
        string[] approved = FilterWillSaveAssets([unityPath]);
        for (int i = 0; i < approved.Length; i++)
        {
            if (string.Equals(AssetImporter.ToUnityAssetPath(approved[i]), unityPath, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Runs <see cref="AssetModificationProcessor.OnWillMoveAsset"/> across all processors.</summary>
    public static AssetMoveResult RunWillMoveAsset(string oldRelativeOrUnityPath, string newRelativeOrUnityPath)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return AssetMoveResult.DidNotMove;

        string src = AssetImporter.ToUnityAssetPath(oldRelativeOrUnityPath);
        string dst = AssetImporter.ToUnityAssetPath(newRelativeOrUnityPath);
        AssetMoveResult aggregate = AssetMoveResult.DidNotMove;

        for (int i = 0; i < descriptors.Count; i++)
        {
            Descriptor d = descriptors[i];

            if ((d.InstanceHooks & Hooks.WillMove) != 0)
            {
                AssetModificationProcessor? instance = Instantiate(d);
                if (instance != null)
                {
                    try
                    {
                        AssetMoveResult r = instance.OnWillMoveAsset(src, dst);
                        if (r == AssetMoveResult.FailedMove) return AssetMoveResult.FailedMove;
                        if (r == AssetMoveResult.DidMove) aggregate = AssetMoveResult.DidMove;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillMoveAsset('{src}', '{dst}') threw: {ex.Message}\n{ex.StackTrace}");
                    }
                }
            }

            if (d.StaticWillMove != null)
            {
                try
                {
                    if (d.StaticWillMove.Invoke(null, [src, dst]) is AssetMoveResult r)
                    {
                        if (r == AssetMoveResult.FailedMove) return AssetMoveResult.FailedMove;
                        if (r == AssetMoveResult.DidMove) aggregate = AssetMoveResult.DidMove;
                    }
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillMoveAsset('{src}', '{dst}') threw: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }

        return aggregate;
    }

    /// <summary>Runs <see cref="AssetModificationProcessor.OnWillDeleteAsset"/> across all processors.</summary>
    public static AssetDeleteResult RunWillDeleteAsset(string relativeOrUnityPath, RemoveAssetOptions options = RemoveAssetOptions.MoveAssetToTrash)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return AssetDeleteResult.DidNotDelete;

        string unityPath = AssetImporter.ToUnityAssetPath(relativeOrUnityPath);
        AssetDeleteResult aggregate = AssetDeleteResult.DidNotDelete;

        for (int i = 0; i < descriptors.Count; i++)
        {
            Descriptor d = descriptors[i];

            if ((d.InstanceHooks & Hooks.WillDelete) != 0)
            {
                AssetModificationProcessor? instance = Instantiate(d);
                if (instance != null)
                {
                    try
                    {
                        AssetDeleteResult r = instance.OnWillDeleteAsset(unityPath, options);
                        if (r == AssetDeleteResult.FailedDelete) return AssetDeleteResult.FailedDelete;
                        if (r == AssetDeleteResult.DidDelete) aggregate = AssetDeleteResult.DidDelete;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillDeleteAsset('{unityPath}') threw: {ex.Message}\n{ex.StackTrace}");
                    }
                }
            }

            if (d.StaticWillDelete != null)
            {
                try
                {
                    if (d.StaticWillDelete.Invoke(null, [unityPath, options]) is AssetDeleteResult r)
                    {
                        if (r == AssetDeleteResult.FailedDelete) return AssetDeleteResult.FailedDelete;
                        if (r == AssetDeleteResult.DidDelete) aggregate = AssetDeleteResult.DidDelete;
                    }
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Debug.LogError($"[AssetModificationProcessor] {d.Type.FullName}.OnWillDeleteAsset('{unityPath}') threw: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }

        return aggregate;
    }
}
