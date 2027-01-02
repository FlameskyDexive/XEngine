using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Prefabs;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>One level in the multi-level Prefab Stage navigation stack.</summary>
public sealed class PrefabStageFrame
{
    public Guid PrefabGuid { get; internal set; }
    public string? PrefabPath { get; internal set; }
    public string DisplayName { get; internal set; } = "";
    public bool IsVariant { get; internal set; }
    public Guid BasePrefabAssetId { get; internal set; }
    internal EchoObject? SuspendedSceneState;
    internal Undo.UndoStackSnapshot? SuspendedUndoStack;
    internal GameObject? EditingRoot;
}

/// <summary>
/// Isolated multi-level Prefab Stage editing mode. Supports nested prefab drill-down
/// (<c>Scene &gt; OuterPrefab &gt; InnerPrefab</c>), Prefab Variant editing (preserving sparse
/// variant deltas and linking to Base Prefabs), preserved nested prefab boundaries (Bug 2 fix),
/// and optional debounced <see cref="AutoSave"/>.
/// </summary>
public static class PrefabEditingMode
{
    private static readonly List<PrefabStageFrame> s_stageStack = [];

    public static bool IsEditing => s_stageStack.Count > 0;
    public static int StageDepth => s_stageStack.Count;
    public static IReadOnlyList<PrefabStageFrame> StageStack => s_stageStack;
    public static PrefabStageFrame? CurrentStage => s_stageStack.Count > 0 ? s_stageStack[^1] : null;

    public static Guid EditingPrefabGuid => CurrentStage?.PrefabGuid ?? Guid.Empty;
    public static string? EditingPrefabPath => CurrentStage?.PrefabPath;
    public static bool IsEditingVariant => CurrentStage?.IsVariant == true;
    public static Guid EditingBasePrefabGuid => CurrentStage?.BasePrefabAssetId ?? Guid.Empty;
    public static string? OriginalSceneName { get; private set; }

    public static bool AutoSave
    {
        get => EditorSettings.Instance.PrefabStageAutoSave;
        set
        {
            if (EditorSettings.Instance.PrefabStageAutoSave == value) return;
            EditorSettings.Instance.PrefabStageAutoSave = value;
            EditorSettings.Instance.Save();
            if (value && IsEditing && EditorSceneManager.IsDirty)
                Save();
        }
    }

    private static EditorSceneManager.MultiSceneMemorySnapshot? _savedSceneSnapshot;
    private static Undo.UndoStackSnapshot? _savedSceneUndoStack;
    private static float _autoSaveTimer;
    private const float AutoSaveDebounceSeconds = 0.4f;

    // Tracked for the active stage so Save() serializes the prefab root specifically,
    // skipping editor-only camera/light aids.
    private static GameObject? _editingRoot => CurrentStage?.EditingRoot;

    [OnAssemblyUnload]
    internal static void ClearForReload()
    {
        for (int i = 0; i < s_stageStack.Count; i++)
        {
            s_stageStack[i].EditingRoot = null;
            s_stageStack[i].SuspendedUndoStack = null;
        }
        s_stageStack.Clear();
        _savedSceneSnapshot = null;
        _savedSceneUndoStack = null;
        OriginalSceneName = null;
        _autoSaveTimer = 0f;
    }

    /// <summary>Called each editor frame to perform debounced Auto Save when enabled.</summary>
    internal static void TickAutoSave(float deltaTime)
    {
        if (!IsEditing || !AutoSave || Application.IsPlaying)
        {
            _autoSaveTimer = 0f;
            return;
        }

        if (!EditorSceneManager.IsDirty)
        {
            _autoSaveTimer = 0f;
            return;
        }

        _autoSaveTimer += Math.Max(deltaTime, 0f);
        if (_autoSaveTimer >= AutoSaveDebounceSeconds)
        {
            _autoSaveTimer = 0f;
            Save();
        }
    }

    /// <summary>
    /// Enter prefab editing mode for <paramref name="prefabGuid"/>.
    /// If already inside a Prefab Stage, pushes a new nested stage level onto the stack
    /// (or navigates back if <paramref name="prefabGuid"/> is already on the stack).
    /// </summary>
    public static void Enter(Guid prefabGuid)
    {
        if (prefabGuid == Guid.Empty) return;

        if (AssetDatabase.Get(prefabGuid) is not PrefabAsset prefab)
        {
            Debug.LogWarning("[Prefab] Cannot edit prefab: asset not found.");
            return;
        }

        if (prefab.IsReadOnly)
        {
            Toasts.Show("Read-Only Model Prefab",
                "Model prefabs cannot be edited directly. Create a Prefab Variant instead.",
                ToastType.Warning, 4f);
            Debug.LogWarning($"[Prefab] Cannot open read-only Model prefab '{prefab.Name}' in Prefab Stage.");
            return;
        }

        // If already editing this exact prefab, no-op.
        if (IsEditing && EditingPrefabGuid == prefabGuid)
            return;

        // If target is already an ancestor frame on the stage stack, pop back to it.
        for (int i = 0; i < s_stageStack.Count; i++)
        {
            if (s_stageStack[i].PrefabGuid == prefabGuid)
            {
                PopToDepth(i + 1);
                return;
            }
        }

        if (IsEditing)
        {
            if (AutoSave && EditorSceneManager.IsDirty)
            {
                Save();
                PushStageInternal(prefabGuid, prefab);
                return;
            }

            if (EditorSceneManager.IsDirty)
            {
                string name = CurrentStage?.DisplayName ?? "prefab";
                Origami.Confirm(
                    Loc.Get("dialog.unsaved_prefab"),
                    Loc.Get("dialog.unsaved_prefab_body", new { name }),
                    onYes: () => { Save(); PushStageInternal(prefabGuid, prefab); },
                    onNo: () => { EditorSceneManager.IsDirty = false; PushStageInternal(prefabGuid, prefab); });
                return;
            }

            PushStageInternal(prefabGuid, prefab);
            return;
        }

        // First stage level: capture original single- or multi-scene layout (including unloaded stubs & dirty flags).
        var currentScene = Scene.Current;
        if (currentScene != null)
        {
            OriginalSceneName = currentScene.Name;
            _savedSceneSnapshot = EditorSceneManager.CaptureMemorySnapshot();
        }

        PushStageInternal(prefabGuid, prefab);
    }

    private static void PushStageInternal(Guid prefabGuid, PrefabAsset prefab)
    {
        // Suspend current stage's scene if we are pushing a nested/base stage on top.
        if (s_stageStack.Count > 0 && Scene.Current != null)
        {
            PrefabStageFrame parentFrame = s_stageStack[^1];
            parentFrame.SuspendedSceneState = Serializer.Serialize(Scene.Current);
            parentFrame.EditingRoot = null;
        }

        var db = EditorAssetBackend.Instance;
        var entry = db?.GetEntry(prefabGuid);
        string? prefabPath = entry?.Path;
        string displayName = !string.IsNullOrEmpty(prefabPath)
            ? Path.GetFileNameWithoutExtension(prefabPath)
            : (string.IsNullOrWhiteSpace(prefab.Name) ? "Prefab" : prefab.Name);

        if (prefab.GameObjectData == null)
        {
            Debug.LogWarning("[Prefab] Failed to enter stage: prefab has no serialized GameObjectData.");
            return;
        }

        // Deserialize preserving stable source identifiers (Bug 2 fix: never call ClearPrefabDataRecursive(),
        // which destroyed nested prefab links inside the edited prefab!).
        GameObject? go = GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData);
        if (go == null)
        {
            Debug.LogWarning("[Prefab] Failed to deserialize prefab for editing.");
            return;
        }

        StripOnlyEditingBoundary(go, prefabGuid);

        var editScene = new Scene { Name = $"Editing: {displayName}" };
        editScene.Add(go);
        AddStageViewingAids(editScene);

        var frame = new PrefabStageFrame
        {
            PrefabGuid = prefabGuid,
            PrefabPath = prefabPath,
            DisplayName = displayName,
            IsVariant = prefab.IsVariant,
            BasePrefabAssetId = prefab.BasePrefabAssetId,
            EditingRoot = go,
        };
        s_stageStack.Add(frame);

        Scene.Load(editScene);
        if (s_stageStack.Count == 1)
            _savedSceneUndoStack = Undo.CaptureAndClearStack();
        else
            s_stageStack[^2].SuspendedUndoStack = Undo.CaptureAndClearStack();
        EditorSceneManager.CurrentScenePath = null;
        EditorSceneManager.IsDirty = false;
        _autoSaveTimer = 0f;

        Debug.Log($"[Prefab] Entered editing stage ({s_stageStack.Count}): {displayName}" +
                  (frame.IsVariant ? " [Variant]" : ""));
    }

    /// <summary>
    /// Clears prefab instance tracking ONLY on nodes belonging to <paramref name="editingPrefabGuid"/>
    /// (the edited root's own boundary), leaving any nested prefab children with a different
    /// <see cref="GameObject.PrefabAssetId"/> completely intact (Bug 2 fix).
    /// </summary>
    internal static void StripOnlyEditingBoundary(GameObject go, Guid editingPrefabGuid)
    {
        if (go.IsPrefabInstance && go.PrefabAssetId != editingPrefabGuid)
            return; // Nested prefab boundary — preserve its link & overrides!

        go.ClearPrefabData();
        for (int i = 0; i < go.Children.Count; i++)
            StripOnlyEditingBoundary(go.Children[i], editingPrefabGuid);
    }

    private static void AddStageViewingAids(Scene editScene)
    {
        var camGo = new GameObject("PrefabEdit Camera");
        camGo.Tag = "Main Camera";
        camGo.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;
        camGo.Transform.Position = new Float3(0, 2, -5);
        camGo.Transform.LocalEulerAngles = new Float3(15, 0, 0);
        var cam = camGo.AddComponent<Camera>();
        cam.Depth = -1;
        cam.HDR = true;
        editScene.Add(camGo);

        var lightGo = new GameObject("PrefabEdit Light");
        lightGo.HideFlags = HideFlags.HideAndDontSave | HideFlags.NoGizmos;
        lightGo.Transform.LocalEulerAngles = new Float3(-45, 45, 0);
        var light = lightGo.AddComponent<DirectionalLight>();
        light.Intensity = 1f;
        editScene.Add(lightGo);
    }

    /// <summary>
    /// Save the active prefab stage. Regular prefabs write their full GO tree (preserving nested
    /// prefabs); Prefab Variants compute and persist their sparse Variant delta against their Base.
    /// </summary>
    public static bool Save()
    {
        PrefabStageFrame? frame = CurrentStage;
        if (frame == null) return false;

        var scene = Scene.Current;
        if (scene == null) return false;

        GameObject? root = frame.EditingRoot;
        if (root == null || root.Scene != scene)
            root = scene.RootObjects.FirstOrDefault(go => !go.HideFlags.HasFlag(HideFlags.HideAndDontSave));
        if (root == null) return false;

        bool saved = PrefabUtility.SavePrefabContentsInternal(
            frame.PrefabGuid, root, frame.IsVariant, frame.BasePrefabAssetId);
        if (saved)
        {
            EditorSceneManager.IsDirty = false;
            _autoSaveTimer = 0f;
            Debug.Log($"[Prefab] Saved prefab: {frame.PrefabPath}");
        }
        return saved;
    }

    /// <summary>
    /// Save the active stage and pop one level back (returning to the parent stage if nested,
    /// or restoring the original scene if at the top stage).
    /// </summary>
    public static void SaveAndExit()
    {
        if (!IsEditing) return;

        Save();
        Guid savedGuid = EditingPrefabGuid;
        PopStageInternal(refreshGuid: savedGuid);
        Debug.Log("[Prefab] Saved and exited editing stage.");
    }

    /// <summary>
    /// Pop one level back in the stage stack without saving (or return to the original scene
    /// when at stage depth 1).
    /// </summary>
    public static void Exit()
    {
        if (!IsEditing) return;
        PopStageInternal(refreshGuid: Guid.Empty);
        Debug.Log("[Prefab] Exited editing stage.");
    }

    /// <summary>Navigate back to a specific 1-based stage depth (0 exits all stages back to the original scene).</summary>
    public static void PopToDepth(int targetDepth)
    {
        if (!IsEditing) return;
        targetDepth = Math.Clamp(targetDepth, 0, s_stageStack.Count);
        if (targetDepth == s_stageStack.Count) return;

        if (AutoSave && EditorSceneManager.IsDirty)
            Save();

        Guid lastSavedGuid = EditingPrefabGuid;
        while (s_stageStack.Count > targetDepth + 1)
            s_stageStack.RemoveAt(s_stageStack.Count - 1);

        PopStageInternal(refreshGuid: lastSavedGuid);
    }

    /// <summary>Exits all nested prefab stages and restores the original scene.</summary>
    public static void ExitAll() => PopToDepth(0);

    private static void PopStageInternal(Guid refreshGuid)
    {
        if (s_stageStack.Count == 0) return;

        s_stageStack.RemoveAt(s_stageStack.Count - 1);
        _autoSaveTimer = 0f;

        if (s_stageStack.Count > 0)
        {
            // Restore parent stage frame.
            PrefabStageFrame parentFrame = s_stageStack[^1];
            Scene? restoredStage = parentFrame.SuspendedSceneState != null
                ? Serializer.Deserialize<Scene>(parentFrame.SuspendedSceneState)
                : null;
            parentFrame.SuspendedSceneState = null;

            if (restoredStage != null)
            {
                Scene.Load(restoredStage);
                parentFrame.EditingRoot = restoredStage.RootObjects
                    .FirstOrDefault(go => !go.HideFlags.HasFlag(HideFlags.HideAndDontSave));
                Undo.RestoreStack(parentFrame.SuspendedUndoStack);
                parentFrame.SuspendedUndoStack = null;
                EditorSceneManager.CurrentScenePath = null;
                EditorSceneManager.IsDirty = false;

                if (refreshGuid != Guid.Empty)
                    PrefabUtility.RefreshAllInstances(refreshGuid);
                return;
            }
        }

        // Stack empty -> restore original scene.
        RestoreScene();
        if (refreshGuid != Guid.Empty)
            PrefabUtility.RefreshAllInstances(refreshGuid);
        Cleanup();
    }

    private static void RestoreScene()
    {
        if (_savedSceneSnapshot != null && EditorSceneManager.RestoreMemorySnapshot(_savedSceneSnapshot))
        {
            Undo.RestoreStack(_savedSceneUndoStack);
            _savedSceneUndoStack = null;
        }
        else
        {
            Debug.LogWarning("[Prefab] Failed to restore scene layout. Creating default.");
            SceneViewPanel.CreateAndLoadDefaultScene();
        }
    }

    private static void Cleanup()
    {
        s_stageStack.Clear();
        OriginalSceneName = null;
        _savedSceneSnapshot = null;
        _savedSceneUndoStack = null;
        _autoSaveTimer = 0f;
    }
}
