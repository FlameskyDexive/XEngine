using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Prefabs;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Utils;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>Finds live scene objects by identifier, hierarchy path or unique name.</summary>
internal static class SceneLocator
{
    /// <summary>Identifiers produced by the steps of the running batch; <c>$0</c> is the first step.</summary>
    internal static List<Guid>? BatchResults;

    public static Scene RequireScene(string? sceneNameOrPath = null)
    {
        if (!string.IsNullOrWhiteSpace(sceneNameOrPath))
        {
            Scene? found = ResolveOpenScene(sceneNameOrPath);
            if (found != null && !found.IsDisposed) return found;
            throw new SceneToolException($"No loaded scene matches '{sceneNameOrPath}'.");
        }
        return Scene.Current is { IsDisposed: false } scene ? scene : throw new SceneToolException("No scene is open.");
    }

    public static Scene? ResolveOpenScene(string? sceneNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(sceneNameOrPath)) return Scene.Current;
        string trimmed = sceneNameOrPath.Trim();
        if (string.Equals(trimmed, "DontDestroyOnLoad", StringComparison.OrdinalIgnoreCase))
            return SceneManager.GetDontDestroyOnLoadScene();
        Scene? byPath = SceneManager.GetSceneByPath(trimmed);
        if (byPath != null && !byPath.IsDisposed) return byPath;
        Scene? byName = SceneManager.GetSceneByName(trimmed);
        if (byName != null && !byName.IsDisposed) return byName;
        var slot = EditorSceneManager.FindSlotByPath(trimmed);
        if (slot is { IsLoaded: true, Scene: { IsDisposed: false } slotScene })
            return slotScene;
        return null;
    }

    public static string PathOf(GameObject go)
    {
        string parents = EditorUtils.GetHierarchyPath(go);
        return parents.Length == 0 ? go.Name : parents + "/" + go.Name;
    }

    private static bool IsHidden(GameObject go)
        => go.HideFlags.HasFlag(HideFlags.Hide) || go.HideFlags.HasFlag(HideFlags.HideAndDontSave);

    /// <summary>Scene objects in hierarchy order with their depth. Editor-only hidden objects are skipped.</summary>
    public static IEnumerable<(GameObject Object, int Depth)> Walk(GameObject? parent = null, int depth = 0, Scene? scene = null)
    {
        if (parent != null)
        {
            foreach (GameObject go in parent.Children)
            {
                if (IsHidden(go)) continue;
                yield return (go, depth);
                foreach (var child in Walk(go, depth + 1, scene)) yield return child;
            }
            yield break;
        }

        if (scene != null)
        {
            foreach (GameObject go in scene.RootObjects)
            {
                if (IsHidden(go)) continue;
                yield return (go, depth);
                foreach (var child in Walk(go, depth + 1, scene)) yield return child;
            }
            yield break;
        }

        // Default: walk all loaded managed scenes (including DontDestroyOnLoad) so multi-scene objects are found.
        if (SceneManager.SceneCount > 1 || SceneManager.GetDontDestroyOnLoadScene() != null)
        {
            for (int s = 0; s < SceneManager.SceneCount; s++)
            {
                Scene loaded = SceneManager.GetSceneAt(s);
                if (loaded.IsDisposed || !loaded.IsLoaded) continue;
                foreach (GameObject go in loaded.RootObjects)
                {
                    if (IsHidden(go)) continue;
                    yield return (go, depth);
                    foreach (var child in Walk(go, depth + 1, loaded)) yield return child;
                }
            }
            if (SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
            {
                foreach (GameObject go in ddol.RootObjects)
                {
                    if (IsHidden(go)) continue;
                    yield return (go, depth);
                    foreach (var child in Walk(go, depth + 1, ddol)) yield return child;
                }
            }
            yield break;
        }

        foreach (GameObject go in RequireScene().RootObjects)
        {
            if (IsHidden(go)) continue;
            yield return (go, depth);
            foreach (var child in Walk(go, depth + 1, null)) yield return child;
        }
    }

    public static GameObject Find(string? target)
    {
        target = target?.Trim();
        if (string.IsNullOrEmpty(target)) throw new SceneToolException("Pass an object: identifier, path (Canvas/Panel/Button) or unique name.");

        if (target[0] == '$' && int.TryParse(target.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int step))
        {
            if (BatchResults == null || step >= BatchResults.Count || BatchResults[step] == Guid.Empty)
                throw new SceneToolException($"'{target}' does not refer to an earlier batch step with an object.");
            return Undo.FindGO(BatchResults[step]) ?? throw new SceneToolException($"The object of step {step} no longer exists.");
        }
        if (Guid.TryParse(target, out Guid id))
            return Undo.FindGO(id) ?? Undo.FindComponent(id)?.GameObject
                ?? throw new SceneToolException($"No object with identifier {target} in the open scene.");

        // A leading slash means a path from the scene root; a plain name matches at any depth.
        string path = target.TrimStart('/');
        bool isPath = path.Length != target.Length || path.Contains('/');
        List<GameObject> matches = [.. Walk().Select(item => item.Object).Where(go => isPath ? PathOf(go) == path : go.Name == path)];
        // Object names may contain a slash themselves.
        if (matches.Count == 0 && isPath) matches = [.. Walk().Select(item => item.Object).Where(go => go.Name == target)];
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
            throw new SceneToolException($"'{target}' matches {matches.Count} objects. Use an identifier: {List(matches)}.");

        string name = path[(path.LastIndexOf('/') + 1)..];
        List<GameObject> similar = [.. Walk().Select(item => item.Object).Where(go => EditorUtils.MatchesSearch(go.Name, name))];
        throw new SceneToolException($"Object '{target}' not found." + (similar.Count > 0 ? $" Similar: {List(similar)}." : " List objects with runtime_scene_query."));
    }

    private static string List(List<GameObject> objects)
        => string.Join(", ", objects.Take(10).Select(go => $"{PathOf(go)} ({go.Identifier})")) + (objects.Count > 10 ? ", ..." : "");

    /// <summary>Find a component by identifier, type name, base type name or <c>Type[index]</c>.</summary>
    public static MonoBehaviour FindComponent(GameObject go, string? component)
    {
        component = component?.Trim();
        if (string.IsNullOrEmpty(component)) throw new SceneToolException("Pass a component type or identifier.");
        if (Guid.TryParse(component, out Guid id))
            return go.GetComponentByIdentifier(id) ?? throw new SceneToolException($"'{PathOf(go)}' has no component {component}.");

        string name = component;
        int index = -1;
        if (name[^1] == ']' && name.LastIndexOf('[') is int open and > 0
            && int.TryParse(name.AsSpan(open + 1, name.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out index))
            name = name[..open];

        List<MonoBehaviour> matches = [.. go.GetComponents().Where(c => IsNamed(c.GetType(), name))];
        if (matches.Count == 0) matches = [.. go.GetComponents().Where(c => HasBaseNamed(c.GetType(), name))];
        if (matches.Count == 0)
            throw new SceneToolException($"'{PathOf(go)}' has no component '{name}'. Components: {string.Join(", ", go.GetComponents().Select(c => c.GetType().Name).DefaultIfEmpty("none"))}.");
        if (index >= 0)
            return index < matches.Count ? matches[index] : throw new SceneToolException($"'{PathOf(go)}' has only {matches.Count} '{name}'.");
        return matches.Count == 1 ? matches[0]
            : throw new SceneToolException($"'{PathOf(go)}' has {matches.Count} '{name}'. Use {name}[0] to {name}[{matches.Count - 1}].");
    }

    public static bool IsNamed(Type type, string name)
        => type.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || type.FullName!.Equals(name, StringComparison.OrdinalIgnoreCase);

    public static bool HasBaseNamed(Type type, string name)
    {
        for (Type? current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType)
            if (IsNamed(current, name)) return true;
        return false;
    }
}

/// <summary>Names assets by path instead of GUID.</summary>
internal static class SceneAssets
{
    /// <summary>Project path, <c>path#sub-asset</c> or built-in path. Falls back to the GUID.</summary>
    public static string Describe(Guid guid)
    {
        if (BuiltInAssets.Entries.TryGetValue(guid, out var builtIn)) return builtIn.Path;
        if (EditorAssetBackend.Instance is not { } assets) return guid.ToString();
        if (assets.GuidToPath(guid) is { } path) return path;
        if (!assets.TryGetParentGuid(guid, out Guid parent) || assets.GuidToPath(parent) is not { } parentPath) return guid.ToString();

        SubAssetEntry[] siblings = assets.GetSubAssets(parent);
        string? name = siblings.FirstOrDefault(sub => sub.Guid == guid)?.Name;
        return $"{parentPath}#{(!string.IsNullOrEmpty(name) && siblings.Count(sub => sub.Name == name) == 1 ? name : guid)}";
    }

    public static Guid Resolve(string text, Type type)
    {
        if (EditorAssetBackend.Instance is not { } assets) throw new SceneToolException("The asset database is not ready.");
        if (Guid.TryParse(text, out Guid guid))
            return BuiltInAssets.IsBuiltIn(guid) || assets.GuidToPathIncludingSubAssets(guid) != null
                ? guid : throw new SceneToolException($"No asset with GUID {text}.");

        string path = text.Replace('\\', '/');
        if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) path = path["Assets/".Length..];
        int hash = path.LastIndexOf('#');
        string? subName = hash > 0 ? path[(hash + 1)..] : null;
        string file = hash > 0 ? path[..hash] : path;

        List<(Guid guid, string name, string parentPath, Type assetType)> all = [.. assets.FindAllOfType(type)];
        var matches = all.FindAll(asset => asset.parentPath.Equals(file, StringComparison.OrdinalIgnoreCase)
            && (subName == null || asset.name == subName || asset.guid.ToString() == subName));
        // The file itself wins over the assets inside it.
        if (matches.Count > 1 && subName == null && assets.PathToGuid(matches[0].parentPath) is var main && matches.Exists(m => m.guid == main))
            return main;
        if (matches.Count == 0 && !path.Contains('/')) matches = all.FindAll(asset => asset.name.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (matches.Count == 1) return matches[0].guid;

        bool ambiguous = matches.Count > 0;
        if (!ambiguous) matches = all.FindAll(asset => asset.name.Contains(System.IO.Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase));
        string list = string.Join(", ", matches.Take(10).Select(asset => Describe(asset.guid)));
        throw new SceneToolException(ambiguous
            ? $"'{text}' matches {matches.Count} {type.Name} assets: {list}."
            : $"No {type.Name} asset '{text}'." + (list.Length > 0 ? $" Similar: {list}." : ""));
    }
}

/// <summary>Up to three numbers where a missing one keeps the current value, for example <c>",5,"</c>.</summary>
internal sealed class VectorInput
{
    private readonly float?[] _values;

    private VectorInput(float?[] values) => _values = values;

    /// <param name="json">"x,y,z", an array, or a single number when <paramref name="uniform"/> is set.</param>
    public static VectorInput? Parse(JsonElement? json, string name, int size, int minimum, bool uniform = false)
    {
        if (json is not { } input || input.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        string[] parts = input.ValueKind switch
        {
            JsonValueKind.Array => [.. input.EnumerateArray().Select(v => v.ToString())],
            JsonValueKind.String => input.GetString()!.Trim(' ', '[', ']', '(', ')').Split(',', StringSplitOptions.TrimEntries),
            _ => [input.ToString()],
        };
        if (uniform && parts.Length == 1) parts = [.. Enumerable.Repeat(parts[0], size)];

        var values = new float?[size];
        bool valid = parts.Length >= minimum && parts.Length <= size;
        for (int i = 0; valid && i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            valid = float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value);
            values[i] = value;
        }
        if (!valid || values.All(v => v == null))
            throw new SceneToolException($"'{name}' expects {(size == 3 ? "x,y,z" : "x,y")}{(uniform ? " or one number" : "")}, got {input.GetRawText()}. Leave a part empty to keep it, for example \",5{(size == 3 ? "," : "")}\".");
        return new VectorInput(values);
    }

    public Float3 Over(Float3 current) => new(_values[0] ?? current.X, _values[1] ?? current.Y, _values[2] ?? current.Z);
    public Float3 AddTo(Float3 current) => new(current.X + (_values[0] ?? 0), current.Y + (_values[1] ?? 0), current.Z + (_values[2] ?? 0));
    public Float3 Times(Float3 current) => new(current.X * (_values[0] ?? 1), current.Y * (_values[1] ?? 1), current.Z * (_values[2] ?? 1));
    public Float2 Over(Float2 current) => new(_values[0] ?? current.X, _values[1] ?? current.Y);
    public Float2 AddTo(Float2 current) => new(current.X + (_values[0] ?? 0), current.Y + (_values[1] ?? 0));
}

/// <summary>
/// Edits on the open scene, shared by the scene tools. Each one validates its input first, records undo
/// and leaves the user's selection alone. Call them inside <see cref="Edit{T}"/>.
/// </summary>
internal static class SceneEditing
{
    private static bool s_changed;

    /// <summary>
    /// Run edits as one undo step that is rolled back on failure. In Play Mode changes are temporary:
    /// nothing is recorded, rolled back or marked as unsaved.
    /// </summary>
    public static T Edit<T>(string description, Func<T> edit)
    {
        Scene scene = SceneLocator.RequireScene();
        if (Undo.IsContinuous) throw new SceneToolException("The user is dragging an object in the Scene view. Try again when the drag ends.");

        bool wasDirty = EditorSceneManager.IsDirty;
        long selectionVersion = Selection.ChangeVersion;
        object[] selection = [.. Selection.Selected];
        s_changed = false;
        try
        {
            T result = Undo.RunTransaction(description, edit);
            if (s_changed && !Application.IsPlaying) EditorSceneManager.MarkDirty(description, "scene-tools");
            return result;
        }
        catch (Exception ex) when (Application.IsPlaying && s_changed)
        {
            throw new SceneToolException(ex.Message + " Play Mode has no undo, so the changes made before this error remain until it ends.");
        }
        finally
        {
            if (Selection.ChangeVersion != selectionVersion) RestoreSelection(selection);
            if (Application.IsPlaying) EditorSceneManager.IsDirty = wasDirty;
            // Marking dirty only refreshes the static batches of selected objects.
            scene.InvalidateStaticBatches();
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
        }
    }

    private static void RestoreSelection(object[] selection)
    {
        Selection.Clear();
        foreach (object item in selection)
        {
            // A rolled back delete recreates the object, so look it up again.
            object? current = item is GameObject go ? Undo.FindGO(go.Identifier) : item;
            if (current != null) Selection.AddToSelection(current);
        }
    }

    private static void Record(string description, Action undo, Action redo)
    {
        s_changed = true;
        Undo.RegisterAction(description, undo, redo);
    }

    /// <summary>Record a value of an object, then write it. Skipped when nothing changes.</summary>
    private static void Change<T>(GameObject go, string description, T before, T after, Action<GameObject, T> write)
    {
        if (EqualityComparer<T>.Default.Equals(before, after)) return;
        Guid id = go.Identifier;
        void Apply(T value)
        {
            if (Undo.FindGO(id) is not { } current) return;
            write(current, value);
            PrefabUtility.DetectGOOverrides(current);
        }
        Record(description, () => Apply(before), () => Apply(after));
        Apply(after);
    }

    // ================================================================
    //  Objects
    // ================================================================

    public static GameObject Create(string? name, string? shape, string? prefab, GameObject? parent)
    {
        DefaultModel model = default;
        bool hasShape = !string.IsNullOrEmpty(shape) && !shape.Equals("empty", StringComparison.OrdinalIgnoreCase);
        bool hasPrefab = !string.IsNullOrEmpty(prefab);
        if (hasShape && hasPrefab) throw new SceneToolException("Pass either 'shape' or 'prefab', not both.");
        if (hasShape && !(Enum.TryParse(shape, ignoreCase: true, out model)
            && model is DefaultModel.Cube or DefaultModel.Sphere or DefaultModel.Cylinder or DefaultModel.Plane))
            throw new SceneToolException($"Unknown shape '{shape}'. Use empty, cube, sphere, cylinder or plane.");
        if (name != null) ValidateName(name);

        GameObject go = hasPrefab
            ? PrefabUtility.InstantiatePrefab(SceneAssets.Resolve(prefab!, typeof(PrefabAsset)))
                ?? throw new SceneToolException($"Prefab '{prefab}' could not be loaded.")
            : new GameObject(name ?? (hasShape ? model.ToString() : "GameObject"));
        if (name != null) go.Name = name;
        if (hasShape)
        {
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.Mesh = new AssetRef<Mesh>(BuiltInAssets.GuidForMesh(model));
            renderer.Material = new AssetRef<Material>(BuiltInAssets.GuidFor(DefaultMaterial.Standard));
        }

        SceneLocator.RequireScene().Add(go);
        s_changed = true;
        // Serialized when the step is flushed, so later edits in the same call are part of it.
        Undo.RegisterCreatedObject(go, "Create GameObject");
        if (parent != null) go.SetParent(parent, worldPositionStays: false);
        if (parent != null && (parent.RectTransform != null || parent.GetComponent<GameCanvas>() != null)) go.EnsureRectTransform();
        return go;
    }

    public static GameObject Duplicate(GameObject source, string? name)
    {
        if (name != null) ValidateName(name);
        GameObject copy = GameObjectClipboard.Duplicate([source]).FirstOrDefault()
            ?? throw new SceneToolException($"'{SceneLocator.PathOf(source)}' could not be duplicated. See runtime_logs.");
        if (name != null) copy.Name = name;
        s_changed = true;
        Undo.RegisterCreatedObject(copy, "Duplicate");
        return copy;
    }

    public static void Delete(GameObject go)
    {
        if (IsPrefabChild(go)) throw new SceneToolException($"'{SceneLocator.PathOf(go)}' is part of a prefab instance. Edit the prefab or unpack the instance first.");
        s_changed = true;
        HierarchyPanel.DeleteGameObject(go);
    }

    public static void Rename(GameObject go, string name)
    {
        ValidateName(name);
        Change(go, "Change Name", go.Name, name, static (g, v) => g.Name = v);
    }

    public static void SetEnabled(GameObject go, bool value)
        => Change(go, "Toggle Enabled", go.Enabled, value, static (g, v) => g.Enabled = v);

    public static void SetStatic(GameObject go, bool value, bool includeChildren)
    {
        foreach (GameObject item in WithChildren(go, includeChildren))
            Change(item, "Toggle Static", item.IsStatic, value, static (g, v) => g.IsStatic = v);
    }

    public static void SetTag(GameObject go, string tag)
    {
        int index = TagLayerManager.GetTagIndex(tag);
        if (index < 0) throw new SceneToolException($"Unknown tag '{tag}'. Available: {Names(TagLayerManager.tags)}.");
        Change(go, "Change Tag", go.TagIndex, index, static (g, v) => g.TagIndex = v);
    }

    public static void SetLayer(GameObject go, string layer, bool includeChildren)
    {
        IReadOnlyList<string> layers = TagLayerManager.GetLayers();
        int index = layer.Length == 0 ? -1 : TagLayerManager.GetLayerIndex(layer);
        if (index < 0 && !(int.TryParse(layer, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < layers.Count))
            throw new SceneToolException($"Unknown layer '{layer}'. Available: {Names(layers)}.");
        foreach (GameObject item in WithChildren(go, includeChildren))
            Change(item, "Change Layer", item.LayerIndex, index, static (g, v) => g.LayerIndex = v);
    }

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Where(n => !string.IsNullOrEmpty(n)));

    private static IEnumerable<GameObject> WithChildren(GameObject go, bool includeChildren)
        => includeChildren ? go.GetChildrenDeep().Prepend(go) : [go];

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new SceneToolException("An object name cannot be empty.");
    }

    /// <summary>True for objects that come from the prefab asset. The hierarchy cannot move or delete those either.</summary>
    private static bool IsPrefabChild(GameObject go)
        => go.Parent is { IsPrefabInstance: true, PrefabChildCount: >= 0 } parent && parent.Children.IndexOf(go) < parent.PrefabChildCount;

    private readonly record struct Place(Guid Parent, int Index, Float3 Position, Quaternion Rotation, Float3 Scale);

    /// <param name="parent">New parent, or null for the scene root.</param>
    /// <param name="index">Position among the siblings; null keeps the order or appends to a new parent.</param>
    public static void Move(GameObject go, GameObject? parent, int? index, bool worldPositionStays)
    {
        bool reparent = parent != go.Parent;
        if (IsPrefabChild(go)) throw new SceneToolException($"'{SceneLocator.PathOf(go)}' is part of a prefab instance and cannot be moved in the hierarchy.");
        if (reparent && parent is { IsPrefabInstance: true, PrefabChildCount: >= 0 })
            throw new SceneToolException($"'{SceneLocator.PathOf(parent)}' is a prefab instance. Unpack it before adding children.");
        if (parent != null && GameObject.IsChildOrSameTransform(parent, go))
            throw new SceneToolException($"'{SceneLocator.PathOf(go)}' cannot become a child of itself.");
        if (index < 0) throw new SceneToolException("'index' cannot be negative.");

        Place before = PlaceOf(go);
        if (reparent) go.SetParent(parent!, worldPositionStays);
        if (index is { } order) SetOrder(go, order);
        Place after = PlaceOf(go);
        if (before == after) return;

        Guid id = go.Identifier;
        Record("Reparent", () => Restore(id, before), () => Restore(id, after));
    }

    private static Place PlaceOf(GameObject go) => new(go.Parent?.Identifier ?? Guid.Empty, OrderOf(go),
        go.Transform.LocalPosition, go.Transform.LocalRotation, go.Transform.LocalScale);

    private static void Restore(Guid id, Place place)
    {
        if (Undo.FindGO(id) is not { } go) return;
        GameObject? parent = place.Parent == Guid.Empty ? null : Undo.FindGO(place.Parent);
        if (parent == null && place.Parent != Guid.Empty) return;
        go.SetParent(parent!, worldPositionStays: false);
        SetOrder(go, place.Index);
        go.Transform.SetLocalTransform(place.Position, place.Rotation, place.Scale);
    }

    public static int OrderOf(GameObject go) => go.GetSiblingIndex() ?? go.Scene?.GetRootIndex(go) ?? -1;

    private static void SetOrder(GameObject go, int index)
    {
        if (go.Parent != null) go.SetSiblingIndex(index);
        else go.Scene?.SetRootIndex(go, index);
    }

    // ================================================================
    //  Transform
    // ================================================================

    public static void SetTransform(GameObject go, VectorInput? position, VectorInput? rotation, VectorInput? scale, bool world, bool relative)
    {
        Transform t = go.Transform;
        var before = (t.LocalPosition, t.LocalRotation, t.LocalScale);
        if (position != null)
        {
            Float3 current = world ? t.Position : t.LocalPosition;
            Float3 next = relative ? position.AddTo(current) : position.Over(current);
            if (world) t.Position = next; else t.LocalPosition = next;
        }
        ApplyRotationAndScale(t, rotation, scale, world, relative);
        var after = (t.LocalPosition, t.LocalRotation, t.LocalScale);
        Change(go, "Transform", before, after, static (g, v) => g.Transform.SetLocalTransform(v.LocalPosition, v.LocalRotation, v.LocalScale));
    }

    private static void ApplyRotationAndScale(Transform t, VectorInput? rotation, VectorInput? scale, bool world, bool relative)
    {
        if (rotation != null && relative)
        {
            Quaternion delta = Quaternion.FromEuler(rotation.AddTo(Float3.Zero));
            if (world) t.Rotation = delta * t.Rotation; else t.LocalRotation = t.LocalRotation * delta;
        }
        else if (rotation != null)
        {
            if (world) t.EulerAngles = rotation.Over(t.EulerAngles); else t.LocalEulerAngles = rotation.Over(t.LocalEulerAngles);
        }
        if (scale != null) t.LocalScale = relative ? scale.Times(t.LocalScale) : scale.Over(t.LocalScale);
    }

    /// <summary>True when anchors place the object. A canvas is placed by its transform instead.</summary>
    public static bool IsCanvasElement(GameObject go) => go.RectTransform != null && go.GetComponent<GameCanvas>() == null;

    /// <summary>Layout values to change on a canvas element. Null keeps the current value.</summary>
    public sealed record RectInput(VectorInput? Position, VectorInput? Size, VectorInput? SizeDelta,
        VectorInput? AnchorMin, VectorInput? AnchorMax, VectorInput? Pivot)
    {
        public bool HasLayout => Size != null || SizeDelta != null || AnchorMin != null || AnchorMax != null || Pivot != null;
    }

    private readonly record struct RectState(Float2 AnchorMin, Float2 AnchorMax, Float2 Pivot, Float2 SizeDelta,
        Float3 Position, Quaternion Rotation, Float3 Scale)
    {
        public static RectState Of(RectTransform r)
            => new(r.AnchorMin, r.AnchorMax, r.Pivot, r.SizeDelta, r.AnchoredPosition3D, r.LocalRotation, r.LocalScale);

        public void ApplyTo(RectTransform r)
        {
            (r.AnchorMin, r.AnchorMax, r.Pivot, r.SizeDelta) = (AnchorMin, AnchorMax, Pivot, SizeDelta);
            (r.AnchoredPosition3D, r.LocalRotation, r.LocalScale) = (Position, Rotation, Scale);
        }
    }

    public static void SetRect(GameObject go, RectInput input, VectorInput? rotation, VectorInput? scale, bool relative)
    {
        RectTransform rect = go.RectTransform!;
        RectState before = RectState.Of(rect);
        if (input.AnchorMin != null) rect.AnchorMin = input.AnchorMin.Over(rect.AnchorMin);
        if (input.AnchorMax != null) rect.AnchorMax = input.AnchorMax.Over(rect.AnchorMax);
        if (input.Pivot != null) rect.Pivot = input.Pivot.Over(rect.Pivot);
        if (input.SizeDelta != null) rect.SizeDelta = relative ? input.SizeDelta.AddTo(rect.SizeDelta) : input.SizeDelta.Over(rect.SizeDelta);
        if (input.Size != null)
        {
            Float2 current = SizeOf(go);
            rect.SizeDelta += (relative ? input.Size.AddTo(current) : input.Size.Over(current)) - current;
        }
        if (input.Position != null)
            rect.AnchoredPosition3D = relative ? input.Position.AddTo(rect.AnchoredPosition3D) : input.Position.Over(rect.AnchoredPosition3D);
        ApplyRotationAndScale(go.Transform, rotation, scale, world: false, relative);

        RectState after = RectState.Of(rect);
        MonoBehaviour component = rect;
        ChangeComponent(component, "Transform", before, after, static (c, v) => v.ApplyTo((RectTransform)c));
    }

    /// <summary>
    /// Width and height from the anchors and the size delta. Unlike <see cref="RectTransform.ComputedRect"/>
    /// this is correct before the next layout pass.
    /// </summary>
    public static Float2 SizeOf(GameObject go)
    {
        if (!IsCanvasElement(go)) return go.GetComponentInParent<GameCanvas>()?.RootRect.Size ?? Float2.Zero;
        RectTransform rect = go.RectTransform!;
        Float2 span = rect.AnchorMax - rect.AnchorMin;
        Float2 parent = span.Equals(Float2.Zero) || go.Parent == null ? Float2.Zero : SizeOf(go.Parent);
        return new Float2(parent.X * span.X + rect.SizeDelta.X, parent.Y * span.Y + rect.SizeDelta.Y);
    }

    // ================================================================
    //  Components
    // ================================================================

    /// <summary>Component types the Add Component menu can offer, from the current script assemblies only.</summary>
    public static IEnumerable<Type> ComponentTypes()
    {
        var scripts = ScriptAssemblyManager.GetScriptAssemblies();
        return EditorUtils.GetAllTypes().Where(type => typeof(MonoBehaviour).IsAssignableFrom(type) && !type.IsAbstract
            && !type.ContainsGenericParameters && type.Name != "MissingMonobehaviour"
            // An unloaded script assembly can linger after a reload.
            && (!type.Assembly.IsCollectible || scripts.Contains(type.Assembly)));
    }

    public static Type ResolveComponentType(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) throw new SceneToolException("Pass a component type.");
        List<Type> matches = [.. ComponentTypes().Where(type => SceneLocator.IsNamed(type, name))];
        if (matches.Count > 1 && matches.FindAll(GameObjectInspector.IsAddComponentTypeVisible) is { Count: > 0 } visible) matches = visible;
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
            throw new SceneToolException($"'{name}' matches several components: {string.Join(", ", matches.Select(type => type.FullName))}. Use the full name.");
        string similar = string.Join(", ", ComponentTypes().Where(type => EditorUtils.MatchesSearch(type.Name, name)).Take(10).Select(type => type.Name));
        throw new SceneToolException($"Unknown component '{name}'." + (similar.Length > 0 ? $" Similar: {similar}." : " List them with runtime_component_types."));
    }

    public static MonoBehaviour AddComponent(GameObject go, Type type)
    {
        if (type == typeof(RectTransform) && go.RectTransform != null)
            throw new SceneToolException($"'{SceneLocator.PathOf(go)}' already has a RectTransform.");

        MonoBehaviour[] existing = [.. go.GetComponents()];
        MonoBehaviour added = go.AddComponent(type) ?? throw new SceneToolException($"{type.Name} could not be added. See runtime_logs.");
        if (added is Camera camera) StandardAdditionalCameraData.GetOrAdd(camera);
        else if (added is Light light) StandardAdditionalLightData.GetOrAdd(light);
        Presets.PresetUtility.ApplyDefaultTo(added);

        // Required components arrive with it. Record each one, or undo would leave them behind.
        foreach (MonoBehaviour component in go.GetComponents().Except(existing).ToArray())
        {
            Guid owner = go.Identifier, id = component.Identifier;
            Func<GameObject, MonoBehaviour?> restore = Snapshot(component);
            Record("Add Component",
                () => { if (Undo.FindComponent(id) is { } c) c.GameObject.RemoveComponent(c); },
                () => { if (Undo.FindGO(owner) is { } g) restore(g); });
        }
        return added;
    }

    public static void RemoveComponent(MonoBehaviour component)
    {
        GameObject go = component.GameObject;
        int index = component.GetSiblingIndex() ?? 0;
        if (go.IsPrefabInstance && index < go.PrefabComponentCount)
            throw new SceneToolException($"{component.GetType().Name} is part of a prefab instance. Edit the prefab or unpack the instance first.");
        if (go.IsComponentRequired(component, out Type dependent))
            throw new SceneToolException($"{component.GetType().Name} is required by {dependent.Name}. Remove {dependent.Name} first.");

        Guid owner = go.Identifier, id = component.Identifier;
        Func<GameObject, MonoBehaviour?> restore = Snapshot(component);
        Record("Remove Component",
            () => { if (Undo.FindGO(owner) is { } g) restore(g)?.SetSiblingIndex(index); },
            () => { if (Undo.FindComponent(id) is { } c) c.GameObject.RemoveComponent(c); });
        go.RemoveComponent(component);
    }

    /// <summary>Returns a function that adds an equal component with the same identifier.</summary>
    private static Func<GameObject, MonoBehaviour?> Snapshot(MonoBehaviour component)
    {
        Type type = component.GetType();
        Guid id = component.Identifier;
        var data = Echo.Serializer.Serialize(type, component);
        // Echo copies referenced scene objects into the snapshot. Point those fields at the live ones again.
        var references = SceneValueConverter.Fields(type)
            .Where(field => SceneValueConverter.HoldsSceneReferences(field.GetValue(component)))
            .Select(field => (Field: field, Value: SceneValueConverter.Capture(field.GetValue(component)))).ToArray();
        return go =>
        {
            if (Echo.Serializer.Deserialize(data, type) is not MonoBehaviour restored) return null;
            restored.Identifier = id;
            foreach (var (field, value) in references) field.SetValue(restored, value());
            go.AddComponent(restored);
            return restored;
        };
    }

    /// <summary>Set several values. All of them are checked before the first one is written.</summary>
    public static void SetValues(MonoBehaviour component, JsonElement values)
    {
        if (values.ValueKind != JsonValueKind.Object || !values.EnumerateObject().Any())
            throw new SceneToolException("'values' expects an object such as {\"Intensity\": 2, \"color/a\": 0.5}.");

        var changes = new List<(ComponentValue Target, Func<object?> Before, Func<object?> After)>();
        void Collect(string path, JsonElement json)
        {
            ComponentValue target = ComponentValue.Parse(component, path);
            object? current = target.Get(component);
            // Merge into a nested object instead of resetting the fields that were not passed.
            if (json.ValueKind == JsonValueKind.Object && current != null && SceneValueConverter.IsPlainObject(current.GetType()))
            {
                foreach (JsonProperty property in json.EnumerateObject()) Collect($"{target.Path}/{property.Name}", property.Value);
                return;
            }
            object? next = SceneValueConverter.FromJson(json, target.Type, target.Path);
            changes.Add((target, SceneValueConverter.Capture(current), SceneValueConverter.Capture(next)));
        }
        foreach (JsonProperty property in values.EnumerateObject()) Collect(property.Name, property.Value);

        foreach (var (target, before, after) in changes)
            ChangeComponent(component, "Modify Properties", before, after, (c, value) => target.Set(c, value()));
    }

    /// <summary>Record a component value, then write it. The component is looked up again on undo.</summary>
    private static void ChangeComponent<T>(MonoBehaviour component, string description, T before, T after, Action<MonoBehaviour, T> write)
    {
        if (EqualityComparer<T>.Default.Equals(before, after)) return;
        Guid id = component.Identifier;
        void Apply(T value)
        {
            if (Undo.FindComponent(id) is not { } current) return;
            write(current, value);
            current.OnValidate();
            PrefabUtility.DetectComponentOverrides(current.GameObject, current);
        }
        Record(description, () => Apply(before), () => Apply(after));
        Apply(after);
    }
}
