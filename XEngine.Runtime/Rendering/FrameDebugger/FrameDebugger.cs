// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Frame Debugger facade. When enabled, the next full frame is decoded at
/// <see cref="Graphics.Submit"/> into a frozen <see cref="FrameCapture"/>. Closed path is a
/// single boolean check with zero allocation.
///
/// Capture and truncate-replay are scoped: only command buffers submitted inside a
/// <see cref="BeginTargetScope"/> region (game view cameras, game UI, scene view) are recorded
/// and skipped. The editor's own UI always draws fully, so stepping never flickers the window.
/// </summary>
public static class FrameDebugger
{
    private const int ScopeKindCount = 4;

    private static int s_enabled; // 0/1
    private static int s_capturing; // 0/1 — true only during the capture frame
    private static int s_pendingCapture; // capture on next BeginFrame
    private static int s_selectedEvent;
    private static int s_insideFrame; // between BeginFrame and EndFrameAndWait
    private static int s_captureScope; // (int)FrameDebuggerCaptureScope
    private static int s_captureStale; // sticky until Refresh/Enable/Disable
    private static int s_mainThreadId = -1;
    private static FrameCapture? s_lastCapture;
    private static FrameCaptureBuilder? s_builder;
    private static readonly FrameDebuggerSnapshotStore s_snapshots = new();
    private static readonly RenderTexture?[] s_scopeFallbackTargets = new RenderTexture?[ScopeKindCount];
    private static int s_diffPrevEnabled;
    private static int s_capturingPrevSnapshot; // 1 while executing the N-1 snapshot pass
    private static int s_snapshotSuspended;
    private static int s_cachedSelectedEvent = -1;
    private static FrameCapture? s_cachedSelectedCapture;
    private static RenderTexture? s_cachedSelectedRt;
    private static FrameDebuggerScopeKind s_cachedSelectedScope;

    // Truncate-replay counters, one per FrameDebuggerScopeKind. "live" counts leaf GPU ops the
    // backends see this frame; "allowed" is the per-scope prefix length implied by the selected
    // event. Backends run on the render thread, selection changes on the main thread.
    private static readonly int[] s_liveCounters = new int[ScopeKindCount];
    private static readonly int[] s_allowedCounts = new int[ScopeKindCount];

    // Main-thread scope stack (Begin/EndTargetScope + Submit all happen on the main thread;
    // submissions from other threads read scope None by design).
    private static readonly FrameDebuggerScopeKind[] s_scopeStack = new FrameDebuggerScopeKind[16];
    private static int s_scopeDepth;

    [OnAssemblyUnload]
    internal static void OnAssemblyUnloadCleanup()
    {
        Disable();
    }

    /// <summary>When enabled, captures an additional snapshot at <c>SelectedEventIndex - 1</c>
    /// so the preview viewport can compute pixel diffs against the previous event.</summary>
    public static bool DiffPrevEventEnabled
    {
        get => Volatile.Read(ref s_diffPrevEnabled) != 0;
        set
        {
            int next = value ? 1 : 0;
            if (Volatile.Read(ref s_diffPrevEnabled) == next) return;
            Volatile.Write(ref s_diffPrevEnabled, next);
            if (value && IsEnabled && s_lastCapture != null && SelectedEventIndex > 0)
            {
                Volatile.Write(ref s_capturingPrevSnapshot, 1);
                RecomputeAllowedCounts();
            }
            else
            {
                Volatile.Write(ref s_capturingPrevSnapshot, 0);
                RecomputeAllowedCounts();
            }
        }
    }

    /// <summary>True when a 2-phase prev-event snapshot frame is still pending so the editor
    /// should repaint one more frame to settle both current and previous event snapshots.</summary>
    public static bool NeedsFollowUpSnapshotFrame => Volatile.Read(ref s_capturingPrevSnapshot) != 0;

    public static int ActiveSnapshotEventIndex => s_snapshots.CapturedEventIndex;
    public static int ActiveSnapshotColorCount => s_snapshots.ColorAttachmentCount;
    public static bool HasEventDepthSnapshot => s_snapshots.HasDepthSnapshot;

    public static Texture2D? GetEventColorSnapshot(int attachmentIndex = 0) => s_snapshots.GetColorTexture(attachmentIndex);
    public static Texture2D? GetEventDepthSnapshot() => s_snapshots.GetDepthTexture();
    public static Texture2D? GetPrevEventColorSnapshot() => s_snapshots.GetPrevColorTexture();

    /// <summary>Registers the display render target for a rendering scope (e.g. GameView's RT)
    /// so backbuffer-targeted events inside that scope can still be snapshotted before post-scope
    /// restores overwrite the target.</summary>
    public static void RegisterScopeFallbackTarget(FrameDebuggerScopeKind scope, RenderTexture? rt)
    {
        int k = (int)scope;
        if ((uint)k < ScopeKindCount)
            s_scopeFallbackTargets[k] = rt;
    }

    /// <summary>True while the debugger is armed (capture and/or truncate preview).</summary>
    public static bool IsEnabled => Volatile.Read(ref s_enabled) != 0;

    /// <summary>True only while the current frame is being decoded into a capture.</summary>
    public static bool IsCapturing => Volatile.Read(ref s_capturing) != 0;

    /// <summary>True when replay frames no longer match the capture (scene changed) — the tree
    /// and truncation indices may be off until the user refreshes.</summary>
    public static bool IsCaptureStale => Volatile.Read(ref s_captureStale) != 0;

    /// <summary>What gets captured and truncated. Changing it while enabled re-captures.</summary>
    public static FrameDebuggerCaptureScope CaptureScope
    {
        get => (FrameDebuggerCaptureScope)Volatile.Read(ref s_captureScope);
        set
        {
            if (Volatile.Read(ref s_captureScope) == (int)value) return;
            Volatile.Write(ref s_captureScope, (int)value);
            if (IsEnabled)
                Refresh();
        }
    }

    /// <summary>Selected leaf event index for details + truncate preview.</summary>
    public static int SelectedEventIndex
    {
        get => Volatile.Read(ref s_selectedEvent);
        set
        {
            int max = s_lastCapture?.LeafEvents.Count ?? 0;
            int clamped = max <= 0 ? 0 : Math.Clamp(value, 0, max - 1);
            int prev = Volatile.Read(ref s_selectedEvent);
            Volatile.Write(ref s_selectedEvent, clamped);
            if (prev != clamped)
            {
                s_cachedSelectedEvent = -1;
                s_snapshots.Invalidate();
                if (Volatile.Read(ref s_diffPrevEnabled) != 0 && clamped > 0)
                    Volatile.Write(ref s_capturingPrevSnapshot, 1);
                else
                    Volatile.Write(ref s_capturingPrevSnapshot, 0);
            }
            RecomputeAllowedCounts();
        }
    }

    /// <summary>Most recent frozen capture, or null.</summary>
    public static FrameCapture? LastCapture => s_lastCapture;

    /// <summary>Marks subsequent main-thread submissions as belonging to a captured rendering
    /// scope (game view / scene view). Pair with <see cref="EndTargetScope"/> via try/finally.</summary>
    public static void BeginTargetScope(FrameDebuggerScopeKind kind)
    {
        if (s_scopeDepth < s_scopeStack.Length)
            s_scopeStack[s_scopeDepth] = kind;
        s_scopeDepth++;
    }

    public static void EndTargetScope()
    {
        FrameDebuggerScopeKind ending = FrameDebuggerScopeKind.None;
        if (s_scopeDepth > 0)
        {
            int idx = Math.Min(s_scopeDepth, s_scopeStack.Length) - 1;
            ending = s_scopeStack[idx];
            s_scopeDepth--;
        }

        // Capture event-boundary snapshot right before the scope ends and before GameView's
        // FinalFrameRestore or subsequent scopes overwrite the render target.
        if (ending != FrameDebuggerScopeKind.None
            && Volatile.Read(ref s_enabled) != 0
            && Volatile.Read(ref s_capturing) == 0
            && s_scopeDepth == 0
            && !s_snapshots.CapturedThisFrame)
        {
            TryCaptureScopeEndSnapshot(ending);
        }
    }

    /// <summary>Called by <see cref="RenderTexture.ReleaseTemporaryRT"/> before returning a
    /// transient RT to the pool. Snapshots it immediately if it is the selected event's active
    /// target, preventing pool reuse from corrupting the Frame Debugger preview.</summary>
    internal static void TrySnapshotRenderTextureBeforeRelease(RenderTexture rt)
    {
        if (Volatile.Read(ref s_enabled) == 0 || Volatile.Read(ref s_capturing) != 0) return;
        if (s_snapshots.CapturedThisFrame || Volatile.Read(ref s_snapshotSuspended) != 0) return;
        if (s_lastCapture == null) return;

        EnsureSelectedTargetCached();
        if (s_cachedSelectedRt == null || !ReferenceEquals(s_cachedSelectedRt, rt)) return;
        CaptureSnapshotSuspended(rt);
    }

    private static void TryCaptureScopeEndSnapshot(FrameDebuggerScopeKind endingScope)
    {
        if (s_lastCapture == null || Volatile.Read(ref s_snapshotSuspended) != 0) return;
        EnsureSelectedTargetCached();
        if (s_cachedSelectedScope != endingScope) return;

        RenderTexture? rt = s_cachedSelectedRt;
        if (rt == null || rt.IsDisposed)
            rt = s_scopeFallbackTargets[(int)endingScope];
        if (rt == null || rt.IsDisposed) return;

        CaptureSnapshotSuspended(rt);
    }

    private static void CaptureSnapshotSuspended(RenderTexture rt)
    {
        bool isPrev = Volatile.Read(ref s_capturingPrevSnapshot) != 0;
        int targetEvent = isPrev ? Math.Max(0, Volatile.Read(ref s_selectedEvent) - 1) : Volatile.Read(ref s_selectedEvent);

        int savedDepth = s_scopeDepth;
        s_scopeDepth = 0;
        Volatile.Write(ref s_snapshotSuspended, 1);
        try
        {
            s_snapshots.CaptureFrom(rt, targetEvent, isPrev);
        }
        finally
        {
            Volatile.Write(ref s_snapshotSuspended, 0);
            s_scopeDepth = savedDepth;
        }
    }

    private static void EnsureSelectedTargetCached()
    {
        FrameCapture? capture = s_lastCapture;
        int sel = Volatile.Read(ref s_selectedEvent);
        bool isPrev = Volatile.Read(ref s_capturingPrevSnapshot) != 0;
        int effectiveSel = isPrev ? Math.Max(0, sel - 1) : sel;
        if (ReferenceEquals(s_cachedSelectedCapture, capture) && s_cachedSelectedEvent == effectiveSel)
            return;

        s_cachedSelectedCapture = capture;
        s_cachedSelectedEvent = effectiveSel;
        s_cachedSelectedRt = null;
        s_cachedSelectedScope = FrameDebuggerScopeKind.None;

        if (capture == null || capture.LeafEvents.Count == 0) return;
        int clamped = Math.Clamp(effectiveSel, 0, capture.LeafEvents.Count - 1);
        FrameEvent ev = capture.LeafEvents[clamped];
        s_cachedSelectedScope = ev.Scope;

        for (int i = ev.OpIndex; i >= 0; i--)
        {
            CapturedOp op = capture.Ops[i];
            if (op.Opcode is CommandOpcode.SetRenderTarget or CommandOpcode.SetRenderTargets)
            {
                s_cachedSelectedRt = op.RenderTargetTexture;
                break;
            }
        }
    }

    /// <summary>Scope stamped onto a command buffer at submit time. None whenever the debugger
    /// is off, the caller is not the main thread, or the submission is editor chrome.</summary>
    internal static FrameDebuggerScopeKind CurrentSubmitScope
    {
        get
        {
            if (Volatile.Read(ref s_enabled) == 0) return FrameDebuggerScopeKind.None;
            if (Volatile.Read(ref s_snapshotSuspended) != 0) return FrameDebuggerScopeKind.None;
            if (Environment.CurrentManagedThreadId != s_mainThreadId) return FrameDebuggerScopeKind.None;
            int depth = s_scopeDepth;
            if (depth > 0) return s_scopeStack[Math.Min(depth, s_scopeStack.Length) - 1];
            if (Volatile.Read(ref s_captureScope) == (int)FrameDebuggerCaptureScope.FullFrame
                && Volatile.Read(ref s_insideFrame) != 0)
                return FrameDebuggerScopeKind.EditorFrame;
            return FrameDebuggerScopeKind.None;
        }
    }

    /// <summary>Backends call this for each leaf GPU op (Draw/Clear/Blit/…). Returns true to
    /// skip the op. Ops outside a captured scope are never counted and never skipped.</summary>
    public static bool NoteLeafGpuOpAndShouldSkip(FrameDebuggerScopeKind scope)
    {
        if (scope == FrameDebuggerScopeKind.None) return false;
        if (Volatile.Read(ref s_enabled) == 0) return false;
        int k = (int)scope;
        if (Volatile.Read(ref s_capturing) != 0)
        {
            // Capture frame: count but never skip — OnEndFrame cross-checks these totals
            // against the tree so "leaf index == GPU skip index" is verified per backend.
            Interlocked.Increment(ref s_liveCounters[k]);
            return false;
        }
        if (s_lastCapture == null) return false;
        int idx = Interlocked.Increment(ref s_liveCounters[k]) - 1;
        return idx >= Volatile.Read(ref s_allowedCounts[k]);
    }

    public static void Enable()
    {
        PauseGameForCapture();
        Volatile.Write(ref s_enabled, 1);
        Volatile.Write(ref s_pendingCapture, 1);
        Volatile.Write(ref s_captureStale, 0);
    }

    public static void Disable()
    {
        Volatile.Write(ref s_enabled, 0);
        Volatile.Write(ref s_capturing, 0);
        Volatile.Write(ref s_pendingCapture, 0);
        Volatile.Write(ref s_captureStale, 0);
        Volatile.Write(ref s_capturingPrevSnapshot, 0);
        s_builder = null;
        s_lastCapture = null;
        s_cachedSelectedCapture = null;
        s_cachedSelectedRt = null;
        s_cachedSelectedEvent = -1;
        s_snapshots.Dispose();
        Array.Clear(s_scopeFallbackTargets);
        Volatile.Write(ref s_selectedEvent, 0);
        for (int k = 0; k < ScopeKindCount; k++)
        {
            Volatile.Write(ref s_liveCounters[k], 0);
            Volatile.Write(ref s_allowedCounts[k], 0);
        }
    }

    /// <summary>Discard the current capture and grab the next frame.</summary>
    public static void Refresh()
    {
        Volatile.Write(ref s_captureStale, 0);
        if (Volatile.Read(ref s_enabled) == 0)
        {
            Enable();
        }
        else
        {
            PauseGameForCapture();
            Volatile.Write(ref s_pendingCapture, 1);
        }
    }

    /// <summary>Arming the Frame Debugger pauses play mode so the captured
    /// frame stays frozen while stepping events (rendering keeps running; gameplay stops).
    /// Disable does not resume — the user unpauses via the editor.</summary>
    private static void PauseGameForCapture()
    {
        if (Application.IsPlaying && !Application.IsPaused)
            Application.IsPaused = true;
    }

    /// <summary>True when groups/ops should be recorded for the current main-thread region:
    /// capturing, and (in game mode) inside a target scope.</summary>
    private static bool ShouldRecordStructure =>
        Volatile.Read(ref s_capturing) != 0
        && (Volatile.Read(ref s_captureScope) == (int)FrameDebuggerCaptureScope.FullFrame
            || s_scopeDepth > 0);

    public static void BeginGroup(string label)
    {
        if (!ShouldRecordStructure) return;
        s_builder?.BeginGroup(label);
    }

    /// <summary>Camera group: "{PipelineType}.Render: {camera}". Allocating label
    /// builder — only called when capturing (not on the steady-state hot path).</summary>
    public static void BeginCameraGroup(Camera camera, RenderPipeline? pipeline = null)
    {
        if (!ShouldRecordStructure) return;
        string camName = camera.GameObject != null ? camera.GameObject.Name : "Camera";
        string pipelineName = pipeline?.GetType().Name ?? "RenderPipeline";
        s_builder?.BeginGroup(pipelineName + ".Render: " + camName);
    }

    /// <summary>Allocating label builder — only called when capturing.</summary>
    public static void BeginPassGroup(RenderPass pass)
    {
        if (!ShouldRecordStructure) return;
        s_builder?.BeginGroup(pass.ResolveDisplayName());
    }

    public static void EndGroup()
    {
        if (!ShouldRecordStructure) return;
        s_builder?.EndGroup();
    }

    /// <summary>Called from <see cref="Graphics.BeginFrame"/>.</summary>
    internal static void OnBeginFrame()
    {
        s_mainThreadId = Environment.CurrentManagedThreadId;
        Volatile.Write(ref s_insideFrame, 1);
        s_snapshots.CapturedThisFrame = false;
        for (int k = 0; k < ScopeKindCount; k++)
            Volatile.Write(ref s_liveCounters[k], 0);
        if (Volatile.Read(ref s_enabled) == 0) return;
        if (Volatile.Read(ref s_pendingCapture) == 0) return;

        Volatile.Write(ref s_pendingCapture, 0);
        Volatile.Write(ref s_capturing, 1);
        s_snapshots.Invalidate();
        s_cachedSelectedCapture = null;
        s_cachedSelectedEvent = -1;
        s_builder = new FrameCaptureBuilder(CaptureScope);
    }

    /// <summary>Called from <see cref="Graphics.EndFrameAndWait"/> (render thread drained).</summary>
    internal static void OnEndFrame()
    {
        Volatile.Write(ref s_insideFrame, 0);
        if (Volatile.Read(ref s_capturing) != 0)
        {
            FrameCaptureBuilder? builder = s_builder;
            s_builder = null;
            Volatile.Write(ref s_capturing, 0);
            if (builder == null) return;
            FrameCapture capture = builder.Build();
            VerifyCaptureIndexMapping(capture);
            bool isFirstCapture = s_lastCapture == null;
            s_lastCapture = capture;
            s_cachedSelectedCapture = null;
            s_cachedSelectedEvent = -1;
            if (isFirstCapture && Volatile.Read(ref s_selectedEvent) == 0 && capture.LeafEvents.Count > 1)
            {
                int preferred = capture.LeafEvents.Count - 1;
                for (int i = capture.LeafEvents.Count - 1; i >= 0; i--)
                {
                    FrameEventKind k = capture.LeafEvents[i].Kind;
                    if (k is FrameEventKind.Draw or FrameEventKind.DrawInstanced or FrameEventKind.Blit or FrameEventKind.Dispatch)
                    {
                        preferred = i;
                        break;
                    }
                }
                Volatile.Write(ref s_selectedEvent, preferred);
            }
            else if (Volatile.Read(ref s_selectedEvent) >= capture.LeafEvents.Count)
                Volatile.Write(ref s_selectedEvent, Math.Max(0, capture.LeafEvents.Count - 1));
            if (Volatile.Read(ref s_diffPrevEnabled) != 0 && Volatile.Read(ref s_selectedEvent) > 0)
                Volatile.Write(ref s_capturingPrevSnapshot, 1);
            RecomputeAllowedCounts();
            Volatile.Write(ref s_captureStale, 0);
            DrainCompletedGpuTimings(capture);
            return;
        }

        if (s_lastCapture != null && s_lastCapture.TotalGpuTimeMs < 0f)
            DrainCompletedGpuTimings(s_lastCapture);

        // If we just completed the N-1 snapshot replay frame, advance immediately to N for next frame.
        if (Volatile.Read(ref s_capturingPrevSnapshot) != 0 && s_snapshots.CapturedThisFrame)
        {
            Volatile.Write(ref s_capturingPrevSnapshot, 0);
            s_cachedSelectedEvent = -1;
            RecomputeAllowedCounts();
        }

        DetectStaleCapture();
    }

    /// <summary>Decode and attach a submitted command buffer while capturing.</summary>
    internal static void Ingest(CommandBuffer cmd)
    {
        if (Volatile.Read(ref s_capturing) == 0) return;
        if (cmd._fdScopeKind == FrameDebuggerScopeKind.None) return;
        s_builder?.Ingest(cmd);
    }

    /// <summary>Cross-backend invariant: the GPU op count seen by the executing backend during
    /// the capture frame must equal the tree's leaf count per scope, or truncation indices
    /// would land on the wrong op. All-zero live counters (headless / backend without hooks)
    /// means nothing executed — not a mismatch.</summary>
    private static void VerifyCaptureIndexMapping(FrameCapture capture)
    {
        int liveSum = 0;
        for (int k = 0; k < ScopeKindCount; k++)
            liveSum += Volatile.Read(ref s_liveCounters[k]);
        if (liveSum == 0) return;

        for (int k = 0; k < ScopeKindCount; k++)
        {
            int live = Volatile.Read(ref s_liveCounters[k]);
            int tree = k < capture.ScopeLeafTotals.Count ? capture.ScopeLeafTotals[k] : 0;
            if (live != tree)
            {
                capture.IndexMappingReliable = false;
                Debug.LogWarning(
                    $"FrameDebugger: capture index mismatch for scope {(FrameDebuggerScopeKind)k}: " +
                    $"backend executed {live} leaf ops but the tree recorded {tree}. " +
                    "Truncate preview may skip the wrong ops.");
            }
        }
    }

    /// <summary>Replay frames whose per-scope op counts differ from the capture mean the frame
    /// content changed (moving scene, resized view). A scope that did not render at all (0)
    /// is fine — e.g. a hidden scene view.</summary>
    private static void DetectStaleCapture()
    {
        if (Volatile.Read(ref s_enabled) == 0) return;
        FrameCapture? capture = s_lastCapture;
        if (capture == null) return;

        for (int k = 0; k < ScopeKindCount; k++)
        {
            int live = Volatile.Read(ref s_liveCounters[k]);
            if (live == 0) continue;
            int total = k < capture.ScopeLeafTotals.Count ? capture.ScopeLeafTotals[k] : 0;
            if (live != total)
            {
                Volatile.Write(ref s_captureStale, 1);
                return;
            }
        }
    }

    /// <summary>Per-scope allowed prefix implied by the selected event: how many leaf ops of
    /// each scope fall in the global leaf range [0..selected]. A scope with no events in the
    /// capture at all is left untouched (allowed = MaxValue) — e.g. a scene view that starts
    /// repainting after the capture must render normally, not go black.</summary>
    private static void RecomputeAllowedCounts()
    {
        FrameCapture? capture = s_lastCapture;
        Span<int> counts = stackalloc int[ScopeKindCount];
        counts.Clear();
        if (capture != null)
        {
            int sel = Volatile.Read(ref s_selectedEvent);
            if (Volatile.Read(ref s_capturingPrevSnapshot) != 0 && sel > 0)
                sel--;
            IReadOnlyList<FrameEvent> leaves = capture.LeafEvents;
            for (int i = 0; i <= sel && i < leaves.Count; i++)
                counts[(int)leaves[i].Scope]++;
        }
        for (int k = 0; k < ScopeKindCount; k++)
        {
            bool scopeInCapture = capture != null
                && k < capture.ScopeLeafTotals.Count
                && capture.ScopeLeafTotals[k] > 0;
            Volatile.Write(ref s_allowedCounts[k], scopeInCapture ? counts[k] : int.MaxValue);
        }
    }

    /// <summary>Record draw identity while capturing (sidecar anchored at the current stream
    /// offset, not an opcode). Call immediately before encoding the draw.</summary>
    internal static void RecordDrawAnnotation(
        CommandBuffer cmd, Mesh? mesh, Material material, int passIndex,
        string? objectName = null,
        string? batchKind = null,
        string? batchBreakReason = null,
        int subMeshIndex = -1,
        Guid gameObjectId = default)
    {
        if (Volatile.Read(ref s_capturing) == 0) return;
        cmd.AddDrawAnnotation(CreateAnnotation(mesh, material, passIndex, objectName, batchKind, batchBreakReason, subMeshIndex, gameObjectId));
    }

    internal static DrawAnnotation CreateAnnotation(
        Mesh? mesh, Material material, int passIndex,
        string? objectName = null,
        string? batchKind = null,
        string? batchBreakReason = null,
        int subMeshIndex = -1,
        Guid gameObjectId = default)
    {
        string[] keywords = SnapshotKeywords(material);
        string[] globalKeywords = Shader.GlobalEnabledKeywordsSnapshot;
        string passName = "";
        try
        {
            var pass = material.Shader?.GetPass(passIndex);
            passName = pass?.Name ?? "";
        }
        catch
        {
            // ignore
        }

        int vertexCount = 0;
        int triCount = 0;
        string layout = "";
        if (mesh != null && !mesh.IsDisposed)
        {
            vertexCount = mesh.VertexCount;
            int idxCount = subMeshIndex >= 0 && subMeshIndex < mesh.SubMeshCount
                ? mesh.GetSubMesh(subMeshIndex).IndexCount
                : mesh.IndexCount;
            triCount = idxCount / 3;
            layout = BuildVertexLayoutSummary(mesh);
        }

        return new DrawAnnotation
        {
            MeshName = mesh?.Name ?? "",
            MaterialName = material.Name ?? "",
            ShaderName = material.Shader?.Name ?? "",
            PassName = passName,
            PassIndex = passIndex,
            Keywords = keywords,
            GlobalKeywords = globalKeywords,
            ObjectName = objectName ?? "",
            BatchKind = batchKind ?? "",
            BatchBreakReason = batchBreakReason ?? "",
            SubMeshIndex = subMeshIndex,
            VertexCount = vertexCount,
            TriangleCount = triCount,
            VertexLayout = layout,
            MeshAssetId = mesh != null && !mesh.IsDisposed ? mesh.AssetID : Guid.Empty,
            MaterialAssetId = material != null && !material.IsDisposed ? material.AssetID : Guid.Empty,
            ShaderAssetId = material?.Shader != null && !material.Shader.IsDisposed ? material.Shader.AssetID : Guid.Empty,
            GameObjectId = gameObjectId,
            Mesh = new AssetRef<Mesh>(mesh),
        };
    }

    private static string BuildVertexLayoutSummary(Mesh mesh)
    {
        var parts = new List<string>(8) { "Pos" };
        if (mesh.HasNormals) parts.Add("Normal");
        if (mesh.HasTangents) parts.Add("Tangent");
        if (mesh.HasUV) parts.Add("UV0");
        if (mesh.HasUV2) parts.Add("UV1");
        if (mesh.HasUV3) parts.Add("UV2");
        if (mesh.HasUV4) parts.Add("UV3");
        if (mesh.HasColors || mesh.HasColors32) parts.Add("Color");
        if (mesh.HasBoneIndices && mesh.HasBoneWeights) parts.Add("Skin");
        if (mesh.HasBlendShapes) parts.Add("BlendShapes");
        return string.Join(", ", parts);
    }

    internal static void DrainCompletedGpuTimings(FrameCapture capture)
    {
        var device = Graphics.BackendDevice;
        if (device == null || !device.SupportsGpuCommandTimings) return;

        bool anyNew = false;
        while (device.TryDequeueGpuCommandTiming(out var timing))
        {
            if (string.IsNullOrEmpty(timing.Name) || timing.DurationMs < 0f || !float.IsFinite(timing.DurationMs))
                continue;
            capture.CommandBufferGpuTimings.TryGetValue(timing.Name, out float prev);
            capture.CommandBufferGpuTimings[timing.Name] = prev + timing.DurationMs;
            anyNew = true;
        }
        if (!anyNew) return;

        ApplyGpuTimingsToTree(capture);
    }

    internal static void ApplyGpuTimingsToTree(FrameCapture capture)
    {
        if (capture.CommandBufferGpuTimings.Count == 0) return;

        // Assign per-CB timing to matching group nodes and roll up to ancestors.
        float total = RollupNodeGpuTiming(capture.Root, capture.CommandBufferGpuTimings);
        capture.TotalGpuTimeMs = total >= 0f ? total : -1f;

        // Stamp leaf events with their owning CB timing when they are the sole draw or share CB timing.
        var leafCountsByCb = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < capture.LeafEvents.Count; i++)
        {
            string? cb = capture.LeafEvents[i].CommandBufferName;
            if (string.IsNullOrEmpty(cb)) continue;
            leafCountsByCb.TryGetValue(cb, out int c);
            leafCountsByCb[cb] = c + 1;
        }
        for (int i = 0; i < capture.LeafEvents.Count; i++)
        {
            FrameEvent ev = capture.LeafEvents[i];
            if (!string.IsNullOrEmpty(ev.CommandBufferName)
                && capture.CommandBufferGpuTimings.TryGetValue(ev.CommandBufferName, out float cbMs))
            {
                ev.GpuTimeMs = cbMs;
            }
        }
    }

    private static float RollupNodeGpuTiming(FrameEventNode node, Dictionary<string, float> cbTimings)
    {
        if (node.LeafEventIndex.HasValue)
            return -1f;

        float childSum = 0f;
        bool anyChild = false;
        for (int i = 0; i < node.Children.Count; i++)
        {
            float c = RollupNodeGpuTiming(node.Children[i], cbTimings);
            if (c >= 0f)
            {
                childSum += c;
                anyChild = true;
            }
        }

        if (cbTimings.TryGetValue(node.Label, out float directMs))
        {
            node.GpuTimeMs = directMs;
            return directMs;
        }

        if (anyChild)
        {
            node.GpuTimeMs = childSum;
            return childSum;
        }

        return -1f;
    }

    private static string[] SnapshotKeywords(Material material)
    {
        Dictionary<string, bool>? dict = material._localKeywords;
        if (dict == null || dict.Count == 0)
            return [];
        var list = new List<string>(dict.Count);
        foreach (KeyValuePair<string, bool> kv in dict)
        {
            if (kv.Value)
                list.Add(kv.Key);
        }
        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }
}

/// <summary>Builds a <see cref="FrameCapture"/> during one frame.</summary>
internal sealed class FrameCaptureBuilder
{
    private readonly FrameEventNode _root = new() { Label = "Frame Overview" };
    private readonly Stack<FrameEventNode> _groupStack = new();
    private readonly List<FrameEvent> _leaves = new();
    private readonly List<CapturedOp> _ops = new();
    private readonly List<PropertyState> _owned = new();
    private readonly List<CapturedRenderTarget> _renderTargets = new();
    private readonly HashSet<string> _renderTargetNames = new(StringComparer.Ordinal);
    private readonly int[] _scopeLeafTotals = new int[4];
    private readonly FrameDebuggerCaptureScope _captureScope;
    private int _drawCount;

    public FrameCaptureBuilder(FrameDebuggerCaptureScope captureScope)
    {
        _captureScope = captureScope;
        _groupStack.Push(_root);
    }

    public void BeginGroup(string label)
    {
        var node = new FrameEventNode { Label = label ?? "" };
        Current.Children.Add(node);
        _groupStack.Push(node);
    }

    public void EndGroup()
    {
        if (_groupStack.Count <= 1) return;
        FrameEventNode node = _groupStack.Pop();
        node.Badge = CountDraws(node);
    }

    public void Ingest(CommandBuffer cmd)
    {
        string cbName = cmd.Name ?? "(unnamed)";
        FrameDebuggerScopeKind scope = cmd._fdScopeKind;
        // A CB named after its enclosing group (pass "ColorPass" submits CB "ColorPass")
        // would duplicate the row, so only a single level is shown.
        bool ownGroup = !string.Equals(Current.Label, cbName, StringComparison.Ordinal);
        if (ownGroup)
            BeginGroup(cbName);
        int startOp = _ops.Count;
        CommandBufferDecoder.Decode(cmd, cbName, cmd.DrawAnnotations, _ops, _owned);
        int sampleDepthPushed = 0;
        bool skippedOuterSample = false;
        for (int i = startOp; i < _ops.Count; i++)
        {
            CapturedOp op = _ops[i];
            if (op.Opcode == CommandOpcode.BeginSample)
            {
                // CommandBuffer construction auto-emits BeginSample(cbName) and Submit closes it;
                // skip that outer duplicate so inner user/pass BeginSample pairs form crisp groups.
                if (i == startOp && string.Equals(op.Label, cbName, StringComparison.Ordinal))
                {
                    skippedOuterSample = true;
                    continue;
                }
                BeginGroup(string.IsNullOrEmpty(op.Label) ? "Sample" : op.Label);
                sampleDepthPushed++;
                continue;
            }
            if (op.Opcode == CommandOpcode.EndSample)
            {
                if (sampleDepthPushed > 0)
                {
                    EndGroup();
                    sampleDepthPushed--;
                }
                else if (skippedOuterSample)
                {
                    skippedOuterSample = false;
                }
                continue;
            }
            if (op.RenderTarget is { IsBackbuffer: false } rtInfo && _renderTargetNames.Add(rtInfo.Name))
                _renderTargets.Add(new CapturedRenderTarget { Info = rtInfo, Texture = op.RenderTargetTexture });
            if (!op.ShowInTree) continue;
            bool isDraw = op.VisibleKind is FrameEventKind.Draw or FrameEventKind.DrawInstanced;
            // Leaf label: "Draw Mesh <mesh>" when the recorder annotated identity,
            // raw GPU op label otherwise.
            if (isDraw && op.Annotation != null && !string.IsNullOrEmpty(op.Annotation.MeshName))
            {
                op.Label = op.VisibleKind == FrameEventKind.DrawInstanced
                    ? $"Draw Mesh {op.Annotation.MeshName} (instanced)"
                    : $"Draw Mesh {op.Annotation.MeshName}";
                if (!string.IsNullOrEmpty(op.Annotation.ObjectName)
                    && op.Annotation.ObjectName.StartsWith("StaticBatch[", StringComparison.Ordinal))
                    op.Label += " [" + op.Annotation.ObjectName + "]";
            }
            var leaf = new FrameEvent
            {
                Index = _leaves.Count,
                OpIndex = i,
                Kind = op.VisibleKind,
                Label = op.Label,
                CommandBufferName = cbName,
                Annotation = op.Annotation,
                Scope = scope,
            };
            _leaves.Add(leaf);
            _scopeLeafTotals[(int)scope]++;
            Current.Children.Add(new FrameEventNode
            {
                Label = leaf.Label,
                LeafEventIndex = leaf.Index,
                Badge = isDraw ? 1 : 0,
            });
            if (isDraw)
                _drawCount++;
        }
        while (sampleDepthPushed > 0)
        {
            EndGroup();
            sampleDepthPushed--;
        }
        if (ownGroup)
            EndGroup();
    }

    public FrameCapture Build()
    {
        while (_groupStack.Count > 1)
            EndGroup();
        _root.Badge = CountDraws(_root);
        return new FrameCapture
        {
            CapturedAt = DateTime.UtcNow,
            Root = _root,
            LeafEvents = _leaves,
            Ops = _ops,
            DrawCount = _drawCount,
            OwnedPropertyStates = _owned,
            CaptureScope = _captureScope,
            ScopeLeafTotals = _scopeLeafTotals,
            RenderTargets = _renderTargets,
        };
    }

    private FrameEventNode Current => _groupStack.Peek();

    private static int CountDraws(FrameEventNode node)
    {
        if (node.LeafEventIndex.HasValue)
            return node.Badge;
        int sum = 0;
        for (int i = 0; i < node.Children.Count; i++)
            sum += CountDraws(node.Children[i]);
        node.Badge = sum;
        return sum;
    }
}
