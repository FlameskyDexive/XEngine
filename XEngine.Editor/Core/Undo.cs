using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

using XEngine.Data.Provenance;
using XEngine.Echo;
using XEngine.Editor.GUI.SceneView;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>
/// Central undo/redo system for the editor.
/// Supports property changes (via Echo serialization & delta compaction), structural changes
/// (create/delete GO/Component, reparenting), asset-GUID edits, integer transaction groups,
/// save-point dirty tracking, and generic action-based undo.
/// </summary>
public static partial class Undo
{
    // ================================================================
    //  Data Structures
    // ================================================================

    private abstract class UndoRecord
    {
        public virtual bool AffectsScene => true;
        public virtual long EstimatedBytes => 128;
        public virtual Scene? GetAffectedScene() => null;
        public virtual bool TargetsObject(object identifier) => false;
        public virtual bool TargetsSceneOnly(Scene scene) => false;
        public virtual void Compact() { }
        public abstract void PerformUndo();
        public abstract void PerformRedo();
    }

    /// <summary>
    /// Records a property change on a serializable object (MonoBehaviour, GameObject, standalone
    /// EngineObject asset, or plain object). Tracks targets by Identifier/AssetID so records survive
    /// destroy/recreate and asset reload cycles. Compacts full snapshots into Echo deltas once the
    /// step is no longer eligible for coalescing.
    /// </summary>
    private class PropertyRecord : UndoRecord
    {
        public Type TargetType;
        public EchoObject? BeforeState;
        public EchoObject? AfterState;
        public EchoObject? UndoDelta;
        public EchoObject? RedoDelta;
        public bool ForceCompleteSnapshot;

        // Identifier-based tracking for MonoBehaviour / GameObject / standalone Asset targets
        public Guid ComponentIdentifier;
        public Guid GameObjectIdentifier;
        public Guid AssetGuid;
        // Fallback for plain objects or fast live cache for assets
        public WeakReference<object>? FallbackRef;
        private readonly WeakReference<Scene>? _ownerScene;
        private readonly bool _affectsScene;
        private long _estimatedBytes;

        public override bool AffectsScene => _affectsScene;
        public override long EstimatedBytes => _estimatedBytes;

        public PropertyRecord(object target, EchoObject before, EchoObject after, bool forceCompleteSnapshot = false)
        {
            TargetType = target.GetType();
            BeforeState = before;
            AfterState = after;
            ForceCompleteSnapshot = forceCompleteSnapshot;

            if (target is MonoBehaviour mb)
            {
                ComponentIdentifier = mb.Identifier;
                _affectsScene = true;
                if (mb.Scene != null) _ownerScene = new WeakReference<Scene>(mb.Scene);
            }
            else if (target is GameObject go)
            {
                GameObjectIdentifier = go.Identifier;
                _affectsScene = true;
                if (go.Scene != null) _ownerScene = new WeakReference<Scene>(go.Scene);
            }
            else if (target is Scene directScene)
            {
                _affectsScene = true;
                _ownerScene = new WeakReference<Scene>(directScene);
                FallbackRef = new WeakReference<object>(directScene);
            }
            else if (target is EngineObject eo && eo.AssetID != Guid.Empty)
            {
                AssetGuid = eo.AssetID;
                _affectsScene = false;
                FallbackRef = new WeakReference<object>(target);
            }
            else
            {
                _affectsScene = false;
                FallbackRef = new WeakReference<object>(target);
            }

            RecomputeBytes();
        }

        public void RecomputeBytes()
        {
            long bytes = 160;
            if (BeforeState != null) bytes += EstimateEchoBytes(BeforeState);
            if (AfterState != null) bytes += EstimateEchoBytes(AfterState);
            if (UndoDelta != null) bytes += EstimateEchoBytes(UndoDelta);
            if (RedoDelta != null) bytes += EstimateEchoBytes(RedoDelta);
            _estimatedBytes = bytes;
        }

        public override void Compact()
        {
            if (ForceCompleteSnapshot || BeforeState == null || AfterState == null) return;
            if (BeforeState.TagType != EchoType.Compound || AfterState.TagType != EchoType.Compound) return;
            try
            {
                EchoObject undoDelta = EchoObject.CreateDelta(AfterState, BeforeState);
                EchoObject redoDelta = EchoObject.CreateDelta(BeforeState, AfterState);
                long deltaBytes = EstimateEchoBytes(undoDelta) + EstimateEchoBytes(redoDelta);
                long fullBytes = EstimateEchoBytes(BeforeState) + EstimateEchoBytes(AfterState);
                if (deltaBytes < fullBytes)
                {
                    UndoDelta = undoDelta;
                    RedoDelta = redoDelta;
                    BeforeState = null;
                    AfterState = null;
                    RecomputeBytes();
                }
            }
            catch
            {
                // Keep full snapshots if delta computation fails for an exotic custom structure.
            }
        }

        public override Scene? GetAffectedScene()
        {
            if (!_affectsScene) return null;
            if (ComponentIdentifier != Guid.Empty && FindComponentByIdentifier(ComponentIdentifier) is { Scene: { IsDisposed: false } s1 })
                return s1;
            if (GameObjectIdentifier != Guid.Empty && FindGO(GameObjectIdentifier) is { Scene: { IsDisposed: false } s2 })
                return s2;
            if (_ownerScene != null && _ownerScene.TryGetTarget(out var scene) && !scene.IsDisposed)
                return scene;
            return null;
        }

        public override bool TargetsObject(object identifier)
        {
            if (identifier is MonoBehaviour mb)
                return ComponentIdentifier != Guid.Empty && ComponentIdentifier == mb.Identifier;
            if (identifier is GameObject go)
            {
                if (GameObjectIdentifier != Guid.Empty && GameObjectIdentifier == go.Identifier) return true;
                if (ComponentIdentifier != Guid.Empty && go.GetComponentByIdentifier(ComponentIdentifier) != null) return true;
                return false;
            }
            if (identifier is EngineObject eo && eo.AssetID != Guid.Empty && AssetGuid == eo.AssetID)
                return true;
            if (FallbackRef != null && FallbackRef.TryGetTarget(out var obj) && ReferenceEquals(obj, identifier))
                return true;
            return false;
        }

        public override bool TargetsSceneOnly(Scene scene)
        {
            if (!_affectsScene) return false;
            if (_ownerScene != null && _ownerScene.TryGetTarget(out var owned))
                return ReferenceEquals(owned, scene);
            return false;
        }

        public override void PerformUndo() => RestoreState(isRedo: false);
        public override void PerformRedo() => RestoreState(isRedo: true);

        public object? ResolveTarget()
        {
            if (ComponentIdentifier != Guid.Empty)
                return FindComponentByIdentifier(ComponentIdentifier);
            if (GameObjectIdentifier != Guid.Empty)
                return FindGO(GameObjectIdentifier);
            if (FallbackRef != null && FallbackRef.TryGetTarget(out var fallback))
            {
                if (fallback is EngineObject eo)
                {
                    if (!eo.IsDisposed) return fallback;
                }
                else
                {
                    return fallback;
                }
            }
            if (AssetGuid != Guid.Empty)
            {
                EngineObject? loaded = AssetDatabase.Get(AssetGuid);
                if (loaded != null && !loaded.IsDisposed)
                {
                    FallbackRef = new WeakReference<object>(loaded);
                    return loaded;
                }
            }
            return null;
        }

        private void RestoreState(bool isRedo)
        {
            var target = ResolveTarget();
            if (target == null) return;

            EchoObject? state = isRedo ? AfterState : BeforeState;
            if (state == null)
            {
                EchoObject? delta = isRedo ? RedoDelta : UndoDelta;
                if (delta == null) return;
                EchoObject current = SerializeForUndo(target);
                state = EchoObject.ApplyDelta(current, delta);
            }

            CopyFieldsFromEcho(target, TargetType, state);
            if (AssetGuid != Guid.Empty && target is EngineObject assetObj)
                NotifyAssetUndoRedo(AssetGuid, assetObj);
        }
    }

    /// <summary>
    /// Records an arbitrary undoable action with explicit undo/redo lambdas.
    /// Used for GO header fields, transform changes, structural operations, etc.
    /// </summary>
    private class ActionRecord : UndoRecord
    {
        public Action UndoAction;
        public Action RedoAction;
        private readonly bool _affectsScene;
        private readonly WeakReference<Scene>? _ownerScene;
        private readonly Guid _targetGuid;
        private readonly WeakReference<object>? _targetObject;
        private readonly long _estimatedBytes;

        public override bool AffectsScene => _affectsScene;
        public override long EstimatedBytes => _estimatedBytes;

        public ActionRecord(Action undo, Action redo, bool affectsScene = true, Scene? ownerScene = null,
            Guid targetGuid = default, object? targetObject = null, long estimatedBytes = 256)
        {
            UndoAction = undo;
            RedoAction = redo;
            _affectsScene = affectsScene;
            if (ownerScene != null) _ownerScene = new WeakReference<Scene>(ownerScene);
            _targetGuid = targetGuid;
            if (targetObject != null) _targetObject = new WeakReference<object>(targetObject);
            _estimatedBytes = estimatedBytes > 0 ? estimatedBytes : 256;
        }

        public override Scene? GetAffectedScene()
        {
            if (!_affectsScene) return null;
            if (_ownerScene != null && _ownerScene.TryGetTarget(out var scene) && !scene.IsDisposed)
                return scene;
            return null;
        }

        public override bool TargetsObject(object identifier)
        {
            if (_targetGuid != Guid.Empty)
            {
                if (identifier is GameObject go && go.Identifier == _targetGuid) return true;
                if (identifier is MonoBehaviour mb && mb.Identifier == _targetGuid) return true;
                if (identifier is EngineObject eo && eo.AssetID == _targetGuid) return true;
            }
            if (_targetObject != null && _targetObject.TryGetTarget(out var obj) && ReferenceEquals(obj, identifier))
                return true;
            return false;
        }

        public override bool TargetsSceneOnly(Scene scene)
        {
            if (!_affectsScene) return false;
            return _ownerScene != null && _ownerScene.TryGetTarget(out var owned) && ReferenceEquals(owned, scene);
        }

        public override void PerformUndo() => UndoAction();
        public override void PerformRedo() => RedoAction();
    }

    /// <summary>
    /// One user-visible undo step. May contain multiple records
    /// (e.g., editing multiple selected objects in one frame).
    /// </summary>
    private class UndoStep
    {
        public long StepId;
        public int Group;
        public string Description;
        public List<UndoRecord> Records;
        /// <summary>True if this step contains ONLY PropertyRecords and can be coalesced with the next.</summary>
        public bool IsCoalescable;
        /// <summary>When this step was created/last coalesced (milliseconds).</summary>
        public long Timestamp;
        public long EstimatedBytes;
        public bool AffectsScene;
        public List<WeakReference<Scene>>? AffectedScenes;

        public UndoStep(string description, List<UndoRecord> records, bool isCoalescable = false, int group = -1)
        {
            StepId = ++s_nextStepId;
            Group = group >= 0 ? group : s_currentGroup;
            Description = description;
            Records = records;
            IsCoalescable = isCoalescable;
            Timestamp = Environment.TickCount64;
            RefreshMetadata();
        }

        public void RefreshMetadata()
        {
            long bytes = 128;
            bool affectsScene = false;
            List<WeakReference<Scene>>? scenes = null;
            for (int i = 0; i < Records.Count; i++)
            {
                UndoRecord rec = Records[i];
                bytes += rec.EstimatedBytes;
                if (rec.AffectsScene)
                {
                    affectsScene = true;
                    Scene? s = rec.GetAffectedScene();
                    if (s != null && !s.IsDisposed)
                    {
                        scenes ??= new List<WeakReference<Scene>>(2);
                        bool dup = false;
                        for (int j = 0; j < scenes.Count; j++)
                        {
                            if (scenes[j].TryGetTarget(out var existing) && ReferenceEquals(existing, s))
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (!dup) scenes.Add(new WeakReference<Scene>(s));
                    }
                }
            }
            EstimatedBytes = bytes;
            AffectsScene = affectsScene;
            AffectedScenes = scenes;
        }

        public void Compact()
        {
            for (int i = 0; i < Records.Count; i++)
                Records[i].Compact();
            RefreshMetadata();
        }
    }

    // ================================================================
    //  State
    // ================================================================

    private static readonly List<UndoStep> _undoStack = new();
    private static readonly List<UndoStep> _redoStack = new();

    // Per-frame pending snapshots: target -> beforeState (captured at start of draw, before any mutations)
    private static readonly Dictionary<object, EchoObject> _pendingSnapshots = new();

    // Immediate action records accumulated this frame (RegisterAction calls)
    private static readonly List<(string description, UndoRecord record)> _pendingActions = new();

    // Pre-grouped action steps accumulated this frame (RegisterActionGroup calls). Each is ONE undo step
    // holding many records, so editing N selected objects collapses into a single user-visible step.
    private static readonly List<(UndoStep step, bool coalesce)> _pendingActionGroups = new();

    // Deferred created/destroy objects serialized at FlushFrame so components added after registration are captured
    private static readonly List<(GameObject go, string description, bool isCreate)> _pendingStructural = new();

    // Deferred created-object batches flushed as ONE undo step each (compound creations like UI templates)
    private static readonly List<(List<GameObject> gos, string description)> _pendingStructuralGroups = new();

    // Continuous operation state (gizmo drag) tracks by Identifier, not reference
    private static bool _isContinuous;
    private static string _continuousDescription = "";
    private static List<(Guid goId, Float3 pos, Quaternion rot, Float3 scale)>? _continuousStartState;

    // ================================================================
    //  Configuration
    // ================================================================

    public static int MaxSteps { get; set; } = 100;

    /// <summary>Maximum approximate memory budget across the undo/redo stacks (default 64 MiB).</summary>
    public static long MaxMemoryBytes { get; set; } = 64L * 1024 * 1024;

    private static long s_nextStepId;
    private static int s_currentGroup = 1;
    private static string? s_currentGroupName;
    private static bool s_groupCoalesceBroken;

    private sealed class SavePointState
    {
        public long CleanStepId;
        public bool Invalidated;
    }

    private static readonly ConditionalWeakTable<Scene, SavePointState> s_sceneSavePoints = new();

    // ================================================================
    //  Events
    // ================================================================

    /// <summary>Fires after an undo or redo operation completes.</summary>
    public static event Action? OnUndoRedo;

    private static readonly Dictionary<Type, FieldInfo[]> s_serializableFieldCache = new();
    private static int s_interactiveGateDepth;
    private static bool s_interactiveGateAllowed = true;

    internal sealed class UndoStackSnapshot
    {
        private readonly List<UndoStep> _undoSteps;
        private readonly List<UndoStep> _redoSteps;
        internal UndoStackSnapshot()
        {
            _undoSteps = new List<UndoStep>(_undoStack);
            _redoSteps = new List<UndoStep>(_redoStack);
        }
        internal void RestoreToCurrent()
        {
            _undoStack.AddRange(_undoSteps);
            _redoStack.AddRange(_redoSteps);
        }
    }

    internal static UndoStackSnapshot CaptureAndClearStack()
    {
        FlushPendingRecords();
        var snap = new UndoStackSnapshot();
        Clear();
        return snap;
    }

    internal static void RestoreStack(UndoStackSnapshot? snapshot)
    {
        Clear();
        snapshot?.RestoreToCurrent();
    }

    internal readonly struct InteractiveSnapshotGateScope : IDisposable
    {
        private readonly bool _prevAllowed;
        internal InteractiveSnapshotGateScope(bool allowSnapshots)
        {
            _prevAllowed = s_interactiveGateAllowed;
            s_interactiveGateDepth++;
            s_interactiveGateAllowed = allowSnapshots;
        }
        public void Dispose()
        {
            s_interactiveGateDepth = Math.Max(0, s_interactiveGateDepth - 1);
            s_interactiveGateAllowed = _prevAllowed;
        }
    }

    /// <summary>
    /// Scopes <see cref="SnapshotIfInteracting"/> while an Inspector/Properties panel draws, so input
    /// in other panels sharing the same Paper surface (e.g. orbiting SceneView or dragging Hierarchy)
    /// does not trigger redundant double Echo serializations on every inspected component.
    /// </summary>
    internal static InteractiveSnapshotGateScope PushInteractiveSnapshotGate(bool allowSnapshots)
        => new(allowSnapshots);

    [OnAssemblyUnload]
    internal static void ClearUndoEventsForReload()
    {
        CompleteAssetEdits(cancel: true);
        s_serializableFieldCache.Clear();
        s_referenceFields.Clear();
        s_interactiveGateDepth = 0;
        s_interactiveGateAllowed = true;
        OnUndoRedo = null;
        UndoRedoEvent = null;
        WillFlushUndoRecord = null;
        PostprocessModifications = null;
        OnAssetUndoRedo = null;
        _onPropertyChanged = null;
        _onPropertyChangedHasSubscribers = false;
    }

    /// <summary>
    /// ★ Layer 0 (A0-cont / A4) — Fires whenever FlushPendingRecords detects a real property change,
    /// carrying the provenance-bearing delta. Subscribers: the operation journal (A2 persistence),
    /// the in-process MCP server's "scene changed" tool (B3), and any change-bus consumer. Only raised
    /// for PropertyRecord-path changes (the Equals short-circuit already filtered no-op frames), so the
    /// cost is paid only on frames that actually mutated something.
    /// </summary>
    public static event Action<PropertyChangedEventArgs> OnPropertyChanged
    {
        add
        {
            _onPropertyChanged += value;
            _onPropertyChangedHasSubscribers = true;
        }
        remove
        {
            _onPropertyChanged -= value;
            _onPropertyChangedHasSubscribers = _onPropertyChanged is not null;
        }
    }
    private static event Action<PropertyChangedEventArgs>? _onPropertyChanged;

    // Backing flag kept in sync by the event accessors so FlushPendingRecords can skip the
    // delta/allocation path entirely when no consumer is listening (zero cost when unwired).
    private static bool _onPropertyChangedHasSubscribers;

    /// <summary>
    /// ★ Layer 0 — The intent/author/source attached to the next batch of property changes captured by
    /// FlushPendingRecords. The editor gizmo path sets this to a default editor provenance; AI write
    /// tools (B2) push a tool-named provenance before mutating the scene, then pop it. When null, the
    /// default <c>ChangeProvenance.ForEditor()</c> is used.
    /// </summary>
    private static readonly Stack<ChangeProvenance> _provenanceStack = new();

    /// <summary>Push a provenance context for subsequent property changes (use with a using/finally pop).</summary>
    public static void PushProvenance(ChangeProvenance provenance) => _provenanceStack.Push(provenance);

    /// <summary>Pop the most recently pushed provenance context.</summary>
    public static void PopProvenance()
    {
        if (_provenanceStack.Count > 0)
        {
            _provenanceStack.Pop();
        }
    }

    private static ChangeProvenance CurrentProvenance
        => _provenanceStack.Count > 0 ? _provenanceStack.Peek() : ChangeProvenance.ForEditor();

    /// <summary>Kind of change reported by <see cref="OnPropertyChanged"/>. A4 lets a ChangeBus
    /// subscriber (e.g. the in-process MCP "scene changed" tool) distinguish property edits from
    /// structural changes. Property is the common case today; structural kinds are reserved for when
    /// the create/delete paths emit deltas (currently they use non-serializable lambda actions).</summary>
    public enum ChangeKind
    {
        Property,
        ObjectCreated,
        ObjectDeleted,
    }

    /// <summary>Argument for <see cref="OnPropertyChanged"/>: the structured delta + why/who/when.</summary>
    public sealed class PropertyChangedEventArgs : EventArgs
    {
        /// <summary>The target object that changed (already serialized into the delta).</summary>
        public required object Target { get; init; }
        /// <summary>Stable identifier of the target (component Guid) when available, else Guid.Empty.</summary>
        public required Guid TargetIdentifier { get; init; }
        /// <summary>The provenance-bearing delta (replayable via EchoObject.ApplyDelta).</summary>
        public required EchoObject Delta { get; init; }
        /// <summary>Human-readable undo description ("Modify Properties", caller-supplied).</summary>
        public required string Description { get; init; }
        /// <summary>What kind of change this is. Defaults to Property (the FlushPendingRecords path).</summary>
        public ChangeKind Kind { get; init; } = ChangeKind.Property;
    }

    // ================================================================
    //  State Queries
    // ================================================================

    public static bool CanUndo => _undoStack.Count > 0;
    public static bool CanRedo => _redoStack.Count > 0;
    public static bool IsContinuous => _isContinuous;

    public static string UndoDescription => _undoStack.Count > 0
        ? $"Undo {_undoStack[^1].Description}"
        : "Undo";

    public static string RedoDescription => _redoStack.Count > 0
        ? $"Redo {_redoStack[^1].Description}"
        : "Redo";

    // ================================================================
    //  Property Recording (for MonoBehaviour / plain objects via PropertyGrid)
    // ================================================================

    /// <summary>
    /// Snapshot an object's current state for undo. Call at the TOP of PropertyGrid.Draw()
    /// or custom editor OnGUI(), BEFORE any widgets draw this captures the state before
    /// any in-place mutations (nested objects, collections, curves, etc.).
    /// No-op if already snapshotted this frame for the same target.
    /// </summary>
    public static void Snapshot(object target)
    {
        if (Application.IsPlaying) return;
        if (target == null) return;
        if (_isContinuous) return;
        if (s_numericMutation?.Owns(target) == true) return;

        if (!_pendingSnapshots.ContainsKey(target))
        {
            var before = SerializeForUndo(target);
            _pendingSnapshots[target] = before;
        }
    }

    /// <summary>
    /// True when the user is mid-edit this frame (mouse held/clicked or typed).
    /// Inspector draw paths must not Echo-serialize every visible component otherwise.
    /// </summary>
    public static bool IsInteractiveEdit
        => Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2)
            || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)
            || Input.InputString.Length > 0
            || Input.GetKey(KeyCode.Backspace) || Input.GetKey(KeyCode.Delete)
            || Input.GetKeyDown(KeyCode.Enter) || Input.GetKeyDown(KeyCode.Space)
            || (Input.IsCtrlPressed && (Input.GetKeyDown(KeyCode.V) || Input.GetKeyDown(KeyCode.X)))
            || (Input.IsShiftPressed && Input.GetKeyDown(KeyCode.Insert));

    private static long s_ignoreInteractiveSnapshotAtVersion = long.MinValue;
    private static int s_selectionMouseButtons;

    /// <summary>
    /// Hierarchy / Scene clicks arrive with the mouse down. Skip the inspector Echo
    /// snapshot during that mouse gesture so select-object does not serialize every component.
    /// A selection version must never suppress subsequent Inspector edits indefinitely.
    /// </summary>
    public static void IgnoreInteractiveSnapshotForCurrentSelection()
    {
        s_selectionMouseButtons = GetSnapshotMouseButtons();
        s_ignoreInteractiveSnapshotAtVersion = s_selectionMouseButtons != 0
            ? Selection.ChangeVersion : long.MinValue;
    }

    private static int GetSnapshotMouseButtons()
    {
        int buttons = 0;
        for (int i = 0; i < 3; i++)
            if (Input.GetMouseButton(i) || Input.GetMouseButtonDown(i)) buttons |= 1 << i;
        return buttons;
    }

    private static void UpdateSelectionSnapshotSuppression()
    {
        if (s_selectionMouseButtons == 0) return;
        // Remove released buttons permanently; another button must not extend the selection gesture.
        s_selectionMouseButtons &= GetSnapshotMouseButtons();
        if (s_selectionMouseButtons == 0 || s_ignoreInteractiveSnapshotAtVersion != Selection.ChangeVersion)
        {
            s_selectionMouseButtons = 0;
            s_ignoreInteractiveSnapshotAtVersion = long.MinValue;
        }
    }

    /// <summary>
    /// Same as <see cref="Snapshot"/>, but only when <see cref="IsInteractiveEdit"/> is true.
    /// Use from per-frame inspector / PropertyGrid draw, not from explicit button callbacks.
    /// </summary>
    public static void SnapshotIfInteracting(object target)
        => SnapshotIfInteracting(target, null);

    /// <summary>
    /// GUI editors must use the input buffered by their own Paper surface. Window's Update
    /// clears runtime typed characters before Render builds the Inspector; Paper retains them
    /// until its controls dispatch. This also keeps detached surfaces independent.
    /// </summary>
    public static void SnapshotIfInteracting(object target, Paper? paper)
    {
        // When an Inspector/Properties panel explicitly scoped its input gate and is NOT receiving
        // pointer or keyboard interaction, skip background snapshots triggered by other panels.
        if (s_interactiveGateDepth > 0 && !s_interactiveGateAllowed) return;
        // Asset-modal gestures own their own field transaction. Serializing a background
        // renderer would capture its inline runtime Material and duplicate the color edit.
        if (paper != null && HasAssetModalInput(paper)) return;
        // The same holds for a material field gesture on an inline material: the renderer is not snapshotted.
        if (s_assetFieldOwners.Count > 0 && AssetFieldOwns(target)) return;
        UpdateSelectionSnapshotSuppression();
        if (!(paper == null ? IsInteractiveEdit : HasInspectorInput(paper))) return;
        if (s_ignoreInteractiveSnapshotAtVersion == Selection.ChangeVersion) return;
        Snapshot(target);
    }

    private static bool HasInspectorInput(Paper paper)
    {
        if (paper.IsPointerDown(PaperMouseBtn.Left) || paper.IsPointerDown(PaperMouseBtn.Right)
            || paper.IsPointerDown(PaperMouseBtn.Middle) || paper.HasPendingButtonEdge) return true;
        if (paper.InputString.Count > 0
            || paper.IsKeyPressedOrRepeating(PaperKey.Backspace) || paper.IsKeyPressedOrRepeating(PaperKey.Delete)
            || paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.Space)) return true;
        bool control = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        return control && (paper.IsKeyPressedOrRepeating(PaperKey.V) || paper.IsKeyPressedOrRepeating(PaperKey.X));
    }

    // ================================================================
    //  Generic Action Recording
    // ================================================================

    /// <summary>
    /// Register an undoable action with explicit undo/redo lambdas.
    /// </summary>
    public static void RegisterAction(string description, Action undo, Action redo)
    {
        if (Application.IsPlaying) return;

        _pendingActions.Add((description, new ActionRecord(undo, redo)));
    }

    /// <summary>A source-asset transaction shares the Undo stack. One on an asset a scene holds inline
    /// (<paramref name="affectsScene"/>) is an edit to the scene, which is dirtied again when it is undone or redone.</summary>
    internal static void RegisterAssetAction(string description, Action undo, Action redo, bool affectsScene = false)
    {
        if (Application.IsPlaying) return;
        _pendingActions.Add((description, new ActionRecord(undo, redo, affectsScene)));
    }

    /// <summary>
    /// Records a property change on a GameObject, looking the GO back up by Identifier on undo/redo
    /// so the record survives destroy/recreate cycles. Apply receives the live GO and the value to assign.
    /// Caller is still responsible for the immediate write - this only registers the undo entry.
    /// </summary>
    public static void RecordGameObjectChange<T>(GameObject go, string description, T oldValue, T newValue, Action<GameObject, T> apply, bool coalesce = false, Func<GameObject, T>? get = null)
    {
        if (s_numericMutation?.Owns(go) == true)
        {
            s_numericMutation.Record(go, description, oldValue, newValue, apply, get);
            return;
        }
        Guid id = go.Identifier;
        Scene? ownerScene = go.Scene;
        Action undo = () => { var g = FindGO(id); if (g != null) apply(g, oldValue); };
        Action redo = () => { var g = FindGO(id); if (g != null) apply(g, newValue); };
        if (coalesce) RegisterCoalescableAction(description, undo, redo, affectsScene: true, ownerScene: ownerScene, targetGuid: id);
        else _pendingActions.Add((description, new ActionRecord(undo, redo, affectsScene: true, ownerScene: ownerScene, targetGuid: id)));
    }

    /// <summary>
    /// Register an undoable action that coalesces with the previous action if it has the
    /// same description and is within the time window. Use for continuous text input (Name fields, etc.).
    /// The undo lambda is kept from the FIRST action; the redo lambda is updated to the LATEST.
    /// </summary>
    public static void RegisterCoalescableAction(string description, Action undo, Action redo, bool affectsScene = true)
        => RegisterCoalescableAction(description, undo, redo, affectsScene, ownerScene: null, targetGuid: Guid.Empty);

    private static void RegisterCoalescableAction(string description, Action undo, Action redo, bool affectsScene, Scene? ownerScene, Guid targetGuid)
    {
        if (Application.IsPlaying) return;

        // Check if we can coalesce with the top of the undo stack
        if (!s_groupCoalesceBroken && _pendingActions.Count == 0 && _undoStack.Count > 0 && s_transaction == null)
        {
            var prev = _undoStack[^1];
            if (prev.Group == s_currentGroup
                && prev.Description == description
                && prev.Records.Count == 1
                && prev.Records[0] is ActionRecord prevAction
                && prevAction.AffectsScene == affectsScene
                && Environment.TickCount64 - prev.Timestamp <= CoalesceWindowMs)
            {
                // Update redo to latest value, keep original undo
                prev.Records[0] = new ActionRecord(prevAction.UndoAction, redo, affectsScene, ownerScene ?? prevAction.GetAffectedScene(), targetGuid);
                prev.Timestamp = Environment.TickCount64;
                prev.RefreshMetadata();
                _redoStack.Clear();
                return;
            }
        }

        // Can't coalesce push as normal action
        _pendingActions.Add((description, new ActionRecord(undo, redo, affectsScene, ownerScene, targetGuid)));
    }

    /// <summary>
    /// Register several undo/redo actions as ONE undo step (so editing many selected objects in a single
    /// interaction collapses to a single undo). When <paramref name="coalesce"/> is true the step merges
    /// with the previous step if it has the same description and record count within the coalesce window
    /// (for continuous edits like dragging a multi-object transform field).
    /// </summary>
    public static void RegisterActionGroup(string description, IReadOnlyList<(Action undo, Action redo)> actions, bool coalesce = false)
    {
        if (Application.IsPlaying) return;
        if (actions == null || actions.Count == 0) return;

        var records = new List<UndoRecord>(actions.Count);
        foreach (var (u, r) in actions) records.Add(new ActionRecord(u, r));
        _pendingActionGroups.Add((new UndoStep(description, records, isCoalescable: false), coalesce));
    }

    /// <summary>
    /// Apply a value to every given GameObject and record the change as a single grouped undo step.
    /// Captures each object's current value as the undo state, then writes the new value. Mirrors
    /// <see cref="RecordGameObjectChange"/> but batched across a multi-object selection.
    /// </summary>
    public static void ApplyGameObjectChanges<T>(IReadOnlyList<GameObject> gos, string description,
        Func<GameObject, T> get, Action<GameObject, T> set, T newValue, bool coalesce = false)
    {
        if (Application.IsPlaying)
        {
            foreach (var go in gos) set(go, newValue);
            return;
        }

        var actions = new List<(Action undo, Action redo)>(gos.Count);
        foreach (var go in gos)
        {
            Guid id = go.Identifier;
            T oldV = get(go);
            T captured = newValue;
            actions.Add((() => { var g = FindGO(id); if (g != null) set(g, oldV); },
                         () => { var g = FindGO(id); if (g != null) set(g, captured); }));
            set(go, newValue);
        }
        EditorSceneManager.MarkDirty();
        RegisterActionGroup(description, actions, coalesce);
    }

    // ================================================================
    //  Structural Operations
    // ================================================================

    /// <summary>
    /// Register that a GameObject was just created. Undo will destroy it, redo will recreate it.
    /// Serialization is deferred to FlushFrame so components added after this call are captured.
    /// Call AFTER the GO has been added to the scene and parented.
    /// </summary>
    public static void RegisterCreatedObject(GameObject go, string description)
    {
        if (Application.IsPlaying) return;
        if (go == null) return;

        _pendingStructural.Add((go, description, isCreate: true));
    }

    /// <summary>
    /// Register a batch of just-created GameObjects as ONE undo step: a single undo destroys all of
    /// them, a single redo recreates all of them. Serialization is deferred to FlushFrame like
    /// <see cref="RegisterCreatedObject"/>. Pass only top-level roots — each record already covers
    /// the object's whole subtree. Use for compound creations (e.g. control templates spanning a
    /// root plus canvas-level popup nodes).
    /// </summary>
    public static void RegisterCreatedObjectGroup(IReadOnlyList<GameObject> gos, string description)
    {
        if (Application.IsPlaying) return;
        if (gos == null || gos.Count == 0) return;

        var batch = new List<GameObject>(gos.Count);
        foreach (var go in gos)
            if (go != null) batch.Add(go);
        if (batch.Count == 0) return;

        _pendingStructuralGroups.Add((batch, description));
    }

    private static void FlushCreatedObject(GameObject go, string description)
    {
        _pendingActions.Add((description, CreateCreatedObjectRecord(go)));
    }

    private static UndoRecord CreateCreatedObjectRecord(GameObject go)
    {
        // Now serialize all components have been added by this point
        var serialized = Serializer.Serialize(typeof(object), go);
        var goId = go.Identifier;
        var parentId = go.Parent?.Identifier ?? Guid.Empty;
        var siblingIndex = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;
        Scene? ownerScene = go.Scene;

        return new ActionRecord(
            undo: () =>
            {
                var target = FindGO(goId);
                if (target == null) return;
                var scene = target.Scene ?? ResolveScene(ownerScene);
                if (scene == null) return;

                if (Selection.IsSelected(target))
                    Selection.Clear();

                foreach (var child in target.GetChildrenDeep().ToList())
                    scene.Remove(child);
                scene.Remove(target);
                target.Dispose();
                EditorSceneManager.MarkSceneDirty(scene);
            },
            redo: () =>
            {
                var scene = ResolveScene(ownerScene);
                if (scene == null) return;

                if (Recreate(scene, serialized, parentId, siblingIndex) is not { } restored) return;

                Selection.Select(restored);
                EditorSceneManager.MarkSceneDirty(scene);
            },
            affectsScene: true,
            ownerScene: ownerScene,
            targetGuid: goId,
            estimatedBytes: EstimateEchoBytes(serialized) + 256);
    }

    /// <summary>Recreate a serialized object under its parent, between its former siblings.</summary>
    private static GameObject? Recreate(Scene scene, EchoObject serialized, Guid parentId, int siblingIndex)
    {
        var restored = GameObject.DeserializePreservingIdentifiers(serialized);
        if (restored == null) return null;
        RestoreIdentifiers(restored, serialized);
        scene.Add(restored);

        var parent = parentId != Guid.Empty ? FindGameObjectByIdentifier(scene, parentId) : null;
        if (parent != null)
        {
            // The serialized transform is local. Keeping the world position would shift the object by the parent's transform.
            restored.SetParent(parent, worldPositionStays: false);
            if (siblingIndex >= 0 && siblingIndex < parent.Children.Count)
                restored.SetSiblingIndex(siblingIndex);
        }
        else if (parentId == Guid.Empty && siblingIndex >= 0)
            scene.SetRootIndex(restored, siblingIndex);

        RelinkSceneReferences(scene);
        return restored;
    }

    /// <summary>
    /// Register that a GameObject is about to be destroyed. Undo will recreate it, redo will destroy it.
    /// Call BEFORE the GO is removed from the scene.
    /// </summary>
    public static void RegisterDestroyObject(GameObject go, string description)
    {
        if (Application.IsPlaying) return;
        if (go == null) return;

        var pair = CreateDestroyObjectActions(go);
        if (pair.HasValue)
            RegisterAction(description, pair.Value.undo, pair.Value.redo);
    }

    internal static (Action undo, Action redo)? CreateDestroyObjectActions(GameObject go)
    {
        if (go == null) return null;

        // Serialize the entire GO tree before destruction
        var serialized = Serializer.Serialize(typeof(object), go);
        var parentId = go.Parent?.Identifier ?? Guid.Empty;
        var siblingIndex = go.Parent != null ? go.Parent.Children.IndexOf(go) : go.Scene?.GetRootIndex(go) ?? -1;
        var goId = go.Identifier;
        Scene? ownerScene = go.Scene;

        return (
            undo: () =>
            {
                var scene = ResolveScene(ownerScene);
                if (scene == null) return;

                if (Recreate(scene, serialized, parentId, siblingIndex) is not { } restored) return;

                Selection.Select(restored);
                EditorSceneManager.MarkSceneDirty(scene);
            },
            redo: () =>
            {
                var target = FindGO(goId);
                if (target == null) return;
                var scene = target.Scene ?? ResolveScene(ownerScene);
                if (scene == null) return;

                if (Selection.IsSelected(target))
                    Selection.RemoveFromSelection(target);

                foreach (var child in target.GetChildrenDeep().ToList())
                    scene.Remove(child);
                scene.Remove(target);
                target.Dispose();
                EditorSceneManager.MarkSceneDirty(scene);
            });
    }

    // ================================================================
    //  Continuous Operations (Gizmo Drag)
    // ================================================================

    /// <summary>
    /// Begin a continuous undo operation (e.g., gizmo drag).
    /// Snapshots all targets' transforms at the start. Call EndContinuous when done.
    /// </summary>
    public static void BeginContinuous(GameObject[] targets, string description)
    {
        if (Application.IsPlaying) return;
        if (_isContinuous) return;

        _isContinuous = true;
        _continuousDescription = description;
        _continuousStartState = new List<(Guid, Float3, Quaternion, Float3)>();

        foreach (var go in targets)
        {
            if (go == null) continue;
            _continuousStartState.Add((go.Identifier, go.Transform.LocalPosition, go.Transform.LocalRotation, go.Transform.LocalScale));
        }
    }

    /// <summary>
    /// End a continuous operation and push one undo step if anything changed.
    /// </summary>
    public static void EndContinuous()
    {
        if (!_isContinuous || _continuousStartState == null) return;

        var records = new List<UndoRecord>();

        foreach (var (goId, startPos, startRot, startScale) in _continuousStartState)
        {
            var go = FindGO(goId);
            if (go == null) continue;

            var endPos = go.Transform.LocalPosition;
            var endRot = go.Transform.LocalRotation;
            var endScale = go.Transform.LocalScale;

            if (startPos.Equals(endPos) && startRot == endRot && startScale.Equals(endScale))
                continue;

            var capturedId = goId;
            var sPos = startPos; var sRot = startRot; var sScale = startScale;
            var ePos = endPos; var eRot = endRot; var eScale = endScale;

            records.Add(new ActionRecord(
                undo: () =>
                {
                    var g = FindGO(capturedId);
                    if (g == null) return;
                    g.Transform.LocalPosition = sPos;
                    g.Transform.LocalRotation = sRot;
                    g.Transform.LocalScale = sScale;
                },
                redo: () =>
                {
                    var g = FindGO(capturedId);
                    if (g == null) return;
                    g.Transform.LocalPosition = ePos;
                    g.Transform.LocalRotation = eRot;
                    g.Transform.LocalScale = eScale;
                }));
        }

        if (records.Count > 0)
        {
            PushStep(new UndoStep(_continuousDescription, records));
        }

        _isContinuous = false;
        _continuousStartState = null;
    }

    /// <summary>
    /// Cancel a continuous operation without pushing an undo step.
    /// Restores all targets to their start state.
    /// </summary>
    public static void CancelContinuous()
    {
        if (!_isContinuous || _continuousStartState == null) return;

        foreach (var (goId, startPos, startRot, startScale) in _continuousStartState)
        {
            var go = FindGO(goId);
            if (go == null) continue;
            go.Transform.LocalPosition = startPos;
            go.Transform.LocalRotation = startRot;
            go.Transform.LocalScale = startScale;
        }

        _isContinuous = false;
        _continuousStartState = null;
    }

    // ================================================================
    //  Grouping
    // ================================================================

    /// <summary>
    /// Force a new group boundary. Flushes any pending records into a step,
    /// so the next RecordObject starts a fresh step.
    /// </summary>
    public static void IncrementGroup()
    {
        FlushPendingRecords();
    }

    // ================================================================
    //  Execute Undo/Redo
    // ================================================================

    public static void PerformUndo()
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();

        // If continuous mode is active, cancel it instead of undoing
        if (_isContinuous)
        {
            CancelContinuous();
            return;
        }

        // Flush any pending records first
        FlushPendingRecords();

        if (_undoStack.Count == 0) return;

        var step = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        // Undo in reverse order
        for (int i = step.Records.Count - 1; i >= 0; i--)
        {
            try
            {
                step.Records[i].PerformUndo();
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogWarning($"Undo failed for record {i}: {ex.Message}");
            }
        }

        _redoStack.Add(step);
        TrimStack(_redoStack);

        UpdateDirtyStateForStep(step);
        RaiseUndoRedoNotifications(step, isRedo: false);
    }

    public static void PerformRedo()
    {
        if (Application.IsPlaying) return;
        CommitNumericEdits();
        if (_isContinuous) return;

        // Flush any pending records first
        FlushPendingRecords();

        if (_redoStack.Count == 0) return;

        var step = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);

        // Redo in forward order
        for (int i = 0; i < step.Records.Count; i++)
        {
            try
            {
                step.Records[i].PerformRedo();
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogWarning($"Redo failed for record {i}: {ex.Message}");
            }
        }

        _undoStack.Add(step);
        TrimStack(_undoStack);

        UpdateDirtyStateForStep(step);
        RaiseUndoRedoNotifications(step, isRedo: true);
    }

    private static void RaiseUndoRedoNotifications(UndoStep step, bool isRedo)
    {
        var info = new UndoRedoInfo(step.Description, step.Group, isRedo);
        try { UndoRedoEvent?.Invoke(in info); }
        catch (Exception ex) { Runtime.Debug.LogWarning($"UndoRedoEvent subscriber threw: {ex.Message}"); }
        OnUndoRedo?.Invoke();
    }

    private static void UpdateDirtyStateForStep(UndoStep step)
    {
        if (!step.AffectsScene) return;
        bool updatedAny = false;
        if (step.AffectedScenes != null)
        {
            for (int i = 0; i < step.AffectedScenes.Count; i++)
            {
                if (step.AffectedScenes[i].TryGetTarget(out var scene) && !scene.IsDisposed && SceneManager.IsSceneLoaded(scene))
                {
                    ApplySceneDirtyFromSavePoint(scene);
                    updatedAny = true;
                }
            }
        }
        if (!updatedAny && Scene.Current is { IsDisposed: false } active)
            ApplySceneDirtyFromSavePoint(active);
    }

    private static void ApplySceneDirtyFromSavePoint(Scene scene)
    {
        if (s_sceneSavePoints.TryGetValue(scene, out var savePoint) && !savePoint.Invalidated)
        {
            long currentTop = GetLatestStepIdAffectingScene(scene);
            if (currentTop == savePoint.CleanStepId)
            {
                EditorSceneManager.SetSceneDirty(scene, false);
                return;
            }
        }
        EditorSceneManager.MarkSceneDirty(scene);
    }

    private static long GetLatestStepIdAffectingScene(Scene scene)
    {
        for (int i = _undoStack.Count - 1; i >= 0; i--)
        {
            UndoStep step = _undoStack[i];
            if (!step.AffectsScene) continue;
            if (step.AffectedScenes == null || step.AffectedScenes.Count == 0)
            {
                if (ReferenceEquals(scene, Scene.Current))
                    return step.StepId;
                continue;
            }
            for (int j = 0; j < step.AffectedScenes.Count; j++)
            {
                if (step.AffectedScenes[j].TryGetTarget(out var s) && ReferenceEquals(s, scene))
                    return step.StepId;
            }
        }
        return 0;
    }

    internal static void MarkSceneSaved(Scene? scene)
    {
        if (scene == null || scene.IsDisposed) return;
        FlushPendingRecords();
        long topId = GetLatestStepIdAffectingScene(scene);
        SavePointState state = s_sceneSavePoints.GetOrCreateValue(scene);
        state.CleanStepId = topId;
        state.Invalidated = false;
    }

    internal static void PruneScene(Scene? scene)
    {
        if (scene == null) return;
        PruneStackForScene(_undoStack, scene);
        PruneStackForScene(_redoStack, scene);
        s_sceneSavePoints.Remove(scene);
    }

    private static void PruneStackForScene(List<UndoStep> stack, Scene scene)
    {
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            UndoStep step = stack[i];
            for (int r = step.Records.Count - 1; r >= 0; r--)
            {
                if (step.Records[r].TargetsSceneOnly(scene))
                    step.Records.RemoveAt(r);
            }
            if (step.Records.Count == 0)
                stack.RemoveAt(i);
            else
                step.RefreshMetadata();
        }
    }

    // ================================================================
    //  Lifecycle
    // ================================================================

    /// <summary>
    /// Called once per frame by EditorApplication after all UI has been drawn.
    /// Flushes pending property snapshots into undo steps.
    /// </summary>
    internal static void FlushFrame()
    {
        FlushNumericLifetimes();
        // Observe release even when no Inspector / PropertyGrid was drawn this frame.
        UpdateSelectionSnapshotSuppression();
        FlushPendingRecords();
    }

    /// <summary>
    /// Clear all undo/redo history. Called on scene load.
    /// </summary>
    public static void Clear()
    {
        CompleteAssetEdits(cancel: true);
        AbandonNumericEdits();
        _undoStack.Clear();
        _redoStack.Clear();
        _pendingSnapshots.Clear();
        _pendingExplicitRecords.Clear();
        _pendingActions.Clear();
        _pendingActionGroups.Clear();
        _pendingStructural.Clear();
        _pendingStructuralGroups.Clear();
        _isContinuous = false;
        _continuousStartState = null;
        s_currentGroup = 1;
        s_currentGroupName = null;
        s_groupCoalesceBroken = false;
        s_ignoreInteractiveSnapshotAtVersion = long.MinValue;
        s_selectionMouseButtons = 0;
    }

    // ================================================================
    //  Internal Helpers
    // ================================================================

    private static void FlushPendingRecords()
    {
        if (WillFlushUndoRecord != null
            && (_pendingSnapshots.Count > 0 || _pendingExplicitRecords.Count > 0
                || _pendingActions.Count > 0 || _pendingActionGroups.Count > 0
                || _pendingStructural.Count > 0 || _pendingStructuralGroups.Count > 0))
        {
            try { WillFlushUndoRecord.Invoke(); }
            catch (Exception ex) { Runtime.Debug.LogWarning($"Undo: WillFlushUndoRecord threw: {ex.Message}"); }
        }

        // Flush deferred structural operations first (serializes created GOs now that components are
        // added). Each record is guarded and the pending lists are always cleared: this runs at the
        // top of every BeginGui, so a component whose serialization throws must cost one log line,
        // not a permanently re-thrown exception that blanks the whole editor GUI.
        try
        {
            foreach (var (go, desc, isCreate) in _pendingStructural)
            {
                if (go == null || go.IsDisposed) continue;
                try
                {
                    if (isCreate)
                        FlushCreatedObject(go, desc);
                }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"Undo: failed to record created object '{go.Name}' for '{desc}' — it will not be undoable: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }
        finally
        {
            _pendingStructural.Clear();
        }

        try
        {
            foreach (var (gos, desc) in _pendingStructuralGroups)
            {
                var records = new List<UndoRecord>(gos.Count);
                foreach (var go in gos)
                {
                    if (go == null || go.IsDisposed) continue;
                    try
                    {
                        records.Add(CreateCreatedObjectRecord(go));
                    }
                    catch (Exception ex)
                    {
                        Runtime.Debug.LogError($"Undo: failed to record created object '{go.Name}' for '{desc}' — it will not be undoable: {ex.Message}\n{ex.StackTrace}");
                    }
                }
                if (records.Count > 0)
                    _pendingActionGroups.Add((new UndoStep(desc, records, isCoalescable: false), coalesce: false));
            }
        }
        finally
        {
            _pendingStructuralGroups.Clear();
        }

        // Flush action records FIRST as separate steps (never merge with property changes)
        // Each action is its own undo step (Add Component, Toggle Enabled, Reparent, etc.)
        bool hasActions = _pendingActions.Count > 0 || _pendingActionGroups.Count > 0;

        // Grouped actions push as a single multi-record step (coalescing continuous edits).
        foreach (var (step, coalesce) in _pendingActionGroups)
        {
            if (coalesce && TryCoalesceActionGroup(step)) { _redoStack.Clear(); continue; }
            PushStep(step);
        }
        _pendingActionGroups.Clear();

        foreach (var (desc, record) in _pendingActions)
            PushStep(new UndoStep(desc, [record], isCoalescable: false));
        _pendingActions.Clear();

        // Flush explicit RecordObject / RegisterCompleteObjectUndo / RegisterFullObjectHierarchyUndo
        // entries. Unlike implicit Inspector auto-snapshots, explicit recordings are NEVER dropped by
        // same-frame actions or structural operations.
        FlushExplicitObjectRecords();

        // If explicit actions were registered this frame, discard implicit property snapshots.
        // The actions already handle their changes the Snapshot diff would create duplicates
        // (e.g., Component Enabled toggle: RegisterAction changes _enabled, Snapshot also detects it).
        if (hasActions)
        {
            _pendingSnapshots.Clear();
            return;
        }

        // Build property records from snapshots.
        // ★ Layer 0 (A0-cont): the Equals short-circuit stays — it costs an O(n) tree compare that
        // returns false on no-change frames, so we only pay the CreateDelta cost (also O(n), plus
        // operation-list allocation) on frames that actually mutated a target. The resulting
        // provenance-bearing delta is raised via OnPropertyChanged for the journal (A2) / MCP (B3).
        var propertyRecords = new List<PropertyRecord>();
        var changeEvents = _onPropertyChangedHasSubscribers ? new List<PropertyChangedEventArgs>() : null;
        HashSet<Scene>? dirtyScenes = null;

        try
        {
            foreach (var (target, before) in _pendingSnapshots)
            {
                if (target is EngineObject eo && eo.IsDisposed) continue;
                // A gesture that opened after this snapshot was taken owns the change: it records the step itself.
                if (s_assetFieldOwners.Count > 0 && AssetFieldOwns(target)) continue;

                try
                {
                    var after = SerializeForUndo(target);

                    if (!before.Equals(after))
                    {
                        if (!AllowPropertyModification(target, "Modify Properties", before, after))
                            continue;
                        propertyRecords.Add(new PropertyRecord(target, before, after));
                        var targetScene = target is MonoBehaviour component ? component.Scene
                            : target is GameObject gameObject ? gameObject.Scene
                            : target is Scene directScene ? directScene : null;
                        if (targetScene != null && !targetScene.IsDisposed
                            && (SceneManager.IsSceneLoaded(targetScene) || ReferenceEquals(targetScene, Scene.Current)))
                            (dirtyScenes ??= new HashSet<Scene>()).Add(targetScene);

                        // Only build the structured delta + provenance when someone is listening, so the
                        // editor pays zero cost when the journal / MCP server aren't attached.
                        if (changeEvents is not null)
                        {
                            Guid targetId = target is MonoBehaviour mb ? mb.Identifier : Guid.Empty;
                            EchoObject delta = ProvenancedDelta.Create(before, after, CurrentProvenance);
                            changeEvents.Add(new PropertyChangedEventArgs
                            {
                                Target = target,
                                TargetIdentifier = targetId,
                                Delta = delta,
                                Description = "Modify Properties",
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"Undo: failed to snapshot '{target.GetType().Name}' — this change will not be undoable: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }
        finally
        {
            _pendingSnapshots.Clear();
        }

        // PropertyGrid setters mutate components directly. Mark each mutated scene dirty specifically.
        if (dirtyScenes != null)
            foreach (Scene dirtyScene in dirtyScenes)
                EditorSceneManager.MarkSceneDirty(dirtyScene);

        // Raise change events (outside the snapshot loop so handlers can't observe mid-iteration state).
        if (changeEvents is not null)
        {
            foreach (var evt in changeEvents)
            {
                try
                {
                    _onPropertyChanged?.Invoke(evt);
                }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"Undo: OnPropertyChanged subscriber threw: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }

        // Push property records as a coalescable step (separate from actions)
        if (propertyRecords.Count > 0 && TryCoalesce(propertyRecords))
        {
            _redoStack.Clear();
        }
        else if (propertyRecords.Count > 0)
        {
            var records = new List<UndoRecord>(propertyRecords.Count);
            for (int i = 0; i < propertyRecords.Count; i++) records.Add(propertyRecords[i]);
            PushStep(new UndoStep("Modify Properties", records, isCoalescable: true));
        }
    }

    /// <summary>
    /// Try to merge new property records into the previous undo step.
    /// Uses time-based coalescing: merges if same targets, continuous edit chain,
    /// same integer group, and the previous step was created/updated within 300ms.
    /// </summary>
    private const long CoalesceWindowMs = 300;

    private static bool TryCoalesce(List<PropertyRecord> newRecords, string? expectedDescription = null)
    {
        if (s_groupCoalesceBroken || _undoStack.Count == 0 || s_transaction != null) return false;

        var prev = _undoStack[^1];
        if (!prev.IsCoalescable) return false;
        if (prev.Group != s_currentGroup) return false;
        if (expectedDescription != null && prev.Description != expectedDescription) return false;
        if (prev.Records.Count != newRecords.Count) return false;

        // Time-based: only coalesce within the time window
        long now = Environment.TickCount64;
        if (now - prev.Timestamp > CoalesceWindowMs) return false;

        for (int i = 0; i < newRecords.Count; i++)
        {
            if (prev.Records[i] is not PropertyRecord prevPR) return false;
            var newPR = newRecords[i];
            if (prevPR.AfterState == null || newPR.BeforeState == null) return false;

            // Same target? Compare by identifier/AssetGuid or fallback reference
            if (prevPR.ComponentIdentifier != Guid.Empty || newPR.ComponentIdentifier != Guid.Empty)
            {
                if (prevPR.ComponentIdentifier != newPR.ComponentIdentifier) return false;
            }
            else if (prevPR.GameObjectIdentifier != Guid.Empty || newPR.GameObjectIdentifier != Guid.Empty)
            {
                if (prevPR.GameObjectIdentifier != newPR.GameObjectIdentifier) return false;
            }
            else if (prevPR.AssetGuid != Guid.Empty || newPR.AssetGuid != Guid.Empty)
            {
                if (prevPR.AssetGuid != newPR.AssetGuid) return false;
            }
            else
            {
                var prevTarget = prevPR.ResolveTarget();
                var newTarget = newPR.ResolveTarget();
                if (prevTarget == null || newTarget == null || !ReferenceEquals(prevTarget, newTarget)) return false;
            }

            // Continuous edit chain: previous "after" must match new "before"
            if (!prevPR.AfterState.Equals(newPR.BeforeState)) return false;
        }

        // Coalesce: update AfterState and refresh timestamp
        for (int i = 0; i < newRecords.Count; i++)
        {
            var prevPR = (PropertyRecord)prev.Records[i];
            prevPR.AfterState = newRecords[i].AfterState;
            prevPR.RecomputeBytes();
        }
        prev.Timestamp = now;
        prev.RefreshMetadata();
        return true;
    }

    /// <summary>Merge a grouped action step into the previous step when it matches (continuous edits).</summary>
    private static bool TryCoalesceActionGroup(UndoStep step)
    {
        if (s_groupCoalesceBroken || _undoStack.Count == 0 || s_transaction != null) return false;

        var prev = _undoStack[^1];
        if (prev.Group != s_currentGroup) return false;
        if (prev.Description != step.Description) return false;
        if (prev.Records.Count != step.Records.Count) return false;
        if (Environment.TickCount64 - prev.Timestamp > CoalesceWindowMs) return false;

        for (int i = 0; i < prev.Records.Count; i++)
            if (prev.Records[i] is not ActionRecord || step.Records[i] is not ActionRecord) return false;

        // Keep each original undo, adopt the latest redo.
        for (int i = 0; i < prev.Records.Count; i++)
        {
            var prevRec = (ActionRecord)prev.Records[i];
            var nextRec = (ActionRecord)step.Records[i];
            prev.Records[i] = new ActionRecord(prevRec.UndoAction, nextRec.RedoAction, prevRec.AffectsScene, prevRec.GetAffectedScene());
        }
        prev.Timestamp = Environment.TickCount64;
        prev.RefreshMetadata();
        return true;
    }

    private static void PushStep(UndoStep step)
    {
        if (s_transaction != null)
        {
            s_transaction.Records.AddRange(step.Records);
            s_transaction.RefreshMetadata();
            return;
        }

        // Compact the previous top step into lightweight Echo deltas now that a new step is being
        // pushed above it (the old top can never coalesce again).
        if (_undoStack.Count > 0)
            _undoStack[^1].Compact();

        if (!string.IsNullOrEmpty(s_currentGroupName) && step.Group == s_currentGroup && step.Description == "Modify Properties")
            step.Description = s_currentGroupName;

        InvalidateBranchedSavePoints(step);

        _undoStack.Add(step);
        _redoStack.Clear(); // New action invalidates redo stack
        s_groupCoalesceBroken = false;
        TrimStack(_undoStack);
    }

    private static void InvalidateBranchedSavePoints(UndoStep incomingStep)
    {
        if (!incomingStep.AffectsScene) return;
        bool checkedAny = false;
        if (incomingStep.AffectedScenes != null)
        {
            for (int i = 0; i < incomingStep.AffectedScenes.Count; i++)
            {
                if (incomingStep.AffectedScenes[i].TryGetTarget(out var scene) && !scene.IsDisposed)
                {
                    checkedAny = true;
                    if (s_sceneSavePoints.TryGetValue(scene, out var sp) && !sp.Invalidated)
                    {
                        long curTop = GetLatestStepIdAffectingScene(scene);
                        if (curTop < sp.CleanStepId)
                            sp.Invalidated = true;
                    }
                }
            }
        }
        if (!checkedAny && Scene.Current is { IsDisposed: false } active
            && s_sceneSavePoints.TryGetValue(active, out var activeSp) && !activeSp.Invalidated)
        {
            long curTop = GetLatestStepIdAffectingScene(active);
            if (curTop < activeSp.CleanStepId)
                activeSp.Invalidated = true;
        }
    }

    private static void TrimStack(List<UndoStep> stack)
    {
        while (stack.Count > MaxSteps)
            stack.RemoveAt(0);

        if (MaxMemoryBytes > 0)
        {
            long total = CalculateTotalMemoryBytes();
            while (total > MaxMemoryBytes && stack.Count > 1)
            {
                total -= stack[0].EstimatedBytes;
                stack.RemoveAt(0);
            }
        }
    }

    private static long CalculateTotalMemoryBytes()
    {
        long total = 0;
        for (int i = 0; i < _undoStack.Count; i++) total += _undoStack[i].EstimatedBytes;
        for (int i = 0; i < _redoStack.Count; i++) total += _redoStack[i].EstimatedBytes;
        return total;
    }

    // Fields that must never be overwritten by undo they are identity/internal state
    private static readonly HashSet<string> _undoSkipFields = new()
    {
        "_identifier",        // MonoBehaviour identity must be preserved
        "_instanceID",        // EngineObject instance ID
        "_enabledInHierarchy",// Derived state, not user-settable
        "_go",                // GameObject back-reference (not serialized, but just in case)
        "_hasStarted",        // Lifecycle flags
        "_hasBeenEnabled",
        "_executeAlwaysCached",
        "AssetID",            // Asset identity
        "AssetPath",          // Asset path
        "<IsDisposed>k__BackingField", // Disposed state
    };

    /// <summary>
    /// Copy serializable state from an EchoObject onto a live object, preserving its identity and
    /// live reference. Uses <see cref="Serializer.DeserializeInto(EchoObject?, object)"/> for custom
    /// <see cref="ISerializable"/> types (e.g. <see cref="AudioSource"/>, <see cref="AnimationClip"/>,
    /// <see cref="GameObject"/>) whose private backing fields do not carry <c>[SerializeField]</c>.
    /// </summary>
    private static void CopyFieldsFromEcho(object target, Type type, EchoObject echo, IReadOnlySet<string>? fields = null)
    {
        try
        {
            if (target is ISerializable)
            {
                Guid savedCompId = target is MonoBehaviour mb ? mb.Identifier : Guid.Empty;
                Guid savedGoId = target is GameObject go ? go.Identifier : Guid.Empty;
                Guid savedAssetId = target is EngineObject eo ? eo.AssetID : Guid.Empty;
                string savedAssetPath = target is EngineObject eo2 ? eo2.AssetPath : string.Empty;

                Serializer.DeserializeInto(echo, target);

                if (target is MonoBehaviour mbAfter && savedCompId != Guid.Empty && mbAfter.Identifier != savedCompId)
                    mbAfter.Identifier = savedCompId;
                if (target is GameObject goAfter && savedGoId != Guid.Empty && goAfter.Identifier != savedGoId)
                    goAfter.SetIdentifier(savedGoId);
                if (target is EngineObject eoAfter)
                {
                    if (savedAssetId != Guid.Empty) eoAfter.AssetID = savedAssetId;
                    if (!string.IsNullOrEmpty(savedAssetPath)) eoAfter.AssetPath = savedAssetPath;
                    eoAfter.OnValidate();
                }
                return;
            }

            var temp = Serializer.Deserialize(echo, type);
            if (temp == null) return;
            try
            {
                FieldInfo[] cachedFields = GetCachedUndoFields(type);
                for (int i = 0; i < cachedFields.Length; i++)
                {
                    FieldInfo field = cachedFields[i];
                    if (fields != null && !fields.Contains(field.Name)) continue;
                    try
                    {
                        var value = field.GetValue(temp);
                        field.SetValue(target, value);
                    }
                    catch
                    {
                        // Skip fields that fail
                    }
                }
            }
            finally
            {
                if (temp is EngineObject tempEo && !ReferenceEquals(tempEo, target) && !tempEo.IsDisposed)
                    tempEo.Dispose();
            }

            (target as EngineObject)?.OnValidate();
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"Failed to restore object state: {ex.Message}");
        }
    }

    private static FieldInfo[] GetCachedUndoFields(Type type)
    {
        if (s_serializableFieldCache.TryGetValue(type, out FieldInfo[]? cached))
            return cached;

        var list = new List<FieldInfo>();
        var currentType = type;
        while (currentType != null && currentType != typeof(object))
        {
            foreach (var field in currentType.GetFields(
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Instance |
                BindingFlags.DeclaredOnly))
            {
                if (_undoSkipFields.Contains(field.Name)) continue;
                bool shouldSerialize = field.IsPublic || field.GetCustomAttribute<Echo.SerializeFieldAttribute>() != null;
                bool shouldIgnore = field.GetCustomAttribute<Echo.SerializeIgnoreAttribute>() != null
                                 || field.GetCustomAttribute<NonSerializedAttribute>() != null;
                if (!shouldSerialize || shouldIgnore) continue;
                list.Add(field);
            }
            currentType = currentType.BaseType;
        }

        cached = list.ToArray();
        s_serializableFieldCache[type] = cached;
        return cached;
    }

    /// <summary>
    /// Recursively restore identifiers on a deserialized GO tree from the stored EchoObject.
    /// </summary>
    internal static void RestoreIdentifiers(GameObject go, EchoObject serializedGO)
    {
        // Restore GO identifier
        var idStr = serializedGO.Get("Identifier")?.StringValue;
        if (Guid.TryParse(idStr, out var goId))
            go.SetIdentifier(goId);

        // Restore the prefab-source pairing so a restored instance still pairs against its asset
        if (Guid.TryParse(serializedGO.Get("SourceIdentifier")?.StringValue, out var srcId))
            go.SetSourceIdentifier(srcId);

        // Restore component identifiers
        var comps = serializedGO.Get("Components")?.List;
        if (comps != null)
        {
            // Component source pairings travel as a list parallel to Components (written only
            // when at least one pairing exists).
            var compSrcTags = serializedGO.Get("CompSourceIdentifiers")?.List;

            var liveComps = go.GetComponents().ToArray();
            for (int i = 0; i < Math.Min(comps.Count, liveComps.Length); i++)
            {
                var compEcho = comps[i];
                // MonoBehaviour._identifier has [SerializeField] so it's in the EchoObject
                var compIdField = compEcho.Get("_identifier");
                if (compIdField != null)
                {
                    // _identifier is a Guid serialized by Echo may be stored as string or via type wrapper
                    if (Guid.TryParse(compIdField.StringValue, out var compId))
                        liveComps[i].Identifier = compId;
                    else if (compIdField.TryGet("$value", out var innerVal) && Guid.TryParse(innerVal.StringValue, out var compId2))
                        liveComps[i].Identifier = compId2;
                }

                if (compSrcTags != null && i < compSrcTags.Count && Guid.TryParse(compSrcTags[i].StringValue, out var compSrc))
                    liveComps[i].SetSourceIdentifier(compSrc);
            }
        }

        // Recurse children
        var children = serializedGO.Get("Children")?.List;
        if (children != null)
        {
            for (int i = 0; i < Math.Min(children.Count, go.Children.Count); i++)
                RestoreIdentifiers(go.Children[i], children[i]);
        }
    }

    // ================================================================
    //  Identifier-Based Resolution (for undo lambdas)
    // ================================================================

    private static Scene? ResolveScene(Scene? preferred)
        => preferred is { IsDisposed: false, IsLoaded: true } ? preferred : Scene.Current;

    /// <summary>
    /// Find a GameObject by identifier across all currently loaded scenes (including DontDestroyOnLoad).
    /// Returns null if not found. Use this in undo/redo lambdas instead of capturing GO references directly.
    /// </summary>
    public static GameObject? FindGO(Guid identifier)
    {
        for (int i = 0; i < SceneManager.SceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.IsDisposed || !s.IsLoaded) continue;
            GameObject? found = FindGOInScene(s, identifier);
            if (found != null) return found;
        }

        if (SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
        {
            GameObject? found = FindGOInScene(ddol, identifier);
            if (found != null) return found;
        }

        if (Scene.Current is { IsDisposed: false } current && !SceneManager.IsSceneLoaded(current))
            return FindGOInScene(current, identifier);

        return null;
    }

    private static GameObject? FindGOInScene(Scene scene, Guid identifier)
    {
        return scene.FindGameObjectByIdentifierFast(identifier);
    }

    /// <summary>
    /// Find a MonoBehaviour component by identifier across all GOs in all currently loaded scenes.
    /// </summary>
    public static MonoBehaviour? FindComponent(Guid identifier)
    {
        for (int i = 0; i < SceneManager.SceneCount; i++)
        {
            Scene s = SceneManager.GetSceneAt(i);
            if (s.IsDisposed || !s.IsLoaded) continue;
            MonoBehaviour? comp = FindComponentInScene(s, identifier);
            if (comp != null) return comp;
        }

        if (SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false } ddol)
        {
            MonoBehaviour? comp = FindComponentInScene(ddol, identifier);
            if (comp != null) return comp;
        }

        if (Scene.Current is { IsDisposed: false } current && !SceneManager.IsSceneLoaded(current))
            return FindComponentInScene(current, identifier);

        return null;
    }

    private static MonoBehaviour? FindComponentInScene(Scene scene, Guid identifier)
    {
        foreach (var go in scene.AllObjects)
        {
            var comp = go.GetComponentByIdentifier(identifier);
            if (comp != null) return comp;
        }
        return null;
    }

    // Private alias used by PropertyRecord
    private static MonoBehaviour? FindComponentByIdentifier(Guid identifier) => FindComponent(identifier);

    private static GameObject? FindGameObjectByIdentifier(Scene scene, Guid identifier) => FindGOInScene(scene, identifier) ?? FindGO(identifier);
}
