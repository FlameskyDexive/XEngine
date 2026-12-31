using System;
using System.Text.Json;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Ai.Server;
using XEngine.Async;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Runtime;
using XEngine.Runtime.Audio;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Core;

/// <summary>Single-project session. Simulation runs only during Play, rendering only on request.</summary>
internal static class HeadlessEditor
{
    internal static HeadlessPlaySession Session { get; } = new();

    internal static int Run(string? path, bool serve, bool ipc)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.Error.WriteLine("--headless requires --project <path>.");
            return 2;
        }

        // Reserve stdout before any scripts/importers run. MCP owns the underlying output stream.
        var output = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            Application.IsEditor = true;
            Application.IsHeadless = true;
            Application.IsPlaying = false;
            XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
            var project = Project.Open(path, exclusive: true);
            project.SetActive(addToRecent: false);
            EditorLog.Initialize(project.RootPath);
            BuiltInAssets.Initialize();
            ScriptAssemblyManager.LoadAssemblies(project);
            if (ScriptAssemblyManager.LastCompileError is { } error)
                throw new InvalidOperationException(error);
            EditorRegistries.Reinitialize();

            var assets = new EditorAssetBackend(project);
            try
            {
                assets.Initialize();
                EditorSceneManager.EnsureSceneLoaded();
                if (ipc)
                {
                    RunCliSession(project);
                    return 0;
                }
                if (!serve)
                {
                    output.WriteLine(JsonSerializer.Serialize(new
                    {
                        project = project.Name, assets = assets.AssetCount, scene = Scene.Current?.Name,
                        headless = Application.IsHeadless, window = Window.InternalWindow != null,
                        graphicsDevice = Graphics.Device != null, renderThread = Graphics.HasDedicatedRenderThread,
                        audio = AudioContext.IsInitialized, presents = Window.PresentCount
                    }));
                    return 0;
                }

                using var host = new AiServerHost(AiEditionDetector.Detect(project.RootPath), typeof(EditorRuntimeTools).Assembly)
                {
                    ToolFilter = SupportsTool
                };
                host.StartAsync().GetAwaiter().GetResult();
                try { host.Dispatcher.RunUntil(host.WaitUntilStoppedAsync(), Session.Tick); }
                finally { host.StopAsync().GetAwaiter().GetResult(); }
                return 0;
            }
            finally
            {
                try
                {
                    Session.Dispose();
                    Undo.Clear();
                    Scene.Unload();
                }
                finally
                {
                    try { assets.Dispose(); }
                    finally { if (Graphics.Device != null) Graphics.Dispose(); }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Headless editor failed: {ex}");
            return 1;
        }
        finally
        {
            EditorLog.Shutdown();
            Project.CloseCurrent();
            Application.IsHeadless = false;
            Console.SetOut(output);
        }
    }

    // Each CLI invocation has its own connection. Keep the project alive across disconnects
    // and release the lease only after an explicit, safe close.
    private static void RunCliSession(Project project)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EditorIpcServer? server = null;
        void Publish() => server?.Update("ready", EditorSceneManager.CurrentScenePath, Application.IsPlaying,
            Session.HasUnsavedEdits || PrefabEditingMode.IsEditing, false, false, Session.LastError);

        string? Control(string action)
        {
            if (action == "refresh") { Publish(); return null; }
            if (action == "_editor_focus") return "EDITOR_MODE_MISMATCH";
            if (action is not ("_editor_close" or "_editor_save_close")) return "UNKNOWN_ACTION";
            Undo.CommitNumericEdits();
            if (PrefabEditingMode.IsEditing || (Session.HasUnsavedEdits && action != "_editor_save_close"))
                return "EDITOR_DIRTY";
            Session.Stop();
            if (EditorSceneManager.IsDirty &&
                (action != "_editor_save_close" || !EditorSceneManager.Save() || EditorSceneManager.IsDirty))
                return "EDITOR_DIRTY";
            closed.TrySetResult();
            return null;
        }

        using (server = new EditorIpcServer(project.RootPath, "Headless",
            EditorLog.LogPath ?? System.IO.Path.Combine(project.LogsPath, "Editor.log"),
            AiEditionDetector.Detect(project.RootPath), false, Control, Session.Capture.Backend.ToString()))
        {
            server.Mount([typeof(EditorRuntimeTools).Assembly], SupportsTool);
            Publish();
            server.Dispatcher.RunUntil(closed.Task, Session.Tick);
        }
    }

    // No tools that require a window, panel, or continuously rendered frames.
    private static bool SupportsTool(string name) => name is
        "runtime_playmode" or "runtime_screenshot" or
        "runtime_health" or "runtime_state" or "runtime_logs" or "runtime_refresh" or
        "runtime_live_scene" or "runtime_scene_query" or "runtime_scene_file" or "runtime_prefab_file" or
        "runtime_object_get" or "runtime_object_create" or "runtime_object_modify" or
        "runtime_object_transform" or "runtime_object_duplicate" or "runtime_object_delete" or
        "runtime_component_types" or "runtime_component_add" or "runtime_component_set" or
        "runtime_component_remove" or "runtime_batch" or "runtime_undo";
}
