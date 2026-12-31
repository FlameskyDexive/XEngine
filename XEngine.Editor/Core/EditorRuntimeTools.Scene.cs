using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using ModelContextProtocol.Server;
using XEngine.Ai.Server;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Packaging;
using XEngine.Editor.Prefabs;
using XEngine.Editor.Projects;
using XEngine.Editor.Utils;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>
/// Scene editing on the open scene: hierarchy, transforms, UI rects, components, undo and scene files.
/// Every edit is one undo step and marks the scene as unsaved; nothing is written to disk until it is saved.
/// </summary>
public static partial class EditorRuntimeTools
{
    private const string TargetHelp = "Object identifier, hierarchy path (Canvas/Panel/Button) or unique name.";
    private const string VectorHelp = " Text \"x,y,z\" or an array. Leave a part empty to keep it: \",5,\" changes only y.";

    // ================================================================
    //  Read
    // ================================================================

    [McpServerTool(Name = "runtime_scene_query", UseStructuredContent = true, ReadOnly = true)]
    [Description("List objects of the open scene(s) in hierarchy order with path, identifier and component types. Filters combine. Includes unsaved changes.")]
    public static Task<SceneQueryResult> SceneQuery(
        MainThreadDispatcher dispatcher,
        [Description("Only objects whose name contains this text.")] string? name = null,
        [Description("Only objects with this component type or a type derived from it.")] string? component = null,
        [Description("Only objects with this tag.")] string? tag = null,
        [Description("Only objects below this one. " + TargetHelp)] string? parent = null,
        [Description("Levels to descend, 0 = only the top level. Omit for all.")] int? depth = null,
        [Description("Skip objects that are disabled or have a disabled parent.")] bool activeOnly = false,
        [Description("Matches to skip, for paging.")] int offset = 0,
        [Description("Max objects to return, 1-2000.")] int limit = 200,
        [Description("Optional loaded scene name or path to restrict query to. Omit to query all loaded scenes.")] string? scene = null)
        => OnMainThread(dispatcher, () =>
        {
            Scene? filterScene = string.IsNullOrWhiteSpace(scene) ? null : SceneLocator.RequireScene(scene);
            Scene displayScene = filterScene ?? SceneLocator.RequireScene();
            GameObject? root = string.IsNullOrEmpty(parent) ? null : SceneLocator.Find(parent);
            List<GameObject> matches = [.. SceneLocator.Walk(root, 0, filterScene)
                .Where(item => depth == null || item.Depth <= depth)
                .Select(item => item.Object)
                .Where(go => EditorUtils.MatchesSearch(go.Name, name)
                    && (string.IsNullOrEmpty(component) || go.GetComponents().Any(c => SceneLocator.HasBaseNamed(c.GetType(), component)))
                    && (string.IsNullOrEmpty(tag) || go.CompareTag(tag))
                    && (!activeOnly || go.EnabledInHierarchy))];
            offset = Math.Max(0, offset);
            SceneNode[] page = [.. matches.Skip(offset).Take(Math.Clamp(limit, 1, 2000)).Select(go => new SceneNode(
                SceneLocator.PathOf(go), go.Identifier.ToString(), go.EnabledInHierarchy, go.ChildCount,
                [.. go.GetComponents().Select(c => c.GetType().Name)]))];
            return new SceneQueryResult
            {
                Scene = displayScene.Name, ScenePath = EditorSceneManager.FindSlot(displayScene)?.Path ?? EditorSceneManager.CurrentScenePath,
                IsDirty = EditorSceneManager.IsSceneDirty(displayScene),
                Total = matches.Count, Truncated = offset + page.Length < matches.Count, Objects = page,
            };
        });

    [McpServerTool(Name = "runtime_object_get", UseStructuredContent = true, ReadOnly = true)]
    [Description("Read one object: transform, UI rect, children and every component with its values. The values have the form runtime_component_set accepts.")]
    public static Task<SceneObjectResult> ObjectGet(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Return the values of this component only: type, Type[index] or identifier.")] string? component = null,
        [Description("False returns component types without their values.")] bool values = true)
        => OnMainThread(dispatcher, () =>
        {
            GameObject go = SceneLocator.Find(target);
            MonoBehaviour? only = string.IsNullOrEmpty(component) ? null : SceneLocator.FindComponent(go, component);
            return new SceneObjectResult { Object = View(go, only, values, details: true) };
        });

    [McpServerTool(Name = "runtime_component_types", UseStructuredContent = true, ReadOnly = true)]
    [Description("List component types that can be added to objects, including project scripts.")]
    public static Task<ComponentTypesResult> ComponentTypes(
        MainThreadDispatcher dispatcher,
        [Description("Only types whose name or menu path contains this text.")] string? filter = null)
        => OnMainThread(dispatcher, () => new ComponentTypesResult
        {
            Types = [.. SceneEditing.ComponentTypes().Where(GameObjectInspector.IsAddComponentTypeVisible)
                .Select(type => new ComponentType(type.Name, type.FullName!, type.GetCustomAttribute<AddComponentMenuAttribute>()?.Path))
                .Where(type => EditorUtils.MatchesSearch(type.Name, filter) || EditorUtils.MatchesSearch(type.Menu ?? "", filter))
                .OrderBy(type => type.Name, StringComparer.OrdinalIgnoreCase)],
        });

    // ================================================================
    //  Objects
    // ================================================================

    [McpServerTool(Name = "runtime_object_create", UseStructuredContent = true)]
    [Description("Create an object in the open scene: empty, a basic shape or a prefab instance. Position, rotation and scale are relative to the parent. Children of a canvas get a RectTransform. UI controls such as buttons are created with runtime_menu.")]
    public static Task<SceneObjectResult> ObjectCreate(
        MainThreadDispatcher dispatcher,
        [Description("Object name.")] string? name = null,
        [Description("empty | cube | sphere | cylinder | plane")] string? shape = null,
        [Description("Prefab asset path or GUID to instantiate.")] string? prefab = null,
        [Description("Parent object. " + TargetHelp)] string? parent = null,
        [Description("Local position; anchored position on a canvas." + VectorHelp)] JsonElement? position = null,
        [Description("Local rotation in degrees." + VectorHelp)] JsonElement? rotation = null,
        [Description("Local scale. A single number scales all axes." + VectorHelp)] JsonElement? scale = null,
        [Description("Canvas elements only: width and height, \"w,h\".")] JsonElement? size = null,
        [Description("Component types to add.")] string[]? components = null,
        [Description("Position among the siblings, 0 = first.")] int? index = null)
        => EditScene(dispatcher, "Create GameObject", () => CreateStep(name, shape, prefab, parent, position, rotation, scale, size, components, index));

    private static SceneObjectResult CreateStep(string? name = null, string? shape = null, string? prefab = null, string? parent = null,
        JsonElement? position = null, JsonElement? rotation = null, JsonElement? scale = null, JsonElement? size = null,
        string[]? components = null, int? index = null)
    {
        GameObject? owner = IsRoot(parent) ? null : SceneLocator.Find(parent);
        Type[] types = [.. (components ?? []).Select(SceneEditing.ResolveComponentType)];
        GameObject go = SceneEditing.Create(name, shape, prefab, owner);
        foreach (Type type in types)
            if (type != typeof(RectTransform) || go.RectTransform == null) SceneEditing.AddComponent(go, type);
        if (HasValue(position) || HasValue(rotation) || HasValue(scale) || HasValue(size))
            TransformStep(go.Identifier.ToString(), position, rotation, scale, size: size);
        if (index != null) SceneEditing.Move(go, go.Parent, index, worldPositionStays: true);
        return Edited(go);
    }

    [McpServerTool(Name = "runtime_object_modify", UseStructuredContent = true)]
    [Description("Change an object's name, enabled or static state, tag, layer, parent or order. Omitted values stay as they are.")]
    public static Task<SceneObjectResult> ObjectModify(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("New name.")] string? name = null,
        [Description("Enable or disable the object.")] bool? enabled = null,
        [Description("Set the static flag.")] bool? isStatic = null,
        [Description("Tag name.")] string? tag = null,
        [Description("Layer name or index.")] string? layer = null,
        [Description("New parent; \"/\" moves the object to the scene root. " + TargetHelp)] string? parent = null,
        [Description("Position among the siblings, 0 = first.")] int? index = null,
        [Description("Keep the world position when the parent changes. False keeps the local values.")] bool keepWorldPosition = true,
        [Description("Apply isStatic and layer to all children too.")] bool includeChildren = false)
        => EditScene(dispatcher, "Modify GameObject", () => ModifyStep(target, name, enabled, isStatic, tag, layer, parent, index, keepWorldPosition, includeChildren));

    private static SceneObjectResult ModifyStep(string target, string? name = null, bool? enabled = null, bool? isStatic = null,
        string? tag = null, string? layer = null, string? parent = null, int? index = null, bool keepWorldPosition = true, bool includeChildren = false)
    {
        GameObject go = SceneLocator.Find(target);
        if (parent != null || index != null)
            SceneEditing.Move(go, parent == null ? go.Parent : IsRoot(parent) ? null : SceneLocator.Find(parent), index, keepWorldPosition);
        if (name != null) SceneEditing.Rename(go, name);
        if (tag != null) SceneEditing.SetTag(go, tag);
        if (layer != null) SceneEditing.SetLayer(go, layer, includeChildren);
        if (isStatic is { } still) SceneEditing.SetStatic(go, still, includeChildren);
        if (enabled is { } on) SceneEditing.SetEnabled(go, on);
        return Edited(go);
    }

    [McpServerTool(Name = "runtime_object_transform", UseStructuredContent = true)]
    [Description("Move, rotate, scale or resize an object. On canvas elements position is the anchored position, and size, sizeDelta, anchorMin, anchorMax and pivot are available.")]
    public static Task<SceneObjectResult> ObjectTransform(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Position." + VectorHelp)] JsonElement? position = null,
        [Description("Rotation in degrees, as shown in the Inspector." + VectorHelp)] JsonElement? rotation = null,
        [Description("Local scale. A single number scales all axes." + VectorHelp)] JsonElement? scale = null,
        [Description("Position and rotation are in world space instead of relative to the parent.")] bool world = false,
        [Description("Add to the current values instead of replacing them. Scale is multiplied.")] bool relative = false,
        [Description("Canvas elements only: width and height, \"w,h\", whatever the anchors are.")] JsonElement? size = null,
        [Description("Canvas elements only: size relative to the anchors, \"w,h\".")] JsonElement? sizeDelta = null,
        [Description("Canvas elements only: lower left anchor, 0-1, \"x,y\".")] JsonElement? anchorMin = null,
        [Description("Canvas elements only: upper right anchor, 0-1, \"x,y\".")] JsonElement? anchorMax = null,
        [Description("Canvas elements only: pivot, 0-1, \"x,y\".")] JsonElement? pivot = null)
        => EditScene(dispatcher, "Transform", () => TransformStep(target, position, rotation, scale, world, relative, size, sizeDelta, anchorMin, anchorMax, pivot));

    private static SceneObjectResult TransformStep(string target, JsonElement? position = null, JsonElement? rotation = null,
        JsonElement? scale = null, bool world = false, bool relative = false, JsonElement? size = null, JsonElement? sizeDelta = null,
        JsonElement? anchorMin = null, JsonElement? anchorMax = null, JsonElement? pivot = null)
    {
        GameObject go = SceneLocator.Find(target);
        bool isElement = SceneEditing.IsCanvasElement(go);
        VectorInput? turn = VectorInput.Parse(rotation, "rotation", 3, 3), stretch = VectorInput.Parse(scale, "scale", 3, 3, uniform: true);
        VectorInput? place = VectorInput.Parse(position, "position", 3, isElement ? 2 : 3);
        var rect = new SceneEditing.RectInput(place, VectorInput.Parse(size, "size", 2, 2), VectorInput.Parse(sizeDelta, "sizeDelta", 2, 2),
            VectorInput.Parse(anchorMin, "anchorMin", 2, 2), VectorInput.Parse(anchorMax, "anchorMax", 2, 2), VectorInput.Parse(pivot, "pivot", 2, 2));
        if (place == null && turn == null && stretch == null && !rect.HasLayout)
            throw new SceneToolException("Nothing to change. Pass position, rotation, scale or a UI rect value.");

        if (isElement)
        {
            if (world) throw new SceneToolException($"'{SceneLocator.PathOf(go)}' is placed by its anchors, so 'world' does not apply. Set position relative to them.");
            SceneEditing.SetRect(go, rect, turn, stretch, relative);
        }
        else
        {
            if (rect.HasLayout) throw new SceneToolException($"'{SceneLocator.PathOf(go)}' is not a canvas element. Use scale instead of size, anchors or pivot.");
            SceneEditing.SetTransform(go, place, turn, stretch, world, relative);
        }
        return Edited(go);
    }

    [McpServerTool(Name = "runtime_object_duplicate", UseStructuredContent = true)]
    [Description("Duplicate an object with its children, next to the original.")]
    public static Task<SceneObjectResult> ObjectDuplicate(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Name of the copy. Omit for an automatic one.")] string? name = null)
        => EditScene(dispatcher, "Duplicate", () => DuplicateStep(target, name));

    private static SceneObjectResult DuplicateStep(string target, string? name = null)
        => Edited(SceneEditing.Duplicate(SceneLocator.Find(target), name));

    [McpServerTool(Name = "runtime_object_delete", UseStructuredContent = true, Destructive = true)]
    [Description("Delete an object with its children from the open scene. runtime_undo restores it.")]
    public static Task<SceneObjectResult> ObjectDelete(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target)
        => EditScene(dispatcher, "Delete GameObject", () => DeleteStep(target));

    private static SceneObjectResult DeleteStep(string target)
    {
        GameObject go = SceneLocator.Find(target);
        var result = new SceneObjectResult { Id = go.Identifier.ToString(), Path = SceneLocator.PathOf(go) };
        SceneEditing.Delete(go);
        return result;
    }

    // ================================================================
    //  Components
    // ================================================================

    [McpServerTool(Name = "runtime_component_add", UseStructuredContent = true)]
    [Description("Add a component to an object, with the components it requires, and optionally set its values.")]
    public static Task<SceneObjectResult> ComponentAdd(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Component type from runtime_component_types.")] string component,
        [Description("Values to set, as in runtime_component_set.")] JsonElement? values = null)
        => EditScene(dispatcher, "Add Component", () => ComponentAddStep(target, component, values));

    private static SceneObjectResult ComponentAddStep(string target, string component, JsonElement? values = null)
    {
        GameObject go = SceneLocator.Find(target);
        MonoBehaviour added = SceneEditing.AddComponent(go, SceneEditing.ResolveComponentType(component));
        if (HasValue(values)) SceneEditing.SetValues(added, values!.Value);
        return Edited(go, added);
    }

    [McpServerTool(Name = "runtime_component_set", UseStructuredContent = true)]
    [Description("Change component values. Read them first with runtime_object_get. Every value is checked before anything changes.")]
    public static Task<SceneObjectResult> ComponentSet(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Component type, Type[index] when there are several, or identifier.")] string component,
        [Description("Values by name, for example {\"Enabled\": true, \"Intensity\": 2, \"color\": \"#FF8800\", \"Materials[0]\": \"Materials/Red.mat\", \"Points[0]/x\": 1}. Vectors are arrays, enums are names, assets are paths, scene objects are identifiers or paths, null clears a reference.")] JsonElement values)
        => EditScene(dispatcher, "Modify Properties", () => ComponentSetStep(target, component, values));

    private static SceneObjectResult ComponentSetStep(string target, string component, JsonElement values)
    {
        GameObject go = SceneLocator.Find(target);
        MonoBehaviour changed = SceneLocator.FindComponent(go, component);
        SceneEditing.SetValues(changed, values);
        return Edited(go, changed);
    }

    [McpServerTool(Name = "runtime_component_remove", UseStructuredContent = true, Destructive = true)]
    [Description("Remove a component from an object. runtime_undo restores it.")]
    public static Task<SceneObjectResult> ComponentRemove(
        MainThreadDispatcher dispatcher,
        [Description(TargetHelp)] string target,
        [Description("Component type, Type[index] when there are several, or identifier.")] string component)
        => EditScene(dispatcher, "Remove Component", () => ComponentRemoveStep(target, component));

    private static SceneObjectResult ComponentRemoveStep(string target, string component)
    {
        GameObject go = SceneLocator.Find(target);
        SceneEditing.RemoveComponent(SceneLocator.FindComponent(go, component));
        return Edited(go);
    }

    // ================================================================
    //  Batch and undo
    // ================================================================

    // Batch steps call the same code as the tools, without a trip through the dispatcher for each one.
    private static readonly Dictionary<string, string> s_batchTools = new(StringComparer.Ordinal)
    {
        ["runtime_object_create"] = nameof(CreateStep), ["runtime_object_modify"] = nameof(ModifyStep),
        ["runtime_object_transform"] = nameof(TransformStep), ["runtime_object_duplicate"] = nameof(DuplicateStep),
        ["runtime_object_delete"] = nameof(DeleteStep), ["runtime_component_add"] = nameof(ComponentAddStep),
        ["runtime_component_set"] = nameof(ComponentSetStep), ["runtime_component_remove"] = nameof(ComponentRemoveStep),
    };

    [McpServerTool(Name = "runtime_batch", UseStructuredContent = true)]
    [Description("Run several edits as one undo step. If a step fails, all of them are rolled back. Accepts the runtime_object_* and runtime_component_* edits. A step can refer to the object of an earlier one as \"$0\", \"$1\"...")]
    public static Task<SceneBatchResult> Batch(
        MainThreadDispatcher dispatcher,
        [Description("Steps in order: [{\"tool\": \"runtime_object_create\", \"args\": {\"name\": \"Lamp\"}}, {\"tool\": \"runtime_component_add\", \"args\": {\"target\": \"$0\", \"component\": \"PointLight\"}}]")] JsonElement steps,
        [Description("Name of the undo step.")] string description = "Batch edit")
        => OnMainThread(dispatcher, () =>
        {
            if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is 0 or > 500)
                throw new SceneToolException("'steps' expects an array with 1 to 500 steps.");
            var calls = new List<(string Tool, MethodInfo Method, object?[] Args)>();
            foreach (JsonElement step in steps.EnumerateArray()) calls.Add(BindStep(step, calls.Count));

            return SceneEditing.Edit(description, () =>
            {
                var results = new List<SceneStepResult>(calls.Count);
                SceneLocator.BatchResults = [];
                try
                {
                    foreach (var (tool, method, args) in calls)
                    {
                        SceneObjectResult result;
                        try { result = (SceneObjectResult)method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, args, null)!; }
                        catch (Exception ex) { throw new SceneToolException($"Step {results.Count} ({tool}): {ex.Message}"); }
                        // Record the step before the next one changes the same object.
                        Undo.IncrementGroup();
                        SceneLocator.BatchResults.Add(Guid.Parse(result.Id!));
                        results.Add(new SceneStepResult(tool, result.Id!, result.Path!));
                    }
                }
                finally { SceneLocator.BatchResults = null; }
                return new SceneBatchResult { Undoable = !Application.IsPlaying, Steps = results };
            });
        });

    private static (string Tool, MethodInfo Method, object?[] Args) BindStep(JsonElement step, int number)
    {
        string? tool = step.ValueKind == JsonValueKind.Object && step.TryGetProperty("tool", out JsonElement name) ? name.ToString() : null;
        if (tool == null || !s_batchTools.TryGetValue(tool, out string? methodName))
            throw new SceneToolException($"Step {number}: 'tool' must be one of {string.Join(", ", s_batchTools.Keys)}.");

        MethodInfo method = typeof(EditorRuntimeTools).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)!;
        ParameterInfo[] parameters = method.GetParameters();
        var given = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (step.TryGetProperty("args", out JsonElement args) && args.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in args.EnumerateObject()) given[property.Name] = property.Value;
        if (given.Keys.FirstOrDefault(key => !parameters.Any(p => p.Name == key)) is { } unknown)
            throw new SceneToolException($"Step {number} ({tool}): unknown argument '{unknown}'. Available: {string.Join(", ", parameters.Select(p => p.Name))}.");

        var values = new object?[parameters.Length];
        for (int i = 0; i < values.Length; i++)
        {
            ParameterInfo parameter = parameters[i];
            if (!given.TryGetValue(parameter.Name!, out JsonElement value))
                values[i] = parameter.HasDefaultValue ? parameter.DefaultValue
                    : throw new SceneToolException($"Step {number} ({tool}): missing argument '{parameter.Name}'.");
            else
                try { values[i] = value.Deserialize(parameter.ParameterType); }
                catch (JsonException) { throw new SceneToolException($"Step {number} ({tool}): invalid value for '{parameter.Name}'."); }
        }
        return (tool, method, values);
    }

    [McpServerTool(Name = "runtime_undo", UseStructuredContent = true)]
    [Description("Undo or redo edits, the user's as well as those made by tools, or list the history.")]
    public static Task<UndoResult> UndoOp(
        MainThreadDispatcher dispatcher,
        [Description("undo | redo | history")] string action = "undo",
        [Description("Number of steps for undo and redo.")] int steps = 1)
        => OnMainThread(dispatcher, () =>
        {
            if (action is not ("undo" or "redo" or "history")) throw new SceneToolException($"Unknown action '{action}'. Use undo, redo or history.");
            if (action != "history" && Application.IsPlaying) throw new SceneToolException("Undo is not available in Play Mode.");
            if (action != "history" && Undo.IsContinuous) throw new SceneToolException("The user is dragging an object in the Scene view. Try again when the drag ends.");

            // Pending edits of this frame belong to the history too.
            if (action != "history") Undo.IncrementGroup();
            var done = new List<string>();
            while (action != "history" && done.Count < steps && (action == "undo" ? Undo.CanUndo : Undo.CanRedo))
            {
                done.Add(Undo.GetHistory(redo: action == "redo", 1)[0]);
                if (action == "undo") Undo.PerformUndo(); else Undo.PerformRedo();
            }
            Scene.Current?.InvalidateStaticBatches();
            return new UndoResult { Done = done, Undo = Undo.GetHistory(redo: false, 20), Redo = Undo.GetHistory(redo: true, 20) };
        });

    // ================================================================
    //  Scene file and view
    // ================================================================

    [McpServerTool(Name = "runtime_scene_file", UseStructuredContent = true)]
    [Description("Save the open scene or switch scenes. open and new refuse to drop unsaved changes unless discard is true. While a prefab is being edited, save writes that prefab.")]
    public static Task<SceneFileResult> SceneFile(
        MainThreadDispatcher dispatcher,
        [Description("info | list_scenes | save | save_all | save_as | open | open_additive | open_unloaded | unload | remove | set_active | move_object | new | new_additive")] string action = "info",
        [Description("Scene path below Assets (for open/open_additive/open_unloaded/save_as) or target scene name/path (for unload/remove/set_active/move_object).")] string? path = null,
        [Description("Drop unsaved changes when switching scenes.")] bool discard = false,
        [Description("Allow save_as to replace another existing scene.")] bool overwrite = false,
        [Description("Object to move when action=move_object. " + TargetHelp)] string? target = null)
        => OnMainThread(dispatcher, () =>
        {
            if (action is not ("info" or "list_scenes"))
            {
                Project project = Project.Current ?? throw new SceneToolException("No project is open.");
                if (Application.IsPlaying) throw new SceneToolException("Exit Play Mode first.");
                if (Undo.IsContinuous) throw new SceneToolException("The user is dragging an object in the Scene view. Try again when the drag ends.");
                if (action is "open" or "open_additive" or "open_unloaded" or "new" or "new_additive" or "save_as" && PrefabEditingMode.IsEditing)
                    throw new SceneToolException($"The prefab '{PrefabEditingMode.EditingPrefabPath}' is being edited. Leave prefab editing first.");
                Undo.CommitNumericEdits();
                Undo.IncrementGroup();
                if (action is "open" or "new" && EditorSceneManager.IsDirty && !discard)
                    throw new SceneToolException($"'{SceneLocator.RequireScene().Name}' has unsaved changes. Save it first or pass discard.");
                RunSceneFileAction(project, action, path, overwrite, target);
            }
            return CurrentFile();
        });

    private static SceneFileResult CurrentFile()
    {
        var openSlots = EditorSceneManager.OpenScenes;
        var list = new List<OpenSceneInfo>(openSlots.Count);
        for (int i = 0; i < openSlots.Count; i++)
        {
            EditorSceneSlot s = openSlots[i];
            list.Add(new OpenSceneInfo(s.DisplayName, s.Path, s.IsLoaded, s.IsActive, s.IsDirty));
        }
        return new SceneFileResult
        {
            Scene = Scene.Current?.Name, Path = EditorSceneManager.CurrentScenePath, IsDirty = EditorSceneManager.IsDirty,
            IsPlaying = Application.IsPlaying, EditingPrefab = PrefabEditingMode.EditingPrefabPath,
            OpenScenes = list,
        };
    }

    /// <summary>Manage an isolated prefab session using the same object and component tools as a scene.</summary>
    [McpServerTool(Name = "runtime_prefab_file", UseStructuredContent = true)]
    [Description("Create a new prefab from a scene object (links the object and dirties the scene), or open an existing prefab for isolated editing. Save the scene before opening. Save the prefab before closing.")]
    public static Task<SceneFileResult> PrefabFile(
        MainThreadDispatcher dispatcher,
        [Description("info | create | open | save | close")] string action = "info",
        [Description("Path below Assets for create or open, e.g. Prefabs/Enemy.prefab.")] string? path = null,
        [Description("Source object for create. " + TargetHelp)] string? target = null,
        [Description("Allow close to drop unsaved prefab edits.")] bool discard = false)
        => OnMainThread(dispatcher, () =>
        {
            if (action == "info") return CurrentFile();
            var project = Project.Current ?? throw new SceneToolException("No project is open.");
            var assets = EditorAssetBackend.Instance ?? throw new SceneToolException("The asset database is not ready.");
            if (Application.IsPlaying || Undo.IsContinuous) throw new SceneToolException("Finish Play Mode or the active drag first.");
            Undo.CommitNumericEdits();
            Undo.IncrementGroup();
            if (action is "save" or "close")
            {
                if (!PrefabEditingMode.IsEditing) throw new SceneToolException("No prefab is open.");
                if (action == "save") RunSceneFileAction(project, "save", null, false);
                else
                {
                    if (EditorSceneManager.IsDirty && !discard)
                        throw new SceneToolException("Save the prefab first or pass discard.");
                    Guid id = PrefabEditingMode.EditingPrefabGuid;
                    PrefabEditingMode.Exit();
                    Selection.Clear();
                    EditorSceneManager.IsDirty = false;
                    PrefabUtility.RefreshAllInstances(id);
                }
                return CurrentFile();
            }
            if (PrefabEditingMode.IsEditing) throw new SceneToolException("Close the open prefab first.");
            string file = AssetFilePath(project, path, ".prefab");
            if (action == "create")
            {
                if (File.Exists(Path.Combine(project.AssetsPath, file))) throw new SceneToolException($"'{file}' already exists.");
                GameObject source = SceneLocator.Find(target);
                if (source.IsPrefabInstance) throw new SceneToolException("The source is already a prefab instance.");
                if (!PrefabUtility.CreatePrefab(source, file)) throw new SceneToolException($"Could not create '{file}'.");
                if (assets.ImportFile(file) == Guid.Empty) throw new SceneToolException($"Created '{file}' but import failed.");
            }
            else if (action == "open")
            {
                if (EditorSceneManager.IsDirty) throw new SceneToolException("Save the scene before opening a prefab.");
                Guid id = assets.PathToGuid(file);
                if (id == Guid.Empty) throw new SceneToolException($"Prefab '{file}' not found. Try runtime_refresh.");
                PrefabEditingMode.Enter(id);
                if (!PrefabEditingMode.IsEditing) throw new SceneToolException($"Could not open '{file}'.");
                Selection.Clear();
            }
            else throw new SceneToolException("Use info, create, open, save or close.");
            return CurrentFile();
        });

    private static void RunSceneFileAction(Project project, string action, string? path, bool overwrite, string? target = null)
    {
        bool done;
        switch (action)
        {
            case "new":
                EditorSceneManager.NewScene();
                return;
            case "new_additive":
                done = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Additive) != null;
                break;
            case "save" when PrefabEditingMode.IsEditing:
                if (Application.IsHeadless) AssetFilePath(project, PrefabEditingMode.EditingPrefabPath, ".prefab");
                int roots = 0;
                foreach (var root in SceneLocator.RequireScene().RootObjects)
                    if (!root.HideFlags.HasFlag(HideFlags.HideAndDontSave)) roots++;
                if (roots != 1) throw new SceneToolException("A prefab requires exactly one root. Parent new objects under it.");
                done = PrefabEditingMode.Save();
                if (done) EditorSceneManager.IsDirty = false;
                break;
            case "save":
                if (EditorSceneManager.CurrentScenePath == null) throw new SceneToolException("The scene has no file yet. Use save_as with a path.");
                if (Application.IsHeadless) AssetFilePath(project, EditorSceneManager.CurrentScenePath, ".scene");
                done = EditorSceneManager.Save();
                break;
            case "save_all":
                done = EditorSceneManager.SaveOpenScenes();
                break;
            case "save_as":
                string saveTarget = AssetFilePath(project, path, ".scene");
                if (!overwrite && saveTarget != EditorSceneManager.CurrentScenePath && File.Exists(Path.Combine(project.AssetsPath, saveTarget)))
                    throw new SceneToolException($"'{saveTarget}' already exists. Pass overwrite to replace it.");
                done = EditorSceneManager.SaveAs(saveTarget);
                break;
            case "open":
                string source = AssetFilePath(project, path, ".scene");
                if (!File.Exists(Path.Combine(project.AssetsPath, source))) throw new SceneToolException($"Scene '{source}' does not exist.");
                done = EditorSceneManager.OpenScene(source);
                break;
            case "open_additive":
                string addSrc = AssetFilePath(project, path, ".scene");
                if (!File.Exists(Path.Combine(project.AssetsPath, addSrc))) throw new SceneToolException($"Scene '{addSrc}' does not exist.");
                done = EditorSceneManager.OpenScene(addSrc, OpenSceneMode.Additive) != null;
                break;
            case "open_unloaded":
                string unloadSrc = AssetFilePath(project, path, ".scene");
                if (!File.Exists(Path.Combine(project.AssetsPath, unloadSrc))) throw new SceneToolException($"Scene '{unloadSrc}' does not exist.");
                EditorSceneManager.OpenScene(unloadSrc, OpenSceneMode.AdditiveWithoutLoading);
                done = true;
                break;
            case "unload":
                Scene unloadTarget = SceneLocator.RequireScene(path);
                done = EditorSceneManager.CloseScene(unloadTarget, removeScene: false);
                break;
            case "remove":
                if (SceneLocator.ResolveOpenScene(path) is { } loadedRemove)
                    done = EditorSceneManager.CloseScene(loadedRemove, removeScene: true);
                else if (EditorSceneManager.FindSlotByPath(path) is { IsLoaded: false } stubSlot)
                    done = EditorSceneManager.RemoveUnloadedScene(stubSlot);
                else
                    throw new SceneToolException($"No open scene matches '{path}'.");
                break;
            case "set_active":
                Scene activeTarget = SceneLocator.RequireScene(path);
                done = EditorSceneManager.SetActiveScene(activeTarget);
                break;
            case "move_object":
                GameObject goToMove = SceneLocator.Find(target);
                Scene destScene = SceneLocator.RequireScene(path);
                done = EditorSceneManager.MoveGameObjectToScene(goToMove, destScene);
                break;
            default:
                throw new SceneToolException($"Unknown action '{action}'.");
        }
        if (!done) throw new SceneToolException($"'{action}' failed. See runtime_logs.");
    }

    private static string AssetFilePath(Project project, string? path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new SceneToolException($"Pass a {extension} path below Assets.");
        path = path.Replace('\\', '/');
        if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) path = path["Assets/".Length..];
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) path += extension;
        if (!PackagePathSafety.TryResolveSafeChildPath(project.AssetsPath, path, out string full, out string? error)
            || !PackagePathSafety.TryResolveSafeChildPath(project.AssetsPath, path + ".meta", out _, out error))
            throw new SceneToolException(error ?? $"Invalid asset path '{path}'.");
        string relative = Path.GetRelativePath(project.AssetsPath, full).Replace('\\', '/');
        if (relative.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            throw new SceneToolException("Pass a path below Assets, outside Packages.");
        return relative;
    }

    [McpServerTool(Name = "runtime_scene_view", UseStructuredContent = true)]
    [Description("Read or move the Scene view camera. frame selects an object and brings it into view. For an image use runtime_panel_screenshot with panelType XEngine.Editor.GUI.Panels.SceneViewPanel.")]
    public static Task<SceneViewResult> SceneView(
        MainThreadDispatcher dispatcher,
        [Description("get | frame | set")] string action = "get",
        [Description("Object for frame. Omit to frame the current selection. " + TargetHelp)] string? target = null,
        [Description("Camera position for set." + VectorHelp)] JsonElement? position = null,
        [Description("For set: point to look at." + VectorHelp)] JsonElement? lookAt = null)
        => OnMainThread(dispatcher, () =>
        {
            SceneLocator.RequireScene();
            EditorCamera camera = SceneViewPanel.ActiveCamera
                ?? throw new SceneToolException("The Scene view has not been drawn yet. Bring its tab to the front or capture it with runtime_panel_screenshot first.");
            if (action == "frame")
            {
                if (!string.IsNullOrEmpty(target)) Selection.Select(SceneLocator.Find(target));
                else if (!Selection.GetSelected<GameObject>().Any()) throw new SceneToolException("Nothing is selected. Pass a target.");
                SceneViewPanel.FrameActiveSelection();
            }
            else if (action == "set")
            {
                VectorInput? place = VectorInput.Parse(position, "position", 3, 3), focus = VectorInput.Parse(lookAt, "lookAt", 3, 3);
                if (place == null && focus == null) throw new SceneToolException("Pass position or lookAt.");
                Float3 from = place?.Over(camera.Position) ?? camera.Position;
                if (focus == null) camera.SetPosition(from);
                else camera.MoveViewTo(from, focus.Over(camera.Pivot) - from);
                SceneViewPanel.InvalidateAll();
            }
            else if (action != "get") throw new SceneToolException($"Unknown action '{action}'. Use get, frame or set.");
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
            return new SceneViewResult { Position = Numbers(camera.Position), Yaw = camera.Yaw, Pitch = camera.Pitch, Pivot = Numbers(camera.Pivot), Is2D = camera.Is2DMode };
        });

    // ================================================================
    //  Helpers
    // ================================================================

    /// <summary>Failures travel in the result's error text, like every other runtime tool.</summary>
    private static Task<T> OnMainThread<T>(MainThreadDispatcher dispatcher, Func<T> read) where T : SceneToolResult, new()
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            try { return read(); }
            catch (SceneToolException ex) { return new T { Succeeded = false, Error = ex.Message }; }
            catch (Exception ex)
            {
                Debug.LogError($"Scene tool failed: {ex.Message}\n{ex.StackTrace}");
                return new T { Succeeded = false, Error = $"{ex.GetType().Name}: {ex.Message}" };
            }
        });

    private static Task<SceneObjectResult> EditScene(MainThreadDispatcher dispatcher, string description, Func<SceneObjectResult> edit)
        => OnMainThread(dispatcher, () => SceneEditing.Edit(description, edit) with { Undoable = !Application.IsPlaying });

    private static bool HasValue(JsonElement? json) => json is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) };

    private static bool IsRoot(string? parent) => string.IsNullOrWhiteSpace(parent) || parent.Trim() == "/";

    private static SceneObjectResult Edited(GameObject go, MonoBehaviour? component = null) => new()
    {
        Id = go.Identifier.ToString(), Path = SceneLocator.PathOf(go), Object = View(go, component, values: component != null, details: false),
    };

    private static float[] Numbers(Float3 v) => [v.X, v.Y, v.Z];
    private static float[] Numbers(Float2 v) => [v.X, v.Y];
    // Converting a quaternion back to degrees leaves noise such as 44.999996.
    private static float[] Degrees(Float3 v) => [MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3)];

    /// <param name="only">Return the values of this component only.</param>
    /// <param name="details">Include children, world transform and the last computed UI rect.</param>
    private static SceneObjectView View(GameObject go, MonoBehaviour? only, bool values, bool details)
    {
        Transform t = go.Transform;
        SceneRectView? rect = null;
        if (SceneEditing.IsCanvasElement(go) && go.RectTransform is { } r)
        {
            Rect computed = r.ComputedRect;
            rect = new SceneRectView(Numbers(r.AnchoredPosition3D), Numbers(SceneEditing.SizeOf(go)), Numbers(r.SizeDelta),
                Numbers(r.AnchorMin), Numbers(r.AnchorMax), Numbers(r.Pivot),
                details ? [computed.Min.X, computed.Min.Y, computed.Size.X, computed.Size.Y] : null);
        }
        return new SceneObjectView(go.Identifier.ToString(), go.Name, SceneLocator.PathOf(go), go.Enabled, go.EnabledInHierarchy,
            go.IsStatic, go.Tag, go.Layer, SceneEditing.OrderOf(go), go.IsPrefabInstance ? SceneAssets.Describe(go.PrefabAssetId) : null,
            new SceneTransformView(Numbers(t.LocalPosition), Degrees(t.LocalEulerAngles), Numbers(t.LocalScale),
                details ? Numbers(t.Position) : null, details ? Degrees(t.EulerAngles) : null, details ? Numbers(t.LossyScale) : null),
            rect,
            [.. go.GetComponents().Select(c => new SceneComponentView(c.GetType().Name, c.Identifier.ToString(), c.Enabled,
                values && (only == null || ReferenceEquals(only, c)) ? SceneValueConverter.FieldsToJson(c) : null))],
            details ? [.. go.Children.Select(child => new SceneChildView(child.Name, child.Identifier.ToString()))] : null);
    }

    // ================================================================
    //  Results
    // ================================================================

    public abstract record SceneToolResult
    {
        public bool Succeeded { get; init; } = true;
        public string? Error { get; init; }
    }

    public sealed record SceneQueryResult : SceneToolResult
    {
        public string? Scene { get; init; }
        public string? ScenePath { get; init; }
        public bool IsDirty { get; init; }
        public int Total { get; init; }
        public bool Truncated { get; init; }
        public IReadOnlyList<SceneNode> Objects { get; init; } = [];
    }
    public sealed record SceneNode(string Path, string Id, bool Active, int ChildCount, IReadOnlyList<string> Components);

    public sealed record SceneObjectResult : SceneToolResult
    {
        /// <summary>False in Play Mode, where changes are lost when it ends.</summary>
        public bool? Undoable { get; init; }
        public string? Id { get; init; }
        public string? Path { get; init; }
        public SceneObjectView? Object { get; init; }
    }
    public sealed record SceneObjectView(string Id, string Name, string Path, bool Enabled, bool ActiveInHierarchy, bool IsStatic,
        string Tag, string Layer, int Index, string? Prefab, SceneTransformView Transform, SceneRectView? Rect,
        IReadOnlyList<SceneComponentView> Components, IReadOnlyList<SceneChildView>? Children);
    public sealed record SceneTransformView(float[] Position, float[] Rotation, float[] Scale,
        float[]? WorldPosition, float[]? WorldRotation, float[]? WorldScale);
    /// <summary><c>LastLayout</c> is x, y, width and height in canvas pixels from the last layout pass.</summary>
    public sealed record SceneRectView(float[] Position, float[] Size, float[] SizeDelta, float[] AnchorMin, float[] AnchorMax,
        float[] Pivot, float[]? LastLayout);
    public sealed record SceneComponentView(string Type, string Id, bool Enabled, JsonObject? Values);
    public sealed record SceneChildView(string Name, string Id);

    public sealed record ComponentTypesResult : SceneToolResult { public IReadOnlyList<ComponentType> Types { get; init; } = []; }
    public sealed record ComponentType(string Name, string FullName, string? Menu);

    public sealed record SceneBatchResult : SceneToolResult
    {
        public bool? Undoable { get; init; }
        public IReadOnlyList<SceneStepResult> Steps { get; init; } = [];
    }
    public sealed record SceneStepResult(string Tool, string Id, string Path);

    public sealed record UndoResult : SceneToolResult
    {
        public IReadOnlyList<string> Done { get; init; } = [];
        public IReadOnlyList<string> Undo { get; init; } = [];
        public IReadOnlyList<string> Redo { get; init; } = [];
    }

    public sealed record OpenSceneInfo(string Name, string? Path, bool IsLoaded, bool IsActive, bool IsDirty);

    public sealed record SceneFileResult : SceneToolResult
    {
        public string? Scene { get; init; }
        public string? Path { get; init; }
        public bool IsDirty { get; init; }
        public bool IsPlaying { get; init; }
        public string? EditingPrefab { get; init; }
        public IReadOnlyList<OpenSceneInfo> OpenScenes { get; init; } = [];
    }

    public sealed record SceneViewResult : SceneToolResult
    {
        public float[]? Position { get; init; }
        public float Yaw { get; init; }
        public float Pitch { get; init; }
        public float[]? Pivot { get; init; }
        public bool Is2D { get; init; }
    }
}
