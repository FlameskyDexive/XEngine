// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using Process = System.Diagnostics.Process;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ModelContextProtocol.Server;
using XEngine.Async;
using XEngine.Ai.Server;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Packaging;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>
/// ★ Layer 2 (B3-cont) — Editor-side runtime MCP tools that reach LIVE engine state. Each hops onto
/// the main loop via <see cref="MainThreadDispatcher"/> (so Scene/GameObject/Application are touched
/// safely) and returns structured results. These are discovered by <c>AiServerHost</c> via the extra-
/// assembly scan registered at editor startup.
///
/// <para>Tools: <c>runtime_state</c> (current scene + playmode), <c>runtime_logs</c> (recent
/// Debug.OnLog entries), <c>runtime_playmode</c> (enter/exit), <c>runtime_live_scene</c> (the live
/// hierarchy of the currently-loaded scene).</para>
/// </summary>
[McpServerToolType]
public static partial class EditorRuntimeTools
{
    private const int MaxLogBuffer = 512;
    private static readonly ConcurrentQueue<LogEntry> _logBuffer = new();
    private static bool _subscribed;

    /// <summary>Subscribe to Debug.OnLog the first time any logs tool is used (idempotent).
    /// The <c>runtime_logs</c> tool reads from <see cref="Core.EditorLog"/>'s ring buffer (which
    /// is subscribed from editor start), not this queue — this is only a fallback for the case
    /// where EditorLog.Initialize was never called (e.g., a unit test host).</summary>
    private static void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        Debug.OnLog += (msg, stack, severity) =>
        {
            string? trace = stack is { StackFrames.Length: > 0 }
                ? string.Join("\n", stack.StackFrames.Select(f => $"  at {f.Method ?? "?"} ({f.FileName}:{f.Line})"))
                : null;
            _logBuffer.Enqueue(new LogEntry(severity.ToString(), msg, trace, System.DateTimeOffset.UtcNow));
            while (_logBuffer.Count > MaxLogBuffer && _logBuffer.TryDequeue(out _)) { }
        };
    }

    [McpServerTool(Name = "runtime_state", UseStructuredContent = true)]
    [Description("Live editor state: current scene name/path, playmode, object count, plus editor busy state (project open in progress, script compiling, asset batch importing, and the running background tasks with progress). Reaches the running engine via the in-process server.")]
    public static Task<RuntimeState> GetState(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var scene = Scene.Current;

            // Busy snapshot for agents: wait/poll instead of firing tool calls into a moving editor.
            var snapshot = Core.Progress.EditorProgress.Snapshot();
            var tasks = new RuntimeTaskView[snapshot.Tasks.Length];
            for (int i = 0; i < snapshot.Tasks.Length; i++)
            {
                var t = snapshot.Tasks[i];
                tasks[i] = new RuntimeTaskView(t.Title, t.Detail, t.Current, t.Total,
                    t.Kind.ToString(), t.ElapsedMs);
            }

            return new RuntimeState(
                scene?.Name ?? "(none)",
                EditorSceneManager.CurrentScenePath,
                Application.IsPlaying,
                scene?.AllObjects.Count() ?? 0,
                EditorAssetBackend.Instance is { IsInitializing: true },
                Projects.Scripting.ScriptAssemblyManager.IsCompiling,
                Projects.Scripting.ScriptAssemblyManager.IsStartupLoadInProgress,
                tasks);
        });

    [McpServerTool(Name = "runtime_logs", UseStructuredContent = true)]
    [Description("Recent runtime logs from the live editor's persistent log (Editor.log). Newest first. Also readable offline at {project}/Logs/Editor.log after a crash.")]
    public static Task<LogsPage> GetLogs(
        MainThreadDispatcher dispatcher,
        [Description("Max entries to return, 1-200.")] int limit = 50,
        [Description("Optional minimum severity (Success/Normal/Warning/Error/Exception).")] string? minimumSeverity = null)
    {
        // Read from EditorLog's ring buffer (subscribed from editor start, so startup logs are
        // captured). Falls back to the lazy local queue if EditorLog wasn't initialized.
        var (returned, total, entries) = Core.EditorLog.GetRecentEntries(
            System.Math.Clamp(limit, 1, 200), minimumSeverity);
        if (returned > 0 || total > 0)
        {
            var page = new LogEntry[returned];
            for (int i = 0; i < returned; i++)
                page[i] = new LogEntry(entries[i].Severity.ToString(), entries[i].Message,
                    entries[i].StackTrace, entries[i].TimestampUtc);
            return Task.FromResult(new LogsPage(returned, total, page));
        }

        // Fallback: the lazy local buffer (pre-EditorLog path, e.g. unit test host).
        EnsureSubscribed();
        return dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var all = _logBuffer.ToArray();
            System.Array.Reverse(all); // newest first
            if (!string.IsNullOrEmpty(minimumSeverity))
                all = System.Array.FindAll(all, e => SeverityRank(e.Severity) >= SeverityRank(minimumSeverity!));
            var page = all.Take(System.Math.Clamp(limit, 1, 200)).ToArray();
            return new LogsPage(page.Length, _logBuffer.Count, page);
        });
    }

    [McpServerTool(Name = "runtime_playmode", UseStructuredContent = true)]
    [Description("Enter or exit playmode on the live editor. action = 'enter' | 'exit'.")]
    public static Task<PlaymodeResult> SetPlaymode(
        MainThreadDispatcher dispatcher,
        [Description("'enter' or 'exit'.")] string action)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            if (Application.IsHeadless)
            {
                try
                {
                    if (action == "enter") HeadlessEditor.Session.Play();
                    else if (action == "exit") HeadlessEditor.Session.Stop();
                    else return new PlaymodeResult(false, Application.IsPlaying, "Use 'enter' or 'exit'.");
                    return new PlaymodeResult(true, Application.IsPlaying, null);
                }
                catch (Exception ex)
                {
                    Debug.LogError("Headless Play transition failed: " + ex);
                    return new PlaymodeResult(false, Application.IsPlaying, ex.Message);
                }
            }
            var app = EditorApplication.Instance;
            if (app is null) return new PlaymodeResult(false, Application.IsPlaying, "EditorApplication instance not available.");
            if (action == "enter") { if (!Application.IsPlaying) app.EnterAgentPlayMode(); }
            else if (action == "exit") { if (Application.IsPlaying) app.ExitPlayMode(); }
            else return new PlaymodeResult(false, Application.IsPlaying, $"Unknown action '{action}'. Use 'enter' or 'exit'.");
            bool ok = Application.IsPlaying == (action == "enter");
            return new PlaymodeResult(ok, Application.IsPlaying, ok ? null : "Play mode did not change. Check editor logs.");
        });

    [McpServerTool(Name = "runtime_input", UseStructuredContent = true)]
    [Description("Inject gameplay input in Play Mode. Mouse coordinates are GameView pixels. Reset after automation. Physical key or mouse presses and exiting Play Mode clear injected input.")]
    public static Task<RuntimeInputResult> Input(
        MainThreadDispatcher dispatcher,
        [Description("press | release | tap | mouse | reset")] string action,
        [Description("KeyCode name, for example W or Space.")] string? key = null,
        [Description("Mouse button index, 0 = left.")] int mouseButton = -1,
        [Description("Gamepad button name.")] string? gamepadButton = null,
        [Description("Gamepad index.")] int gamepadIndex = 0,
        [Description("Axis index.")] int axis = -1,
        [Description("Axis X value.")] float x = 0,
        [Description("Axis Y value.")] float y = 0,
        [Description("Trigger value.")] float value = 0,
        // Nullable rather than float.NaN: a tool's default values go into its JSON schema, which cannot
        // hold NaN, and the one tool that cannot be described keeps the whole server from starting.
        [Description("Mouse X position for action=mouse.")] float? mouseX = null,
        [Description("Mouse Y position for action=mouse.")] float? mouseY = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            string normalized = (action ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized == "reset")
            {
                InputInjector.Reset();
                return new RuntimeInputResult(true, normalized, null);
            }

            if (!Application.IsPlaying)
                return new RuntimeInputResult(false, normalized, "Enter Play Mode before injecting gameplay input.");

            if (key is not null)
            {
                if (!Enum.TryParse(key, true, out KeyCode parsedKey))
                    return new RuntimeInputResult(false, normalized, $"Unknown key '{key}'.");
                if (normalized == "press") InputInjector.Press(parsedKey);
                else if (normalized == "release") InputInjector.Release(parsedKey);
                else if (normalized == "tap") InputInjector.Tap(parsedKey);
                else return new RuntimeInputResult(false, normalized, "Keyboard action must be press, release or tap.");
                return new RuntimeInputResult(true, normalized, null);
            }

            if (mouseButton >= 0 && normalized is "press" or "release")
            {
                InputInjector.SetMouseButton(mouseButton, normalized == "press");
                return new RuntimeInputResult(true, normalized, null);
            }

            if (normalized is "mouse" or "mousemove" or "mouse-position"
                && (mouseX is not null || mouseY is not null))
            {
                InputInjector.SetMousePosition(new Int2(
                    (int)MathF.Round(mouseX ?? 0),
                    (int)MathF.Round(mouseY ?? 0)));
                return new RuntimeInputResult(true, normalized, null);
            }

            if (gamepadButton is not null && normalized is "press" or "release")
            {
                if (!Enum.TryParse(gamepadButton, true, out GamepadButton parsedButton))
                    return new RuntimeInputResult(false, normalized, $"Unknown gamepad button '{gamepadButton}'.");
                InputInjector.SetGamepadButton(gamepadIndex, parsedButton, normalized == "press");
                return new RuntimeInputResult(true, normalized, null);
            }

            if (axis >= 0)
            {
                InputInjector.SetGamepadAxis(gamepadIndex, axis, new Float2(x, y));
                if (value != 0) InputInjector.SetGamepadTrigger(gamepadIndex, axis, value);
                return new RuntimeInputResult(true, normalized, null);
            }

            return new RuntimeInputResult(false, normalized, "Input event is missing a key, mouseButton, gamepadButton or axis.");
        });

    [McpServerTool(Name = "runtime_wait", UseStructuredContent = true)]
    [Description("Wait for live editor frames or realtime seconds before the next runtime assertion or capture.")]
    public static async Task<RuntimeWaitResult> Wait(
        [Description("Number of Update frames to wait.")] int frames = 1,
        [Description("Realtime seconds to wait.")] double seconds = 0)
    {
        int count = Math.Clamp(frames, 0, 10000);
        for (int i = 0; i < count; i++)
            await XTask.Yield(FrameTiming.Update);
        if (seconds > 0)
            await XTask.Delay(TimeSpan.FromSeconds(seconds), DelayType.Realtime);
        return new RuntimeWaitResult(true, count, seconds, null);
    }

    [McpServerTool(Name = "runtime_assert", UseStructuredContent = true)]
    [Description("Assert live runtime state. kind=playing|scene|object-count|no-errors|log-contains.")]
    public static Task<RuntimeAssertionResult> Assert(
        MainThreadDispatcher dispatcher,
        [Description("playing | scene | object-count | no-errors | log-contains")] string kind,
        [Description("Expected scene name/path or log text.")] string? expected = null,
        [Description("Minimum object count for kind=object-count.")] int minimum = 0)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            string normalized = (kind ?? string.Empty).Trim().ToLowerInvariant();
            Scene? scene = Scene.Current;
            switch (normalized)
            {
                case "playing":
                    return new RuntimeAssertionResult(Application.IsPlaying == (expected is null || bool.Parse(expected)), normalized,
                        Application.IsPlaying.ToString(), expected ?? "true", null);
                case "scene":
                    string actualScene = scene?.Name ?? "(none)";
                    bool scenePass = expected is null || actualScene.Contains(expected, StringComparison.OrdinalIgnoreCase)
                        || EditorSceneManager.CurrentScenePath.Contains(expected, StringComparison.OrdinalIgnoreCase);
                    return new RuntimeAssertionResult(scenePass, normalized, actualScene, expected ?? "any", null);
                case "object-count":
                    int count = scene?.AllObjects.Count() ?? 0;
                    return new RuntimeAssertionResult(count >= minimum, normalized, count.ToString(), $">={minimum}", null);
                case "no-errors":
                    var (_, _, entries) = Core.EditorLog.GetRecentEntries(200, "Error");
                    var (_, _, exceptionEntries) = Core.EditorLog.GetRecentEntries(200, "Exception");
                    int errors = entries.Length + exceptionEntries.Length;
                    return new RuntimeAssertionResult(errors == 0, normalized, errors.ToString(), "0", null);
                case "log-contains":
                    if (string.IsNullOrWhiteSpace(expected))
                        return new RuntimeAssertionResult(false, normalized, "", "text", "expected is required");
                    var (_, _, recent) = Core.EditorLog.GetRecentEntries(200, null);
                    bool found = recent.Any(e => e.Message.Contains(expected, StringComparison.OrdinalIgnoreCase));
                    return new RuntimeAssertionResult(found, normalized, found ? "found" : "missing", expected, null);
                default:
                    return new RuntimeAssertionResult(false, normalized, "", "supported assertion", $"Unknown assertion kind '{kind}'.");
            }
        });

    [McpServerTool(Name = "runtime_capture", UseStructuredContent = true)]
    [Description("Capture a sequence of live GameView frames as PNGs. Use runtime_input and runtime_wait to drive the scene before capture.")]
    public static async Task<RuntimeCaptureResult> Capture(
        MainThreadDispatcher dispatcher,
        [Description("Number of frames to capture.")] int frames = 1)
    {
        int count = Math.Clamp(frames, 1, 120);
        var paths = new List<string>(count);
        int width = 0;
        int height = 0;
        for (int i = 0; i < count; i++)
        {
            ScreenshotResult result = await Screenshot(dispatcher);
            if (result.Error is not null)
                return new RuntimeCaptureResult(false, paths, result.Error, paths.Count, width, height,
                    paths.Count == 0 ? null : HashFile(paths[0]),
                    paths.Count == 0 ? null : HashFile(paths[^1]));
            if (result.Path is not null) paths.Add(result.Path);
            width = result.Width;
            height = result.Height;
            if (i + 1 < count) await XTask.Yield(FrameTiming.Update);
        }
        return new RuntimeCaptureResult(true, paths, null, paths.Count, width, height,
            paths.Count == 0 ? null : HashFile(paths[0]),
            paths.Count == 0 ? null : HashFile(paths[^1]));
    }

    private static string HashFile(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [McpServerTool(Name = "runtime_live_scene", UseStructuredContent = true)]
    [Description("The live hierarchy of the currently-loaded scene (root objects + children), read from the running engine.")]
    public static Task<LiveScene> GetLiveScene(
        MainThreadDispatcher dispatcher,
        [Description("Max objects to return, 1-500.")] int limit = 100)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var scene = Scene.Current;
            if (scene is null) return new LiveScene("(none)", 0, System.Array.Empty<LiveObject>());
            var roots = scene.RootObjects
                .Take(System.Math.Clamp(limit, 1, 500))
                .Select(go => new LiveObject(go.Identifier.ToString(), go.Name, go.ChildCount, go.Tag ?? "", go.LayerIndex))
                .ToArray();
            return new LiveScene(scene.Name ?? "(unnamed)", scene.AllObjects.Count(), roots);
        });

    [McpServerTool(Name = "runtime_stats", UseStructuredContent = true)]
    [Description("Live rendering/performance counters from the running engine: draw calls, triangles, CPU pass timings (ms), render-thread wait proxy, lights, shadows, image effects, plus the last 120 frame times. GPU execution time is reported only when backend timestamp queries are available.")]
    public static Task<RenderStatsSnapshot> GetStats(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var f = RenderStats.Last;
            // Surface metrics are sampled through the same bounded profiler path used by the
            // Profiler panel, keeping MCP captures aligned with editor-visible diagnostics.
            EditorSurfaceSample surface = EditorProfiler.SampleNow().Surface;
            XEngine.Editor.GUI.Panels.GameViewDisplayDiagnostics gameView =
                XEngine.Editor.GUI.Panels.GameViewPanel.ActiveInstance?.GetDisplayDiagnostics()
                ?? default;
            long managedMemoryBytes = GC.GetTotalMemory(forceFullCollection: false);
            long privateMemoryBytes;
            using (Process process = Process.GetCurrentProcess())
                privateMemoryBytes = process.PrivateMemorySize64;
            var history = RenderStats.FrameTimeHistory;
            // Copy the ring buffer in chronological order (oldest-first) for the agent.
            int idx = RenderStats.FrameTimeIndex;
            var ordered = new float[history.Length];
            for (int i = 0; i < history.Length; i++)
            {
                ordered[i] = history[(idx + i) % history.Length];
            }
            double cpuP50 = Percentile(ordered, 0.50);
            double cpuP95 = Percentile(ordered, 0.95);

            return new RenderStatsSnapshot(
                FrameTimeMs: f.FrameTimeMs, ColorPassMs: f.ColorPassMs, ShadowPassMs: f.ShadowPassMs, PostFxMs: f.PostFxMs,
                GpuWaitMs: Graphics.LastFrameWaitMs,
                DrawCalls: f.DrawCalls, InstancedDrawCalls: f.InstancedDrawCalls, Batches: f.Batches,
                Triangles: f.Triangles, Vertices: f.Vertices,
                RenderablesCollected: f.RenderablesCollected, RenderablesCulled: f.RenderablesCulled, RenderablesDrawn: f.RenderablesDrawn,
                LodRenderersHidden: f.LodRenderersHidden,
                Cameras: f.Cameras,
                Lights: f.Lights, DirectionalLights: f.DirectionalLights, PointLights: f.PointLights, SpotLights: f.SpotLights,
                ShadowDrawCalls: f.ShadowDrawCalls, ShadowTriangles: f.ShadowTriangles, ShadowPasses: f.ShadowPasses, ShadowCasters: f.ShadowCasters,
                ShadowPassesCached: f.ShadowPassesCached,
                ImageEffects: f.ImageEffects, ImageEffectPasses: f.ImageEffectPasses,
                CommandBufferSubmissions: f.CommandBufferSubmissions,
                ColorPassSubmissions: f.ColorPassSubmissions,
                ShadowPassSubmissions: f.ShadowPassSubmissions,
                PostFxSubmissions: f.PostFxSubmissions,
                FinalPassSubmissions: f.FinalPassSubmissions,
                UiSubmissions: f.UiSubmissions,
                ClearOperations: f.ClearOperations,
                BlitOperations: f.BlitOperations,
                BlitPixels: f.BlitPixels,
                TransientRenderTargetBytes: f.TransientRenderTargetBytes,
                PrepassSubmissions: f.PrepassSubmissions,
                PrepassSkipped: f.PrepassSkipped,
                RecentFrameTimesMs: ordered,
                BackendName: Graphics.Device?.Capabilities.BackendName ?? "No device",
                GpuTimestampQueriesSupported: Graphics.Device?.Capabilities.SupportsTimestampQueries == true,
                HardwareTimestampQueriesSupported: Graphics.Device?.Capabilities.HardwareSupportsTimestampQueries == true,
                GpuFrameTimeMs: Graphics.LastGpuTimestampFrame?.DurationMs,
                GpuFrameId: Graphics.LastGpuTimestampFrame?.FrameId,
                SurfaceWidth: surface.Width,
                SurfaceHeight: surface.Height,
                DirtyReason: surface.DirtyReason.ToString(),
                SchedulerState: surface.SchedulerState.ToString(),
                UiDrawCalls: surface.UiDrawCalls,
                UiRenderTargetBytes: surface.UiRenderTargetBytes,
                PresentCount: surface.PresentCount,
                PresentWaitMs: surface.PresentWaitMs,
                PresentFps: surface.PresentFps,
                SustainedFps: surface.SustainedFps,
                CpuFrameMs: surface.CpuFrameMs,
                ManagedMemoryBytes: managedMemoryBytes,
                PrivateMemoryBytes: privateMemoryBytes,
                ManagedAllocatedBytes: GC.GetAllocatedBytesForCurrentThread(),
                CpuFrameTimeP50Ms: cpuP50,
                CpuFrameTimeP95Ms: cpuP95,
                StaticBatchGroups: f.StaticBatchGroups,
                StaticBatchInstances: f.StaticBatchInstances,
                DynamicBatchGroups: f.DynamicBatchGroups,
                DynamicBatchInstances: f.DynamicBatchInstances,
                StaticCollectionCacheHits: f.StaticCollectionCacheHits,
                StaticCollectionCacheBuilds: f.StaticCollectionCacheBuilds,
                StaticRegistryFullRebuilds: RenderStats.StaticRegistryFullRebuildsTotal,
                StaticRegistryPartialRebuilds: RenderStats.StaticRegistryPartialRebuildsTotal,
                StaticInstanceUploadBytes: RenderStats.StaticInstanceUploadBytesTotal,
                DynamicCollectionCacheHits: f.DynamicCollectionCacheHits,
                DynamicCollectionCacheBuilds: f.DynamicCollectionCacheBuilds,
                RenderCollectMs: f.RenderCollectMs,
                StaticRegistryMs: f.StaticRegistryMs,
                ComponentCollectMs: f.ComponentCollectMs,
                MeshRendererCollectMs: f.MeshRendererCollectMs,
                SkinnedRendererCollectDetailedMs: f.SkinnedRendererCollectDetailedMs,
                ParticleCollectDetailedMs: f.ParticleCollectDetailedMs,
                OtherComponentCollectMs: f.OtherComponentCollectMs,
                LodUpdateMs: f.LodUpdateMs,
                SkinnedCollectMs: f.SkinnedCollectMs,
                ParticleCollectMs: f.ParticleCollectMs,
                SkinningUpdateMs: f.SkinningUpdateMs,
                BoneTextureUploadMs: f.BoneTextureUploadMs,
                SkinnedPaletteRows: f.SkinnedPaletteRows,
                SkinnedPaletteUploads: f.SkinnedPaletteUploads,
                ReflectionProbeCount: ReflectionProbeManager.Instance.PreparedCount,
                AmbientReflectionFallback: ReflectionProbeManager.Instance.UsingAmbientFallback,
                GameViewHasRenderTarget: gameView.HasRenderTarget,
                GameViewRenderTargetWidth: gameView.RenderTargetWidth,
                GameViewRenderTargetHeight: gameView.RenderTargetHeight,
                GameViewDisplayWidth: gameView.DisplayWidth,
                GameViewDisplayHeight: gameView.DisplayHeight,
                GameViewDisplayScale: gameView.Scale,
                GameViewMinFilter: gameView.MinFilter,
                GameViewMagFilter: gameView.MagFilter);
        });

    private static double Percentile(IReadOnlyList<float> values, double percentile)
    {
        if (values.Count == 0) return 0;
        float[] sorted = values.ToArray();
        Array.Sort(sorted);
        int index = Math.Clamp((int)Math.Ceiling(sorted.Length * percentile) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

    [McpServerTool(Name = "runtime_render_debug", UseStructuredContent = true)]
    [Description("Rendering Debugger snapshot from the live pipeline: pass list, RendererFeatures, RTHandle sizes, lighting/cascade counts, CPU overdraw proxy, and Volume stack. Requires a running editor (--serve). Screenshot the panel with runtime_panel_screenshot panelType='XEngine.Editor.GUI.Panels.RenderingDebuggerPanel'.")]
    public static Task<RenderDebugResult> GetRenderDebug(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            RenderingDebugSnapshot snap = RenderingDebugger.Capture(StandardRenderPipeline.Default);
            var volumes = new RenderDebugVolume[snap.Volumes.Length];
            for (int i = 0; i < snap.Volumes.Length; i++)
            {
                VolumeDebugEntry volume = snap.Volumes[i];
                volumes[i] = new RenderDebugVolume(
                    volume.Name, volume.IsGlobal, volume.Weight, volume.Priority, volume.Enabled);
            }

            var rt = new RenderDebugRayTracing(
                snap.RtHardwareTier, snap.RtActiveBackend,
                snap.RtInstanceCount, snap.RtUniqueBlasCount,
                snap.RtAccelStructMemoryBytes, snap.RtActiveEffectsMask,
                snap.RtSceneSyncMs, snap.RtDispatchRaysCount,
                snap.PathTraceAccumulatedSamples, snap.RtDebugView.ToString());

            return new RenderDebugResult(
                snap.DrawCalls, snap.RenderablesDrawn, snap.OverdrawProxy,
                snap.Lights, snap.DirectionalLights, snap.PointLights, snap.SpotLights,
                snap.ShadowCasters, snap.ShadowCascades,
                snap.EnqueuedPasses, snap.ExecutedPasses, snap.CulledGraphPasses,
                snap.CopyColorPasses, snap.CopyDepthPasses,
                snap.RtWidth, snap.RtHeight, snap.OpaqueAllocated, snap.PrepassAllocated,
                snap.PassEvents, snap.Features, snap.VolumeStack, volumes, rt);
        });

    [McpServerTool(Name = "build_report_inspect", UseStructuredContent = true)]
    [Description("Inspects the unified JSON BuildReport (Library/LastBuild.buildreport or a custom .buildreport path), returning build outcome, output size by role, timed build steps, top output files and packed assets, EditorOnly/shader/assembly stripping stats, messages, and optional A/B diff against comparePath. Panel: XEngine.Editor.GUI.Panels.BuildReportPanel.")]
    public static Task<BuildReportInspectResult> InspectBuildReport(
        MainThreadDispatcher dispatcher,
        [Description("Optional .buildreport file path (defaults to Project Library/LastBuild.buildreport)")] string? path = null,
        [Description("Optional baseline .buildreport file path to compute A/B size and duration deltas")] string? comparePath = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            string resolvedPath = string.IsNullOrWhiteSpace(path)
                ? Build.BuildReport.GetDefaultLibraryPath(Project.Current?.RootPath ?? Directory.GetCurrentDirectory())
                : path!;

            Build.BuildReport? report = Build.BuildReport.TryLoad(resolvedPath) ?? Build.ProjectBuilder.LastBuildReport;
            if (report == null)
                return new BuildReportInspectResult(false, resolvedPath, "", "", "", 0, 0, 0, 0, 0, null, null, null, null, null, null, $"BuildReport not found at '{resolvedPath}'.");

            var steps = new List<BuildReportStepStat>(report.Steps.Count);
            for (int i = 0; i < report.Steps.Count; i++)
                steps.Add(new BuildReportStepStat(report.Steps[i].Name, report.Steps[i].Depth, report.Steps[i].DurationMs));

            var roleList = report.GetRoleBreakdown();
            var roles = new List<BuildReportRoleStat>(roleList.Count);
            for (int i = 0; i < roleList.Count; i++)
                roles.Add(new BuildReportRoleStat(roleList[i].Role, roleList[i].SizeBytes, roleList[i].FileCount));

            var topFiles = new List<BuildReportFileStat>(Math.Min(30, report.Files.Count));
            for (int i = 0; i < report.Files.Count && i < 30; i++)
                topFiles.Add(new BuildReportFileStat(report.Files[i].RelativePath, report.Files[i].Role, report.Files[i].SizeBytes));

            var topAssets = new List<BuildReportAssetStat>(Math.Min(30, report.PackedAssets.Count));
            for (int i = 0; i < report.PackedAssets.Count && i < 30; i++)
                topAssets.Add(new BuildReportAssetStat(report.PackedAssets[i].SourceAssetPath, report.PackedAssets[i].AssetType, report.PackedAssets[i].PackedSizeBytes));

            var stripping = new BuildReportStrippingStat(
                report.Stripping.ProcessedSceneCount,
                report.Stripping.StrippedEditorOnlyGameObjects,
                report.Stripping.StrippedEditorOnlyComponents,
                report.Stripping.ShaderVariantsCollected,
                report.Stripping.ShaderVariantsStripped,
                report.Stripping.FilteredAssembliesCount);

            BuildReportDiffStat? diffStat = null;
            if (!string.IsNullOrWhiteSpace(comparePath))
            {
                Build.BuildReport? baseline = Build.BuildReport.TryLoad(comparePath!);
                if (baseline != null)
                {
                    var diff = Build.BuildReportDiff.Compare(baseline, report);
                    diffStat = new BuildReportDiffStat(
                        diff.BaselineLabel, diff.CurrentLabel,
                        diff.DeltaTotalBytes, diff.DeltaTotalSeconds,
                        diff.DeltaAssetCount, diff.DeltaShaderVariantsStripped,
                        diff.FileDeltas.Length, diff.AssetDeltas.Length);
                }
            }

            return new BuildReportInspectResult(
                true, resolvedPath,
                report.Summary.Target.ToString(),
                report.Summary.ProfileName,
                report.Summary.Result.ToString(),
                report.Summary.TotalSizeBytes,
                report.Summary.TotalTimeSeconds,
                report.Summary.AssetCount,
                report.Summary.TotalWarnings,
                report.Summary.TotalErrors,
                steps, roles, topFiles, topAssets, stripping, diffStat, null);
        });

    [McpServerTool(Name = "runtime_memory_snapshot", UseStructuredContent = true)]
    [Description("CoreCLR + RHI VRAM Memory Profiler snapshot and live allocation tracking. action=capture|save|load|start_alloc|stop_alloc. Returns OS working set, CoreCLR GC Gen0-POH stats, live RHI VRAM usage/budget, top Dominator-retained managed types with GC root paths, EngineObjects/zombies, and automated audit findings. Requires --serve. Panel: XEngine.Editor.GUI.Panels.MemoryProfilerPanel.")]
    public static Task<MemorySnapshotResult> MemorySnapshotOp(
        MainThreadDispatcher dispatcher,
        [Description("capture | save | load | start_alloc | stop_alloc")] string action = "capture",
        [Description("Optional snapshot label or .xmem file path for save/load")] string? pathOrLabel = null,
        [Description("Force a blocking GC before capturing")] bool forceGc = false)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            string act = (action ?? "capture").Trim().ToLowerInvariant();
            if (act == "start_alloc")
            {
                Runtime.Profiling.CoreClrMemoryCollector.AllocationTracker.Start(captureCallStacks: true);
                return new MemorySnapshotResult(true, "Alloc tracking started", 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null, null);
            }
            if (act == "stop_alloc")
            {
                Runtime.Profiling.CoreClrMemoryCollector.AllocationTracker.Stop();
                return new MemorySnapshotResult(true, "Alloc tracking stopped", 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null, null);
            }

            Runtime.Profiling.MemorySnapshot snap;
            if (act == "load")
            {
                if (string.IsNullOrWhiteSpace(pathOrLabel) || !File.Exists(pathOrLabel))
                    return new MemorySnapshotResult(false, "", 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null, $"Snapshot not found: '{pathOrLabel}'.");
                snap = Runtime.Profiling.MemorySnapshotArchive.Load(pathOrLabel!);
            }
            else
            {
                snap = Runtime.Profiling.CoreClrMemoryCollector.CaptureLiveSnapshot(
                    string.IsNullOrWhiteSpace(pathOrLabel) ? "MCP Snapshot" : pathOrLabel!,
                    includeManagedGraph: true,
                    forceGcBeforeCapture: forceGc);
                if (act == "save")
                {
                    string outPath = string.IsNullOrWhiteSpace(pathOrLabel)
                        ? Path.Combine(Project.Current?.RootPath ?? Directory.GetCurrentDirectory(), "Temp", "MemorySnapshot.xmem")
                        : pathOrLabel!;
                    Runtime.Profiling.MemorySnapshotArchive.Save(outPath, snap);
                }
            }

            var topManaged = new List<MemoryManagedTypeStat>(Math.Min(24, snap.ManagedTypes.Length));
            for (int i = 0; i < snap.ManagedTypes.Length && i < 24; i++)
            {
                var m = snap.ManagedTypes[i];
                topManaged.Add(new MemoryManagedTypeStat(m.TypeName, m.InstanceCount, m.ShallowBytes, m.RetainedBytes, m.SampleRootPath));
            }

            var audits = new List<MemoryAuditStat>(snap.AuditFindings.Length);
            for (int i = 0; i < snap.AuditFindings.Length; i++)
            {
                var f = snap.AuditFindings[i];
                audits.Add(new MemoryAuditStat(f.Severity.ToString(), f.Category, f.Title, f.EstimatedWasteBytes, f.AffectedCount));
            }

            var topRhi = new List<MemoryRhiResourceStat>();
            if (snap.HasRhiSnapshot && snap.Rhi.Resources != null)
            {
                var sorted = new List<Runtime.RHI.RhiResourceEntry>(snap.Rhi.Resources);
                sorted.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                for (int i = 0; i < sorted.Count && i < 20; i++)
                {
                    var r = sorted[i];
                    topRhi.Add(new MemoryRhiResourceStat(r.Name, r.Category.ToString(), r.SizeBytes, r.Width, r.Height, r.Format));
                }
            }

            return new MemorySnapshotResult(
                true,
                snap.Label,
                snap.WorkingSetBytes,
                snap.ManagedHeapBytes,
                snap.ManagedFragmentedBytes,
                snap.LohSizeBytes,
                snap.HasRhiSnapshot ? snap.Rhi.TotalAllocatedBytes : 0,
                snap.HasRhiSnapshot ? snap.Rhi.AdapterBudgetBytes : 0,
                snap.HasRhiSnapshot ? snap.Rhi.AdapterCurrentUsageBytes : 0,
                snap.EngineObjects.Length,
                snap.DisposedZombieCount,
                topManaged,
                topRhi,
                audits,
                null);
        });

    [McpServerTool(Name = "runtime_profiler", UseStructuredContent = true)]
    [Description("Profiler 2.0 control + snapshot. action=status|snapshot|counters|save|load. Returns CPU/GPU frame timing, per-category breakdown, top CPU scopes with GC Alloc, per-pass GPU timings, thread list, and live counter values. Requires --serve. Panel: XEngine.Editor.GUI.Panels.ProfilerPanel.")]
    public static Task<ProfilerSnapshotResult> ProfilerOp(
        MainThreadDispatcher dispatcher,
        [Description("status | snapshot | counters | save | load")] string action = "snapshot",
        [Description("File path for action=save|load (.xprof)")] string? path = null,
        [Description("Enable or disable per-pass GPU timing capture when specified")] bool? gpuPassTimings = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            if (gpuPassTimings.HasValue)
                Runtime.Profiling.ProfilerFrames.CaptureGpuPassTimings = gpuPassTimings.Value;

            string act = (action ?? "snapshot").Trim().ToLowerInvariant();
            if (act == "save")
            {
                string outPath = string.IsNullOrWhiteSpace(path)
                    ? Path.Combine(Project.Current?.RootPath ?? Directory.GetCurrentDirectory(), "Temp", "ProfilerCapture.xprof")
                    : path!;
                var panel = EditorApplication.Instance?.FindOpenPanel(typeof(GUI.Panels.ProfilerPanel)) as GUI.Panels.ProfilerPanel;
                if (panel == null || panel.HistoryCount == 0)
                    return new ProfilerSnapshotResult(false, 0, 0f, -1f, 0, 0, 0, 0, null, null, null, null, null, "No recorded profiler history to save.");
                Runtime.Profiling.ProfilerCaptureArchive.Save(outPath, panel.BuildArchiveSession());
                return new ProfilerSnapshotResult(true, panel.HistoryCount, 0f, -1f, 0, 0, 0, 0, null, null, null, null, null, null, outPath);
            }
            if (act == "load")
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return new ProfilerSnapshotResult(false, 0, 0f, -1f, 0, 0, 0, 0, null, null, null, null, null, $"Capture file not found: '{path}'.");
                var loaded = Runtime.Profiling.ProfilerCaptureArchive.Load(path!);
                var panel = EditorApplication.Instance?.FindOpenPanel(typeof(GUI.Panels.ProfilerPanel)) as GUI.Panels.ProfilerPanel;
                panel?.LoadArchiveSession(loaded);
                return new ProfilerSnapshotResult(true, loaded.Frames.Count, 0f, -1f, 0, 0, 0, 0, null, null, null, null, null, null, path);
            }

            var summary = Runtime.Profiling.ProfilerFrames.CompletedSummary;
            float cpuMs = summary.EndTicks > summary.StartTicks
                ? (float)((summary.EndTicks - summary.StartTicks) * Runtime.Profiling.ProfilerFrames.MsPerTick)
                : RenderStats.Last.FrameTimeMs;

            var catMap = new Dictionary<string, float>();
            Span<float> catMs = stackalloc float[Runtime.Profiling.ProfilerCategory.MaxCategories];
            Runtime.Profiling.ProfilerFrames.CopyCompletedCategoryMs(catMs);
            for (byte c = 0; c < Runtime.Profiling.ProfilerCategory.MaxCategories; c++)
            {
                if (catMs[c] > 0.0001f)
                    catMap[Runtime.Profiling.ProfilerCategory.NameOf(c)] = MathF.Round(catMs[c], 3);
            }

            var threads = new List<Runtime.Profiling.ProfilerThreadInfo>();
            Runtime.Profiling.ProfilerFrames.CopyThreads(threads);
            var threadNames = new List<string>(threads.Count);
            for (int i = 0; i < threads.Count; i++)
                threadNames.Add($"{threads[i].Name} (#{threads[i].ThreadId})");

            var gpuList = new List<ProfilerGpuPassStat>();
            if (summary.GpuPassCount > 0)
            {
                var gpuBuf = new Runtime.Profiling.ProfilerGpuPassTiming[summary.GpuPassCount];
                int gc = Runtime.Profiling.ProfilerFrames.CopyCompletedGpuTimings(gpuBuf);
                for (int i = 0; i < gc; i++)
                    gpuList.Add(new ProfilerGpuPassStat(gpuBuf[i].Name, gpuBuf[i].DurationMs));
            }

            List<ProfilerScopeStat>? scopeStats = null;
            if (act is "snapshot" or "status")
            {
                var raw = new Runtime.Profiling.ProfilerFrames.Entry[Math.Max(1, summary.TotalScopeCount)];
                int sc = Runtime.Profiling.ProfilerFrames.CopyCompletedFrameAllThreads(raw, out _, out _);
                var agg = new Dictionary<int, (long Ticks, long Alloc, int Calls, byte Cat)>();
                for (int i = 0; i < sc; i++)
                {
                    ref readonly var e = ref raw[i];
                    long span = Math.Max(0, e.EndTicks - e.StartTicks);
                    if (agg.TryGetValue(e.Id, out var cur))
                        agg[e.Id] = (cur.Ticks + span, cur.Alloc + e.GcAllocBytes, cur.Calls + 1, cur.Cat);
                    else
                        agg[e.Id] = (span, e.GcAllocBytes, 1, e.CategoryId);
                }
                scopeStats = new List<ProfilerScopeStat>(agg.Count);
                foreach (var kv in agg)
                {
                    scopeStats.Add(new ProfilerScopeStat(
                        Runtime.Profiling.ProfilerFrames.NameOf(kv.Key),
                        Runtime.Profiling.ProfilerCategory.NameOf(kv.Value.Cat),
                        MathF.Round((float)(kv.Value.Ticks * Runtime.Profiling.ProfilerFrames.MsPerTick), 3),
                        kv.Value.Calls,
                        kv.Value.Alloc));
                }
                scopeStats.Sort(static (a, b) => b.TotalMs.CompareTo(a.TotalMs));
                if (scopeStats.Count > 32)
                    scopeStats.RemoveRange(32, scopeStats.Count - 32);
            }

            List<ProfilerCounterStat>? counterStats = null;
            if (act is "counters" or "snapshot")
            {
                int cc = Runtime.Profiling.ProfilerCounters.Count;
                counterStats = new List<ProfilerCounterStat>(cc);
                for (int i = 0; i < cc; i++)
                {
                    if (Runtime.Profiling.ProfilerCounters.TryGetDescriptor(i, out var desc))
                    {
                        double val = desc.IsFloatingPoint
                            ? Runtime.Profiling.ProfilerCounters.GetCurrentDouble(i)
                            : Runtime.Profiling.ProfilerCounters.GetCurrentLong(i);
                        counterStats.Add(new ProfilerCounterStat(desc.Name, desc.Category.Name, desc.Unit.ToString(), val));
                    }
                }
            }

            return new ProfilerSnapshotResult(
                true,
                summary.FrameIndex,
                MathF.Round(cpuMs, 3),
                summary.GpuFrameTimeMs,
                summary.MainThreadAllocBytes,
                summary.Gen0Collections,
                summary.Gen1Collections,
                summary.Gen2Collections,
                catMap,
                threadNames,
                scopeStats,
                gpuList,
                counterStats,
                null);
        });

    [McpServerTool(Name = "runtime_frame_debug", UseStructuredContent = true)]
    [Description("Frame Debugger control + snapshot. action=status|enable|disable|refresh|select|set_scope. select requires eventIndex; set_scope requires scope=game|full (game = game-view rendering only, full = whole frame incl. editor UI). Returns event tree summary and selected event GPU state. Requires --serve. Panel: XEngine.Editor.GUI.Panels.FrameDebuggerPanel.")]
    public static Task<FrameDebugResult> FrameDebug(
        MainThreadDispatcher dispatcher,
        [Description("status | enable | disable | refresh | select | set_scope")] string action = "status",
        [Description("Leaf event index for action=select")] int eventIndex = 0,
        [Description("Capture scope for action=set_scope: game | full")] string? scope = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            string act = (action ?? "status").Trim().ToLowerInvariant();
            switch (act)
            {
                case "enable":
                    FrameDebugger.Enable();
                    break;
                case "disable":
                    FrameDebugger.Disable();
                    break;
                case "refresh":
                    FrameDebugger.Refresh();
                    break;
                case "select":
                    FrameDebugger.SelectedEventIndex = eventIndex;
                    break;
                case "set_scope":
                    FrameDebugger.CaptureScope = string.Equals(scope?.Trim(), "full", StringComparison.OrdinalIgnoreCase)
                        ? FrameDebuggerCaptureScope.FullFrame
                        : FrameDebuggerCaptureScope.GameRendering;
                    break;
                case "status":
                    break;
                default:
                    return new FrameDebugResult(
                        false, FrameDebugger.IsEnabled, FrameDebugger.IsCapturing,
                        FrameDebugger.SelectedEventIndex, 0, 0, null, null, null,
                        $"Unknown action '{action}'. Use status|enable|disable|refresh|select|set_scope.");
            }

            FrameCapture? capture = FrameDebugger.LastCapture;
            FrameDebugEvent[] events;
            FrameDebugSelected? selected = null;
            if (capture == null)
            {
                events = [];
            }
            else
            {
                events = new FrameDebugEvent[capture.LeafEvents.Count];
                for (int i = 0; i < capture.LeafEvents.Count; i++)
                {
                    FrameEvent e = capture.LeafEvents[i];
                    events[i] = new FrameDebugEvent(
                        e.Index, e.Kind.ToString(), e.Label, e.CommandBufferName, e.Scope.ToString(),
                        e.GpuTimeMs >= 0f ? e.GpuTimeMs : null);
                }

                if (capture.LeafEvents.Count > 0)
                {
                    int sel = Math.Clamp(FrameDebugger.SelectedEventIndex, 0, capture.LeafEvents.Count - 1);
                    FrameEvent ev = capture.LeafEvents[sel];
                    GpuStateSnapshot snap = GpuStateRebuilder.Rebuild(capture, sel);
                    string[] textures = SummarizeTextures(snap);
                    DrawAnnotation? ann = snap.Annotation ?? ev.Annotation;
                    string? scissorStr = snap.ScissorEnabled
                        ? $"({snap.ScissorX},{snap.ScissorY},{snap.ScissorW},{snap.ScissorH})"
                        : null;
                    selected = new FrameDebugSelected(
                        sel, snap.EventKind.ToString(), snap.EventLabel, snap.CommandBufferName,
                        snap.RenderTarget.Name, (int)snap.RenderTarget.Width, (int)snap.RenderTarget.Height,
                        snap.RenderTarget.ColorFormat, snap.ShaderLabel, snap.ShaderAssetName,
                        ann?.MeshName, ann?.MaterialName,
                        snap.Topology.ToString(), (int)snap.IndexCount, textures,
                        BatchKind: ann?.BatchKind,
                        BatchBreakReason: ann?.BatchBreakReason,
                        GpuTimeMs: ev.GpuTimeMs >= 0f ? ev.GpuTimeMs : null,
                        SubMeshIndex: ann?.SubMeshIndex ?? -1,
                        VertexCount: ann?.VertexCount ?? 0,
                        TriangleCount: ann?.TriangleCount ?? (int)(snap.IndexCount / 3),
                        VertexLayout: ann?.VertexLayout,
                        ScissorRect: scissorStr,
                        Keywords: ann?.Keywords,
                        GlobalKeywords: ann?.GlobalKeywords,
                        ColorMask: snap.Raster.ColorMask.ToString(),
                        FillMode: snap.Raster.FillMode.ToString());
                }
            }

            string[]? renderTargets = null;
            if (capture != null)
            {
                renderTargets = new string[capture.RenderTargets.Count];
                for (int i = 0; i < capture.RenderTargets.Count; i++)
                {
                    RenderTargetInfo info = capture.RenderTargets[i].Info;
                    renderTargets[i] = $"{info.Name} {info.Width}x{info.Height} {info.ColorFormat}"
                        + (info.SampleCount > 1 ? $" {info.SampleCount}x" : "")
                        + (info.IsTransient ? " (transient)" : "");
                }
            }

            return new FrameDebugResult(
                true, FrameDebugger.IsEnabled, FrameDebugger.IsCapturing,
                FrameDebugger.SelectedEventIndex,
                capture?.LeafEvents.Count ?? 0,
                capture?.DrawCount ?? 0,
                capture?.CapturedAt.ToString("O"),
                events,
                selected,
                null,
                FrameDebugger.CaptureScope.ToString(),
                FrameDebugger.IsCaptureStale,
                capture?.IndexMappingReliable ?? true,
                renderTargets,
                TotalGpuTimeMs: capture != null && capture.TotalGpuTimeMs >= 0f ? capture.TotalGpuTimeMs : null,
                HasEventSnapshot: FrameDebugger.ActiveSnapshotEventIndex == FrameDebugger.SelectedEventIndex);
        });

    private static string[] SummarizeTextures(GpuStateSnapshot snap)
    {
        var list = new List<string>(8);
        if (snap.MaterialProperties != null)
        {
            foreach (KeyValuePair<string, AssetRef<Texture2D>> kv in snap.MaterialProperties._textures)
            {
                Texture2D? tex = kv.Value.Res;
                list.Add(tex == null ? kv.Key + "=(null)" : $"{kv.Key}={tex.Name} {tex.Width}x{tex.Height}");
                if (list.Count >= 16) break;
            }
        }
        foreach (KeyValuePair<string, string> kv in snap.UniformTextures)
        {
            list.Add($"{kv.Key}={kv.Value}");
            if (list.Count >= 16) break;
        }
        return list.ToArray();
    }

    [McpServerTool(Name = "runtime_screenshot", UseStructuredContent = true)]
    [Description("Capture the game cameras and UI as a PNG. Uses a Game View panel or an on-demand headless frame with Metal, Vulkan, Direct3D 11 or Direct3D 12. OpenGL requires a window and cannot capture headless frames. Returns the path and dimensions.")]
    public static async Task<ScreenshotResult> Screenshot(MainThreadDispatcher dispatcher)
    {
        if (Application.IsHeadless)
        {
            try
            {
                var frame = await dispatcher.InvokeOnMainThreadAsync(() =>
                    (pixels: HeadlessEditor.Session.Capture.Render(), root: Project.Current?.RootPath,
                     flip: GUI.RenderTargetPreview.RequiresYFlip));
                return SaveScreenshot(frame.pixels, frame.root, frame.flip);
            }
            catch (Exception ex)
            {
                Debug.LogError("Headless capture failed: " + ex);
                return new ScreenshotResult(null, 0, 0, ex.Message);
            }
        }

        XEngine.Editor.GUI.Panels.GameViewPanel? panel = null;
        GameViewCaptureRequest<(byte[] rgba, int width, int height)?>? captureRequest = null;
        bool flip = false;
        string? projectRoot = null;

        await dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var app = EditorApplication.Instance;
            var type = typeof(XEngine.Editor.GUI.Panels.GameViewPanel);
            app?.OpenPanel(type);
            panel = app?.FindOpenPanel(type) as XEngine.Editor.GUI.Panels.GameViewPanel;
            app?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
            if (panel is null)
                return;

            flip = XEngine.Editor.GUI.RenderTargetPreview.RequiresYFlip;
            projectRoot = Project.Current?.RootPath;
            captureRequest = panel.CaptureNextRenderedFrame();
        });

        if (panel is null || captureRequest is null)
            return new ScreenshotResult(null, 0, 0, "No active GameView panel or render target. Open a visible GameView panel first.");

        async XTask<(byte[] rgba, int width, int height)?> TimeoutAfterFiveSeconds()
        {
            await XTask.Delay(TimeSpan.FromSeconds(5), DelayType.Realtime);
            return null;
        }

        var completed = await XTask.WhenAny(captureRequest.Task, TimeoutAfterFiveSeconds());
        if (completed.Index != 0)
        {
            await dispatcher.InvokeOnMainThreadAsync(() => panel.CancelCaptureRequest(captureRequest));
            return new ScreenshotResult(null, 0, 0, "Timed out waiting for the next complete GameView frame. Make sure the GameView panel is visible.");
        }

        (byte[] rgba, int width, int height)? capture = completed.Result;
        if (capture is null)
            return new ScreenshotResult(null, 0, 0, "GameView has no active camera or render target for a completed frame.");

        await XTask.SwitchToThreadPool();
        return SaveScreenshot(capture.Value, projectRoot, flip);
    }

    private static ScreenshotResult SaveScreenshot((byte[] rgba, int width, int height) capture,
        string? projectRoot, bool flip)
    {
        (byte[] rgba, int width, int height) = capture;
        GameViewScreenshotColorSpace.PreserveDisplayReferredRgbAndMakeOpaqueInPlace(rgba);
        string path = EditorScreenshotPaths.ResolveOutputPath(
            $"gameview-{System.DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}.png", projectRoot);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

        var settings = new ImageMagick.PixelReadSettings((uint)width, (uint)height,
            ImageMagick.StorageType.Char, ImageMagick.PixelMapping.RGBA);
        using var img = new ImageMagick.MagickImage();
        img.ReadPixels(rgba, settings);
        if (flip)
            img.Flip();
        img.Write(path, ImageMagick.MagickFormat.Png32);

        return new ScreenshotResult(path, width, height, null);
    }

    [McpServerTool(Name = "runtime_panel_screenshot", UseStructuredContent = true)]
    [Description("Render any DockPanel offscreen to a PNG (its own PaperRenderer + RenderTexture: SetRenderTarget → Paper frame → RenderCalls draw-call replay → GPU readback → Magick.NET PNG). panelType = full type name. Requires --serve with a GPU. Failure returns an error string, never crashes the editor (fully try/caught, standalone renderer).")]
    public static Task<ScreenshotResult> PanelScreenshot(
        MainThreadDispatcher dispatcher,
        [Description("Full type name of the DockPanel to capture, e.g. 'XEngine.Editor.GUI.Panels.AnimatorWindow'.")] string panelType,
        [Description("Capture width in pixels.")] int width = 900,
        [Description("Capture height in pixels.")] int height = 600)
        => dispatcher.InvokeOnMainThreadAsync(() => CapturePanelNow(panelType, width, height));

    /// <summary>Synchronous offscreen panel capture. Used by MCP and <c>--panel-screenshot</c>.
    /// A <c>Type:Page</c> suffix selects a page on panels that support it (ProjectSettingsPanel:
    /// entry name, e.g. <c>ProjectSettingsPanel:Graphics</c>).</summary>
    public static ScreenshotResult CapturePanelNow(string panelType, int width = 900, int height = 600, string? outputPath = null)
    {
            try
            {
                PaperRenderer? renderer = null;
                Paper? paper = null;
                try
                {
                string? page = null;
                bool isPkgExportCapture = panelType.Equals("PackageExportDialog", StringComparison.OrdinalIgnoreCase);
                bool isPkgImportCapture = panelType.StartsWith("PackageImportDialog", StringComparison.OrdinalIgnoreCase);
                string? pkgImportPath = null;
                if (isPkgImportCapture)
                {
                    int sep = panelType.IndexOf(':');
                    if (sep >= 0) pkgImportPath = panelType[(sep + 1)..];
                    panelType = "XEngine.Editor.GUI.Panels.ProjectPanel";
                }
                else if (isPkgExportCapture)
                {
                    panelType = "XEngine.Editor.GUI.Panels.ProjectPanel";
                }
                else
                {
                    int colon = panelType.IndexOf(':');
                    if (colon >= 0)
                    {
                        page = panelType[(colon + 1)..];
                        panelType = panelType[..colon];
                    }
                }

                Type? type = ResolvePanelType(panelType);
                if (type == null)
                    return new ScreenshotResult(null, 0, 0, $"Panel type not found: {panelType}");
                if (!typeof(DockPanel).IsAssignableFrom(type))
                    return new ScreenshotResult(null, 0, 0, $"{panelType} is not a DockPanel.");

                // Prefer the live docked panel so inspector/graph selection from runtime_eval is visible.
                var app = EditorApplication.Instance;
                DockPanel panel = app?.FindOpenPanel(type)
                    ?? (DockPanel)Activator.CreateInstance(type)!;

                if (page != null && panel is GUI.Panels.ProjectSettingsPanel settingsPanel
                    && !settingsPanel.SelectSettingsByName(page))
                {
                    return new ScreenshotResult(null, 0, 0, $"Settings page not found: {page}");
                }

                // Paper/UI writes linear RGB for an sRGB presentation attachment. Match that
                // contract here so PNG readback contains display bytes and alpha blends in linear.
                using var rt = new RenderTexture(width, height, true, new[] { TextureImageFormat.Color4bSrgb });
                renderer = new PaperRenderer();
                renderer.Initialize(width, height);
                renderer.SetRenderTarget(rt.frameBuffer);

                paper = new Paper(renderer, width, height, new FontAtlasSettings
                {
                    EnablePixelGridRasterization = Theming.EditorSettings.Instance.PixelGridFontRasterization
                });
                paper.Canvas.EnableFontAtlasRetirement();
                // A fresh Paper has no fallback chain, so icon glyphs and CJK text would render blank.
                foreach (Scribe.FontFile fallback in Theming.EditorTheme.FallbackFonts)
                    paper.AddFallbackFont(fallback);
                paper.DisplayFramebufferScale = new Float2(1f, 1f);

                // Tool handlers run at the top of the frame, before the editor records gizmos, so a
                // viewport panel captured here would render a scene with an empty gizmo builder.
                app?.RecordEditorGizmos(Runtime.Resources.Scene.Current);

                // The scene viewport is retained: without an invalidation signal a repeat capture at
                // the same size replays the previously cached render texture.
                (panel as GUI.Panels.SceneViewPanel)?.InvalidateRender();
                if (panel is GUI.Panels.ProfilerPanel profPanel && profPanel.HistoryCount > 0 && profPanel.SelectedOffset < 0)
                {
                    profPanel.SelectedOffset = 0;
                    profPanel.ScopeView = panelType.EndsWith(":hierarchy", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                }
                if (panel is GUI.Panels.MemoryProfilerPanel memPanel && memPanel.SnapshotCount == 0)
                {
                    memPanel.CaptureSnapshotNow(forceGc: false);
                }
                if (panel is GUI.Panels.BuildReportPanel buildReportPanel)
                {
                    buildReportPanel.EnsureDisplayReportForCapture();
                }
                if (panel is GUI.Panels.GameViewPanel gvPanel && !string.IsNullOrEmpty(page))
                {
                    if (page.Equals("sim_portrait", StringComparison.OrdinalIgnoreCase))
                        gvPanel.ConfigureSimulator(0, ScreenOrientation.Portrait, showSafeArea: true);
                    else if (page.Equals("sim_landscape", StringComparison.OrdinalIgnoreCase))
                        gvPanel.ConfigureSimulator(0, ScreenOrientation.LandscapeLeft, showSafeArea: true);
                    else if (page.Equals("sim_landscape_right", StringComparison.OrdinalIgnoreCase))
                        gvPanel.ConfigureSimulator(0, ScreenOrientation.LandscapeRight, showSafeArea: true);
                    else if (page.Equals("sim_punch", StringComparison.OrdinalIgnoreCase))
                        gvPanel.ConfigureSimulator(2, ScreenOrientation.LandscapeLeft, showSafeArea: true);
                }

                // The editor's Origami theme is only pushed around its own draw, so a tool handler sees
                // the default theme — which carries no font, and every font-dependent Origami widget
                // (text fields, dropdowns, buttons) silently skips drawing itself.
                using var themeScope = Theming.EditorTheme.PushOrigami();

                // This capture Paper must not stay Origami's active surface, or the next popup the
                // live editor opens would be pinned to it and never drawn.
                using var surfaceScope = Origami.PushOffscreenSurface();

                bool openedExportForCapture = false;
                bool openedImportForCapture = false;
                if (isPkgExportCapture && !GUI.Popups.PackageExportDialog.IsOpen)
                {
                    GUI.Popups.PackageExportDialog.Open(XEnginePackage.CollectFolderAssets(""));
                    openedExportForCapture = true;
                }
                if (isPkgImportCapture && !GUI.Popups.PackageImportDialog.IsOpen && !string.IsNullOrEmpty(pkgImportPath))
                {
                    GUI.Popups.PackageImportDialog.Open(pkgImportPath);
                    openedImportForCapture = true;
                }

                // Retained widgets (text fields, and anything sized from measured content) only settle
                // once their state exists in this Paper instance, so a single frame captures them
                // half-built. Pump a few frames and keep the last one's draw calls.
                try
                {
                    for (int frame = 0; frame < 3; frame++)
                    {
                        paper.BeginFrame(0.016f, 1f);
                        Origami.BeginFrame(paper, 0.016f);
                        try { panel.OnGUI(paper, width, height); }
                        catch (Exception drawEx) { Runtime.Debug.LogWarning($"[panel_screenshot] panel.OnGUI threw (capturing partial): {drawEx.Message}"); }
                        Origami.EndFrame(paper);
                        paper.EndFrame();
                    }
                }
                finally
                {
                    if (openedExportForCapture) GUI.Popups.PackageExportDialog.Close();
                    if (openedImportForCapture) GUI.Popups.PackageImportDialog.Close();
                }

                // Panels normally inherit the host background and need not paint every pixel.
                // A fresh capture target contains undefined data: clear it before the final replay,
                // rather than recording arbitrary previous GPU contents as a visual baseline.
                using (var clear = Graphics.GetCommandBuffer("Panel Screenshot Clear"))
                {
                    clear.SetRenderTarget(rt.frameBuffer);
                    clear.SetViewport(0, 0, (uint)width, (uint)height);
                    clear.DisableScissor();
                    var background = Theming.EditorTheme.BackgroundColorA;
                    // Theme bytes are display-authored; clear values, like shader output, are linear.
                    static float LinearChannel(byte value)
                    {
                        float c = value / 255f;
                        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
                    }
                    clear.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth | ClearFlags.Stencil,
                        new XEngine.Vector.Color(LinearChannel(background.R), LinearChannel(background.G), LinearChannel(background.B), 1f));
                    Graphics.Submit(clear);
                }

                // Replay the frame's draw calls to the capture target (RenderCalls submits internally).
                renderer.RenderCalls(paper.Canvas, paper.Canvas.DrawCalls);

                // GPU readback.
                Texture2D tex = rt.MainTexture;
                int size = tex.GetSize();
                byte[] data = new byte[size];
                unsafe { fixed (byte* p = data) tex.GetDataPtr(p); }

                string path = EditorScreenshotPaths.ResolveOutputPath(
                    $"{type.Name}-{System.DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}.png",
                    Project.Current?.RootPath, outputPath);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                var settings = new ImageMagick.PixelReadSettings((uint)width, (uint)height,
                    ImageMagick.StorageType.Char, ImageMagick.PixelMapping.RGBA);
                using var img = new ImageMagick.MagickImage();
                img.ReadPixels(data, settings);
                // GL readback starts at the bottom row. Modern Paper capture targets already
                // read back top-down; camera-target preview orientation is a separate contract.
                if (Graphics.Device?.Backend == Runtime.RHI.GraphicsBackend.OpenGL)
                    img.Flip();
                img.Write(path, ImageMagick.MagickFormat.Png32);

                return new ScreenshotResult(path, width, height, null);
                }
                finally
                {
                    // The capture owns its Canvas and font generations as well as the renderer.
                    // Release on the main thread after readback, including PNG/output failures;
                    // do not leave GPU atlas destruction to Texture's finalizer.
                    EditorSurfaceHost.DisposePaper(paper, renderer);
                }
            }
            catch (Exception ex)
            {
                return new ScreenshotResult(null, 0, 0, $"Panel screenshot failed: {ex.Message}");
            }
    }

    /// <summary>
    /// Resolve a DockPanel type from loaded assemblies, then from Library/ScriptAssemblies
    /// (package Editor windows such as Timeline are compiled there and may not yet be loaded).
    /// </summary>
    /// <summary>Open the capture target panel when it is not already docked, so panels with async
    /// state (e.g. PackageManagerPanel's remote catalog refresh) settle before
    /// <see cref="CapturePanelNow"/> runs — the capture prefers the live instance and a fresh one
    /// would still be mid-refresh.</summary>
    public static void EnsurePanelOpenForCapture(string panelType)
    {
        var app = EditorApplication.Instance;
        if (app == null) return;
        string bare = panelType.Split(':')[0];
        Type? type = ResolvePanelType(bare);
        if (type != null && typeof(DockPanel).IsAssignableFrom(type) && app.FindOpenPanel(type) == null)
            app.OpenPanel(type);
        if (type == typeof(FrameDebuggerPanel) && !FrameDebugger.IsEnabled)
            FrameDebugger.Enable();
        if (type == typeof(GUI.Panels.ProfilerPanel))
            Runtime.Profiling.ProfilerFrames.CaptureGpuPassTimings = true;
    }

    private static Type? ResolvePanelType(string panelType)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? loaded = asm.GetType(panelType);
            if (loaded != null) return loaded;
        }

        string cwdAsm = Path.Combine(Directory.GetCurrentDirectory(), "Library", "ScriptAssemblies");
        string? projectAsm = Project.Current is null
            ? null
            : Path.Combine(Project.Current.RootPath, "Library", "ScriptAssemblies");

        Type? fromCwd = TryLoadPanelTypeFromDirectory(cwdAsm, panelType);
        if (fromCwd != null) return fromCwd;
        if (projectAsm != null && !string.Equals(projectAsm, cwdAsm, StringComparison.OrdinalIgnoreCase))
            return TryLoadPanelTypeFromDirectory(projectAsm, panelType);
        return null;
    }

    private static Type? TryLoadPanelTypeFromDirectory(string asmDir, string panelType)
    {
        if (!Directory.Exists(asmDir)) return null;

        string[] dlls = Directory.GetFiles(asmDir, "*.dll");
        for (int i = 0; i < dlls.Length; i++)
        {
            try
            {
                Type? fromDisk = Assembly.LoadFrom(dlls[i]).GetType(panelType);
                if (fromDisk != null) return fromDisk;
            }
            catch
            {
                // Skip native or incompatible DLLs copied next to script assemblies.
            }
        }

        return null;
    }

    [McpServerTool(Name = "runtime_selection", UseStructuredContent = true)]
    [Description("Query or set the editor's current selection. action='query' returns selected objects (identifier/name/type); action='set' selects one object by its Identifier (Guid).")]
    public static Task<SelectionResult> SelectionOp(
        MainThreadDispatcher dispatcher,
        [Description("'query' (read current selection) or 'set' (select by identifier).")] string action,
        [Description("For action='set': the GameObject Identifier (Guid) to select. Ignored for query.")] string? identifier = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            if (action == "query")
            {
                var selected = XEngine.Editor.Core.Selection.GetSelected<GameObject>()
                    .Select(go => new SelectedObject(go.Identifier.ToString(), go.Name, go.GetType().Name))
                    .ToArray();
                var active = XEngine.Editor.Core.Selection.ActiveObject as GameObject;
                return new SelectionResult(true, selected,
                    active is null ? null : new SelectedObject(active.Identifier.ToString(), active.Name, active.GetType().Name), null);
            }

            if (action == "set")
            {
                if (string.IsNullOrEmpty(identifier))
                {
                    return new SelectionResult(false, Array.Empty<SelectedObject>(), null, "action='set' requires identifier.");
                }

                if (!Guid.TryParse(identifier, out Guid guid))
                {
                    return new SelectionResult(false, Array.Empty<SelectedObject>(), null, $"Invalid identifier (not a Guid): {identifier}");
                }

                GameObject? go = Scene.Current?.FindObjectByIdentifier<GameObject>(guid);
                if (go is null)
                {
                    return new SelectionResult(false, Array.Empty<SelectedObject>(), null, $"GameObject '{identifier}' not found in the current scene.");
                }

                XEngine.Editor.Core.Selection.Select(go);
                return new SelectionResult(true, Array.Empty<SelectedObject>(),
                    new SelectedObject(go.Identifier.ToString(), go.Name, go.GetType().Name), null);
            }

            return new SelectionResult(false, Array.Empty<SelectedObject>(), null, $"Unknown action '{action}'. Use 'query' or 'set'.");
        });

    [McpServerTool(Name = "runtime_menu", UseStructuredContent = true)]
    [Description("List or invoke editor menu items by path (e.g. 'File/New Scene'). action='list' returns all paths; action='invoke' executes a menu item.")]
    public static Task<MenuResult> MenuOp(
        MainThreadDispatcher dispatcher,
        [Description("'list' (enumerate all menu paths) or 'invoke' (execute a menu item by path).")] string action,
        [Description("For action='invoke': the menu path (e.g. 'File/Save'). Ignored for list.")] string? path = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            if (action == "list")
            {
                var paths = new List<string>();
                foreach (var root in MenuRegistry.RootMenus)
                {
                    CollectMenuPaths(root, "", paths);
                }
                return new MenuResult(true, paths.ToArray(), null);
            }

            if (action == "invoke")
            {
                if (string.IsNullOrEmpty(path))
                {
                    return new MenuResult(false, Array.Empty<string>(), "action='invoke' requires path.");
                }

                var item = FindMenuItem(path!);
                if (item is null)
                {
                    return new MenuResult(false, Array.Empty<string>(), $"Menu item not found: {path}");
                }

                bool enabled = item.IsEnabledFunc is null ? item.IsEnabled : item.IsEnabledFunc();
                if (!enabled)
                {
                    return new MenuResult(false, Array.Empty<string>(), $"Menu item is disabled: {path}");
                }

                item.OnClick?.Invoke();
                return new MenuResult(true, Array.Empty<string>(), null);
            }

            return new MenuResult(false, Array.Empty<string>(), $"Unknown action '{action}'. Use 'list' or 'invoke'.");
        });

    [McpServerTool(Name = "runtime_eval", UseStructuredContent = true)]
    [Description("Evaluate a C# expression or statement in the LIVE editor (Roslyn REPL, no recompile). Globals: Scene, Editor, IsPlaying are in scope. SECURITY: full engine API access — credential-grade, local --serve only.")]
    public static Task<EvalResult> Eval(
        MainThreadDispatcher dispatcher,
        [Description("C# code to evaluate (expression or statement).")] string code)
    {
        // Marshal onto the main thread: capture globals synchronously (they read live state), then
        // run the Roslyn eval. ★ P1-4: use the async overload (Func<Task<T>>) so a slow compile
        // awaits on the main loop instead of doing a sync-over-async .GetAwaiter().GetResult() block.
        return dispatcher.InvokeOnMainThreadAsync(() => ScriptEvalService.EvaluateAsync(code));
    }

    [McpServerTool(Name = "runtime_refresh", UseStructuredContent = true)]
    [Description("Force a full asset-database refresh on the LIVE editor: rescan Assets/, import new/changed files, rebuild the resources map. Call this after an AI agent has written many files (scripts/assets/.meta) via the offline Host so the running editor picks them up without waiting for the debounced file watcher. Returns the asset count after refresh.")]
    public static Task<RefreshResult> RefreshAssets(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var backend = EditorAssetBackend.Instance;
            if (backend is null)
            {
                return new RefreshResult(false, 0, "EditorAssetBackend instance not available.");
            }
            backend.RefreshAll();
            return new RefreshResult(true, backend.AssetCount, $"Refreshed {backend.AssetCount} assets.");
        });

    [McpServerTool(Name = "runtime_model_prefab_materialize", UseStructuredContent = true)]
    [Description("Materialize authoritative native .prefab files from imported FBX/glTF models using a recipes JSON file (default .xengine/migration/model-prefab-recipes.json) generated by unity_convert_prefabs, preserving Clay skeletons and SkinnedMeshRenderer bind poses.")]
    public static Task<AssetsDatabase.ModelPrefabMaterializeResult> MaterializeModelPrefabs(
        MainThreadDispatcher dispatcher,
        [Description("Path to model-prefab-recipes.json (relative to project root or absolute). Default '.xengine/migration/model-prefab-recipes.json'.")] string recipesPath = ".xengine/migration/model-prefab-recipes.json",
        [Description("Refresh EditorAssetBackend after writing prefabs. Default true.")] bool refresh = true)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var backend = EditorAssetBackend.Instance;
            var project = Project.Current;
            if (backend is null || project is null)
                return new AssetsDatabase.ModelPrefabMaterializeResult(false, 0, 0, Array.Empty<AssetsDatabase.ModelPrefabMaterializeItem>(), "No active project or EditorAssetBackend.");
            return AssetsDatabase.ModelPrefabMaterializer.MaterializeFromFile(backend, project.RootPath, recipesPath, refresh);
        });

    [McpServerTool(Name = "runtime_extract_anim_clips", UseStructuredContent = true)]
    [Description("Extract model-imported AnimationClip sub-assets referenced by an AnimatorController into standalone .anim files and remap the controller's references in place.")]
    public static Task<ExtractAnimClipsResult> ExtractAnimClips(
        MainThreadDispatcher dispatcher,
        [Description("Controller GUID or project-relative path (e.g. 'Assets/Migrated/Anim/Hero.controller').")] string controller)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var backend = EditorAssetBackend.Instance;
            if (backend is null)
                return new ExtractAnimClipsResult(false, 0, Array.Empty<string>(), new[] { "EditorAssetBackend is not available." });

            Guid ctrlGuid;
            if (!Guid.TryParse(controller, out ctrlGuid))
                ctrlGuid = backend.PathToGuid(controller);
            if (ctrlGuid == Guid.Empty)
                return new ExtractAnimClipsResult(false, 0, Array.Empty<string>(), new[] { $"Could not resolve AnimatorController '{controller}'." });

            AnimationClipExtractionService.BatchExtractionResult batch =
                AnimationClipExtractionService.ExtractAndRemapControllerClips(ctrlGuid);
            return new ExtractAnimClipsResult(
                batch.ErrorCount == 0,
                batch.ExtractedCount,
                batch.Extracted.Select(e => $"{e.ClipName} -> {e.ExtractedPath} ({e.ExtractedGuid:N})").ToArray(),
                batch.Errors.ToArray());
        });

    [McpServerTool(Name = "package_inspect", UseStructuredContent = true)]
    [Description("Inspect a .xenginepackage (Format v2 or legacy v1) against the currently open project: reads manifest metadata, 5-layer version/dependency/importer/schema compatibility, and 7-state conflict plan without mutating disk.")]
    public static Task<PackageInspectResult> PackageInspect(
        MainThreadDispatcher dispatcher,
        [Description("Path to the .xenginepackage archive file.")] string packagePath,
        [Description("Conflict policy preview: safe | overwrite | skip | copy (default: safe).")] string conflictPolicy = "safe",
        [Description("Optional Assets/-relative root folder prefix preview (e.g. 'ThirdParty/HeroPack').")] string? importRoot = null,
        [Description("Preview with Import as Copy (remap all GUIDs).")] bool remapGuids = false)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            PackageConflictPolicy policy;
            try { policy = PackageCliRunner.ParseConflictPolicy(conflictPolicy); }
            catch (Exception ex)
            {
                return new PackageInspectResult(
                    false, PackageCliRunner.ExitError, packagePath ?? "", Project.Current?.RootPath,
                    0, false, null, null, null, null, null, "", "", "", null, EngineVersion.Current.ToString(),
                    0, 0, 0, 0, 0, null, null,
                    Array.Empty<PackageDependencyView>(), Array.Empty<PackageInspectEntryView>(),
                    Array.Empty<PackageSettingsEntryView>(), ex.Message);
            }

            return PackageCliRunner.InspectWithOpenProject(
                new PackageInspectCliRequest
                {
                    PackagePath = packagePath,
                    ProjectPath = Project.Current?.RootPath,
                    ConflictPolicy = policy,
                    ImportRootPrefix = importRoot,
                    RemapAllGuids = remapGuids,
                },
                Project.Current,
                EditorAssetBackend.Instance);
        });

    [McpServerTool(Name = "package_export", UseStructuredContent = true)]
    [Description("Export selected project assets (with dependency closure, companions, script/.asmdef closure, UPM dependency records, and optional shareable ProjectSettings) into a Format v2 .xenginepackage archive.")]
    public static Task<PackageExportCliResult> PackageExport(
        MainThreadDispatcher dispatcher,
        [Description("Destination path for the exported .xenginepackage file.")] string outputPath,
        [Description("Comma/semicolon-separated Assets/-relative paths to export, or '*' for all project assets.")] string assetPaths,
        [Description("Include recursive asset, sub-asset, companion, and .meta dependencies (default: true).")] bool includeDependencies = true,
        [Description("Include referenced C# scripts and .asmdef closure (default: true).")] bool includeScripts = true,
        [Description("Include all shareable ProjectSettings/*.yaml files (default: false).")] bool includeProjectSettings = false,
        [Description("Optional comma/semicolon-separated ProjectSettings YAML file names to export.")] string? settingsFiles = null,
        [Description("Optional minimum supported engine version (e.g. '1.2.0-f1').")] string? minEngineVersion = null,
        [Description("Optional display name stored in package manifest.")] string? displayName = null,
        [Description("Optional package semantic version (default: '1.0.0').")] string? packageVersion = null,
        [Description("Optional author metadata.")] string? author = null,
        [Description("Optional description metadata.")] string? description = null,
        [Description("Optional logical package ID.")] string? packageId = null)
        => dispatcher.InvokeOnMainThreadAsync(async () =>
        {
            var project = Project.Current;
            var db = EditorAssetBackend.Instance;
            if (project is null || db is null)
            {
                return new PackageExportCliResult(
                    false, PackageCliRunner.ExitError, outputPath ?? "", 0, 0, 0, 0, 0,
                    Array.Empty<string>(), "No open project or initialized asset database.");
            }

            var req = new PackageExportCliRequest
            {
                ProjectPath = project.RootPath,
                OutputPath = outputPath,
                AssetPaths = PackageCliRunner.ParsePathList(assetPaths),
                IncludeDependencies = includeDependencies,
                IncludeScriptDependencies = includeScripts,
                IncludeAllShareableSettings = includeProjectSettings,
                SettingsFiles = string.IsNullOrWhiteSpace(settingsFiles)
                    ? null
                    : PackageCliRunner.ParsePathList(settingsFiles),
                MinEngineVersion = minEngineVersion,
                PackageId = packageId,
                DisplayName = displayName,
                PackageVersion = packageVersion,
                Author = author,
                Description = description,
            };
            return await PackageCliRunner.ExportWithOpenProjectAsync(project, db, req);
        });

    [McpServerTool(Name = "package_import", UseStructuredContent = true)]
    [Description("Transactionally import a .xenginepackage into the open project (stages, verifies SHA-256, runs schema/importer migrations, optional GUID remapping & root prefix, atomic commit with rollback, two-phase script recompile, and incremental asset refresh). Always inspect or pass dryRun=true first.")]
    public static Task<PackageImportCliResult> PackageImport(
        MainThreadDispatcher dispatcher,
        [Description("Path to the .xenginepackage archive file.")] string packagePath,
        [Description("Conflict policy: safe | overwrite | skip | copy (default: safe).")] string conflictPolicy = "safe",
        [Description("Optional Assets/-relative root folder prefix (e.g. 'ThirdParty/HeroPack').")] string? importRoot = null,
        [Description("Import as Copy: mint new GUIDs for all imported assets & sub-assets and rewrite internal references.")] bool remapGuids = false,
        [Description("Apply shareable ProjectSettings entries contained in the package (default: false).")] bool importSettings = false,
        [Description("Overwrite ProjectSettings files instead of additive merge where supported (default: false).")] bool settingsOverwrite = false,
        [Description("Explicit consent to import a package exported by a newer engine or newer importer/schema version.")] bool allowNewerEngine = false,
        [Description("Explicit override to force import when compatibility reports Incompatible.")] bool forceIncompatible = false,
        [Description("When true, stages, verifies checksums, and runs migration checks without writing to Assets/ or ProjectSettings/.")] bool dryRun = false)
        => dispatcher.InvokeOnMainThreadAsync(async () =>
        {
            var project = Project.Current;
            var db = EditorAssetBackend.Instance;
            if (project is null || db is null)
            {
                return new PackageImportCliResult(
                    false, PackageCliRunner.ExitError, packagePath ?? "", "", dryRun, false, "Unknown",
                    false, false, null, 0, 0, 0, 0, 0, 1, 0, false,
                    Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
                    Array.Empty<string>(), Array.Empty<string>(),
                    new[] { "No open project or initialized asset database." },
                    Array.Empty<PackageDiagnosticView>());
            }

            PackageConflictPolicy policy;
            try { policy = PackageCliRunner.ParseConflictPolicy(conflictPolicy); }
            catch (Exception ex)
            {
                return new PackageImportCliResult(
                    false, PackageCliRunner.ExitError, packagePath ?? "", project.RootPath, dryRun, false, "Unknown",
                    false, false, null, 0, 0, 0, 0, 0, 1, 0, false,
                    Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
                    Array.Empty<string>(), Array.Empty<string>(),
                    new[] { ex.Message },
                    Array.Empty<PackageDiagnosticView>());
            }

            var req = new PackageImportCliRequest
            {
                ProjectPath = project.RootPath,
                PackagePath = packagePath,
                ConflictPolicy = policy,
                ImportRootPrefix = importRoot,
                RemapAllGuids = remapGuids,
                ImportSettings = importSettings,
                SettingsOverwrite = settingsOverwrite,
                AllowNewerEngine = allowNewerEngine,
                ForceIncompatible = forceIncompatible,
                DryRun = dryRun,
            };
            return await PackageCliRunner.ImportWithOpenProjectAsync(project, db, req);
        });

    [McpServerTool(Name = "runtime_animation_bind", UseStructuredContent = true)]
    [Description("Bind the Animation window to a scene GameObject (and optional clip). identifier is the GameObject Guid; clipGuid is an optional AnimationClip asset Guid. Opens the Animation panel if needed.")]
    public static Task<AnimationBindResult> AnimationBind(
        MainThreadDispatcher dispatcher,
        [Description("GameObject Identifier (Guid) to bind as the animation root.")] string identifier,
        [Description("Optional AnimationClip asset Guid. When omitted, the first clip on the object's Animator/AnimationComponent is used.")] string? clipGuid = null)
        => dispatcher.InvokeOnMainThreadAsync(() => BindAnimationWindow(identifier, clipGuid));

    [McpServerTool(Name = "runtime_animation_record_key", UseStructuredContent = true)]
    [Description("Write a keyframe at the Animation window playhead (or an explicit time) for a bone channel (PosX..ScaleZ) or a generic float property. Lets an agent pose a bone and stamp a key. Opens/uses the live Animation window; clip must already be bound.")]
    public static Task<AnimationRecordKeyResult> AnimationRecordKey(
        MainThreadDispatcher dispatcher,
        [Description("Bone path relative to the animation root (e.g. Hips, Hips/Spine). Empty string is the root for generic properties.")] string path,
        [Description("Bone channel PosX/PosY/PosZ/RotX/RotY/RotZ/RotW/ScaleX/ScaleY/ScaleZ, a blendShape.<ShapeName> morph weight, or a generic property name (requires typeName).")] string channel,
        [Description("Keyframe value.")] float value,
        [Description("Optional time in seconds. When omitted, uses the Animation window playhead.")] float? time = null,
        [Description("Generic binding type name (e.g. DirectionalLight). Required when channel is not a TRS component.")] string? typeName = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            var app = EditorApplication.Instance;
            if (app == null)
                return new AnimationRecordKeyResult(false, 0f, path, channel, "EditorApplication is not running.");

            app.OpenPanel(typeof(AnimationClipWindow));
            if (app.FindOpenPanel(typeof(AnimationClipWindow)) is not AnimationClipWindow win)
                return new AnimationRecordKeyResult(false, 0f, path, channel, "Animation window could not be opened.");

            AnimationClip? clip = win.CurrentClip;
            if (clip == null)
                return new AnimationRecordKeyResult(false, win.PlaybackTime, path, channel, "No clip bound in the Animation window. Call runtime_animation_bind first.");
            if (AnimationWindowBinding.IsReadOnlyClip(clip))
                return new AnimationRecordKeyResult(false, win.PlaybackTime, path, channel, "Bound clip is read-only. Duplicate it before recording.");

            float t = time ?? win.PlaybackTime;
            if (t < 0f) t = 0f;
            bool ok = AnimationRecording.WriteKey(clip, win.CurrentRoot, path ?? "", channel, t, value, typeName);
            return new AnimationRecordKeyResult(ok, t, path, channel, ok ? null : "Could not write key (unknown channel or missing typeName).");
        });

    private static void CollectMenuPaths(AppMenuItem item, string parentPath, List<string> paths)
    {
        if (item.IsSeparator) return;
        string current = string.IsNullOrEmpty(parentPath) ? item.Label : parentPath + "/" + item.Label;
        if (item.OnClick is not null) paths.Add(current); // only leaves with an action
        foreach (var sub in item.SubItems)
        {
            CollectMenuPaths(sub, current, paths);
        }
    }

    private static AppMenuItem? FindMenuItem(string path)
    {
        string[] segments = path.Split('/');
        var current = MenuRegistry.RootMenus;
        AppMenuItem? found = null;
        foreach (string seg in segments)
        {
            found = null;
            foreach (var item in current)
            {
                if (item.Label == seg && !item.IsSeparator) { found = item; break; }
            }
            if (found is null) return null;
            current = found.SubItems;
        }
        return found;
    }

    private static int SeverityRank(string s) => s.Trim().ToLowerInvariant() switch
    {
        "success" => 0, "normal" or "info" => 1, "warning" or "warn" => 2,
        "error" => 3, "exception" => 4, _ => 1,
    };

    public sealed record LogEntry(string Severity, string Message, string? StackTrace, System.DateTimeOffset TimestampUtc);
    public sealed record LogsPage(int Returned, int TotalBuffered, IReadOnlyList<LogEntry> Logs);
    public sealed record RuntimeTaskView(string Title, string Detail, int Current, int Total, string Kind, long ElapsedMs);
    public sealed record RuntimeState(
        string SceneName, string? ScenePath, bool IsPlaying, int ObjectCount,
        bool IsOpeningProject, bool IsCompiling, bool IsImporting,
        IReadOnlyList<RuntimeTaskView> RunningTasks)
    {
        /// <summary>True for a windowless session, including offscreen capture.</summary>
        public bool IsHeadless { get; } = Application.IsHeadless;
        public long FrameCount { get; } = Time.FrameCount;
        public bool HasWindow { get; } = Window.InternalWindow != null;
        public string? GraphicsDevice { get; } = Graphics.Device?.Backend.ToString();
    }
    public sealed record PlaymodeResult(bool Succeeded, bool IsPlayingNow, string? Error);
    public sealed record RuntimeInputResult(bool Succeeded, string Action, string? Error);
    public sealed record RuntimeWaitResult(bool Succeeded, int Frames, double Seconds, string? Error);
    public sealed record RuntimeAssertionResult(bool Passed, string Kind, string Actual, string Expected, string? Error)
    {
        /// <summary>Stable assertion identity for evidence and retries.</summary>
        public string AssertionId => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{Kind}\n{Expected}")))[..16].ToLowerInvariant();

        public string? FailureReason => Passed ? null : Error ?? $"Expected '{Expected}', actual '{Actual}'.";
    }
    public sealed record RuntimeCaptureResult(
        bool Succeeded,
        IReadOnlyList<string> Paths,
        string? Error,
        int CapturedFrames = 0,
        int Width = 0,
        int Height = 0,
        string? FirstFrameHash = null,
        string? LastFrameHash = null);
    public sealed record LiveScene(string Name, int TotalObjects, IReadOnlyList<LiveObject> Roots);
    public sealed record LiveObject(string Identifier, string Name, int ChildCount, string Tag, int Layer);
    /// <summary>★ runtime_stats — Live rendering/perf counters from RenderStats.Last + frame-time history.</summary>
    public sealed record RenderStatsSnapshot(
        float FrameTimeMs, float ColorPassMs, float ShadowPassMs, float PostFxMs,
        /// <summary>Legacy field name; this is render-thread wait, not GPU execution time.</summary>
        float GpuWaitMs,
        int DrawCalls, int InstancedDrawCalls, int Batches, long Triangles, long Vertices,
        int RenderablesCollected, int RenderablesCulled, int RenderablesDrawn,
        int Cameras,
        int Lights, int DirectionalLights, int PointLights, int SpotLights,
        int ShadowDrawCalls, long ShadowTriangles, int ShadowPasses, int ShadowCasters,
        int ImageEffects, int ImageEffectPasses,
        int CommandBufferSubmissions, int ColorPassSubmissions, int ShadowPassSubmissions,
        int PostFxSubmissions, int FinalPassSubmissions, int UiSubmissions,
        int ClearOperations, int BlitOperations, long BlitPixels,
        long TransientRenderTargetBytes,
        int PrepassSubmissions, int PrepassSkipped,
        IReadOnlyList<float> RecentFrameTimesMs,
        string BackendName = "No device",
        bool GpuTimestampQueriesSupported = false,
        bool HardwareTimestampQueriesSupported = false,
        int ShadowPassesCached = 0,
        float? GpuFrameTimeMs = null,
        ulong? GpuFrameId = null,
        int SurfaceWidth = 0,
        int SurfaceHeight = 0,
        string DirtyReason = "unavailable",
        string SchedulerState = "unavailable",
        int UiDrawCalls = 0,
        long UiRenderTargetBytes = 0,
        long PresentCount = 0,
        float PresentWaitMs = 0f,
        double PresentFps = 0,
        double SustainedFps = 0,
        double CpuFrameMs = 0,
        long ManagedMemoryBytes = 0,
        long PrivateMemoryBytes = 0,
        long ManagedAllocatedBytes = 0,
        double CpuFrameTimeP50Ms = 0,
        double CpuFrameTimeP95Ms = 0,
        /// <summary>Renderers LOD groups left hidden for the camera that collected last.</summary>
        int LodRenderersHidden = 0,
        int StaticBatchGroups = 0,
        int StaticBatchInstances = 0,
        int DynamicBatchGroups = 0,
        int DynamicBatchInstances = 0,
        int StaticCollectionCacheHits = 0,
        int StaticCollectionCacheBuilds = 0,
        int StaticRegistryFullRebuilds = 0,
        int StaticRegistryPartialRebuilds = 0,
        long StaticInstanceUploadBytes = 0,
        int DynamicCollectionCacheHits = 0,
        int DynamicCollectionCacheBuilds = 0,
        double RenderCollectMs = 0,
        double StaticRegistryMs = 0,
        double ComponentCollectMs = 0,
        double MeshRendererCollectMs = 0,
        double SkinnedRendererCollectDetailedMs = 0,
        double ParticleCollectDetailedMs = 0,
        double OtherComponentCollectMs = 0,
        double LodUpdateMs = 0,
        double SkinnedCollectMs = 0,
        double ParticleCollectMs = 0,
        double SkinningUpdateMs = 0,
        double BoneTextureUploadMs = 0,
        int SkinnedPaletteRows = 0,
        int SkinnedPaletteUploads = 0,
        int ReflectionProbeCount = 0,
        bool AmbientReflectionFallback = false,
        /// <summary>Whether the active Game View has a live camera render target.</summary>
        bool GameViewHasRenderTarget = false,
        /// <summary>Camera image dimensions read from the active Game View render target.</summary>
        int GameViewRenderTargetWidth = 0,
        int GameViewRenderTargetHeight = 0,
        /// <summary>Visible dock-preview rectangle in Paper points.</summary>
        float GameViewDisplayWidth = 0f,
        float GameViewDisplayHeight = 0f,
        /// <summary>Game View scale in target pixels per Paper point.</summary>
        float GameViewDisplayScale = 0f,
        string GameViewMinFilter = "Linear",
        string GameViewMagFilter = "Linear");
    /// <summary>★ runtime_screenshot — PNG capture result (path + dimensions, or error).</summary>
    public sealed record ScreenshotResult(string? Path, int Width, int Height, string? Error);
    /// <summary>★ runtime_selection — selected objects + active, or an error.</summary>
    public sealed record SelectionResult(bool Succeeded, IReadOnlyList<SelectedObject> Selected, SelectedObject? Active, string? Error);
    public sealed record SelectedObject(string Identifier, string Name, string TypeName);
    /// <summary>★ runtime_menu — menu paths (list) or invoke result.</summary>
    public sealed record MenuResult(bool Succeeded, IReadOnlyList<string> Paths, string? Error);

    /// <summary>★ runtime_refresh — result of a forced asset-database refresh.</summary>
    public sealed record RefreshResult(bool Succeeded, int AssetCount, string Message);

    /// <summary>★ runtime_extract_anim_clips — batch extraction &amp; controller remap summary.</summary>
    public sealed record ExtractAnimClipsResult(
        bool Succeeded,
        int ExtractedCount,
        IReadOnlyList<string> Extracted,
        IReadOnlyList<string> Errors);

    /// <summary>★ runtime_animation_bind — Animation window (root, clip) binding.</summary>
    public sealed record AnimationBindResult(bool Succeeded, string? RootName, string? ClipName, bool ClipIsReadOnly, string? Error);

    /// <summary>★ runtime_animation_record_key — stamp a key at playhead or an explicit time.</summary>
    public sealed record AnimationRecordKeyResult(bool Succeeded, float Time, string Path, string Channel, string? Error);

    /// <summary>★ runtime_render_debug — Standard pipeline debugger snapshot.</summary>
    public sealed record RenderDebugResult(
        int DrawCalls, int RenderablesDrawn, int OverdrawProxy,
        int Lights, int DirectionalLights, int PointLights, int SpotLights,
        int ShadowCasters, int ShadowCascades,
        int EnqueuedPasses, int ExecutedPasses, int CulledGraphPasses,
        int CopyColorPasses, int CopyDepthPasses,
        int RtWidth, int RtHeight, bool OpaqueAllocated, bool PrepassAllocated,
        IReadOnlyList<string> PassEvents, IReadOnlyList<string> Features,
        IReadOnlyList<string> VolumeStack, IReadOnlyList<RenderDebugVolume> Volumes,
        RenderDebugRayTracing? RayTracing = null);

    public sealed record RenderDebugRayTracing(
        string HardwareTier, string ActiveBackend,
        int InstanceCount, int UniqueBlasCount,
        long AccelStructMemoryBytes, int ActiveEffectsMask,
        float SceneSyncMs, int DispatchRaysCount,
        int PathTraceAccumulatedSamples, string DebugView);

    public sealed record RenderDebugVolume(string Name, bool IsGlobal, float Weight, int Priority, bool Enabled);

    public sealed record MemorySnapshotResult(
        bool Succeeded,
        string Label,
        long WorkingSetBytes,
        long ManagedHeapBytes,
        long ManagedFragmentedBytes,
        long LohSizeBytes,
        long RhiTrackedBytes,
        long RhiAdapterBudgetBytes,
        long RhiAdapterUsageBytes,
        int LiveEngineObjectCount,
        int DisposedZombieCount,
        IReadOnlyList<MemoryManagedTypeStat>? TopManagedTypes,
        IReadOnlyList<MemoryRhiResourceStat>? TopRhiResources,
        IReadOnlyList<MemoryAuditStat>? Audits,
        string? Error);

    public sealed record MemoryManagedTypeStat(string TypeName, int InstanceCount, long ShallowBytes, long RetainedBytes, string SampleRootPath);
    public sealed record MemoryRhiResourceStat(string Name, string Category, long SizeBytes, int Width, int Height, string Format);
    public sealed record MemoryAuditStat(string Severity, string Category, string Title, long EstimatedWasteBytes, int AffectedCount);

    public sealed record ProfilerSnapshotResult(
        bool Succeeded,
        long FrameIndex,
        float CpuFrameMs,
        float GpuFrameMs,
        long MainThreadAllocBytes,
        int Gen0Collections,
        int Gen1Collections,
        int Gen2Collections,
        IReadOnlyDictionary<string, float>? CategoryMs,
        IReadOnlyList<string>? Threads,
        IReadOnlyList<ProfilerScopeStat>? TopScopes,
        IReadOnlyList<ProfilerGpuPassStat>? GpuPasses,
        IReadOnlyList<ProfilerCounterStat>? Counters,
        string? Error,
        string? ArchivePath = null);

    public sealed record ProfilerScopeStat(string Name, string Category, float TotalMs, int Calls, long GcAllocBytes);
    public sealed record ProfilerGpuPassStat(string Name, float DurationMs);
    public sealed record ProfilerCounterStat(string Name, string Category, string Unit, double Value);

    /// <summary>★ runtime_frame_debug — Frame Debugger status / tree / selected state.</summary>
    public sealed record FrameDebugResult(
        bool Succeeded,
        bool Enabled,
        bool Capturing,
        int SelectedEventIndex,
        int LeafEventCount,
        int DrawCount,
        string? CapturedAt,
        IReadOnlyList<FrameDebugEvent>? Events,
        FrameDebugSelected? Selected,
        string? Error,
        string CaptureScope = "GameRendering",
        bool CaptureStale = false,
        bool IndexMappingReliable = true,
        IReadOnlyList<string>? RenderTargets = null,
        float? TotalGpuTimeMs = null,
        bool HasEventSnapshot = false);

    public sealed record FrameDebugEvent(
        int Index, string Kind, string Label, string? CommandBufferName, string Scope = "None",
        float? GpuTimeMs = null);

    public sealed record BuildReportInspectResult(
        bool Succeeded,
        string ReportPath,
        string Target,
        string ProfileName,
        string Result,
        long TotalSizeBytes,
        double TotalTimeSeconds,
        int AssetCount,
        int TotalWarnings,
        int TotalErrors,
        IReadOnlyList<BuildReportStepStat>? Steps,
        IReadOnlyList<BuildReportRoleStat>? Roles,
        IReadOnlyList<BuildReportFileStat>? TopFiles,
        IReadOnlyList<BuildReportAssetStat>? TopAssets,
        BuildReportStrippingStat? Stripping,
        BuildReportDiffStat? Diff,
        string? Error);

    public sealed record BuildReportStepStat(string Name, int Depth, double DurationMs);
    public sealed record BuildReportRoleStat(string Role, long SizeBytes, int FileCount);
    public sealed record BuildReportFileStat(string RelativePath, string Role, long SizeBytes);
    public sealed record BuildReportAssetStat(string SourceAssetPath, string AssetType, long PackedSizeBytes);
    public sealed record BuildReportStrippingStat(
        int ProcessedScenes, int StrippedEditorOnlyGameObjects, int StrippedEditorOnlyComponents,
        int ShaderVariantsCollected, int ShaderVariantsStripped, int FilteredAssemblies);
    public sealed record BuildReportDiffStat(
        string BaselineLabel, string CurrentLabel,
        long DeltaTotalBytes, double DeltaTotalSeconds,
        int DeltaAssetCount, int DeltaShaderVariantsStripped,
        int ChangedFileCount, int ChangedAssetCount);

    public sealed record FrameDebugSelected(
        int Index, string Kind, string Label, string? CommandBufferName,
        string RtName, int RtWidth, int RtHeight, string RtFormat,
        string ShaderLabel, string ShaderAssetName,
        string? MeshName, string? MaterialName,
        string Topology, int IndexCount,
        IReadOnlyList<string> Textures,
        string? BatchKind = null,
        string? BatchBreakReason = null,
        float? GpuTimeMs = null,
        int SubMeshIndex = -1,
        int VertexCount = 0,
        int TriangleCount = 0,
        string? VertexLayout = null,
        string? ScissorRect = null,
        IReadOnlyList<string>? Keywords = null,
        IReadOnlyList<string>? GlobalKeywords = null,
        string? ColorMask = null,
        string? FillMode = null);
}
