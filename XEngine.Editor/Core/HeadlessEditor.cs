using System;
using System.Text.Json;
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

/// <summary>Single-project edit session. No Game.Run, GUI startup, render loop or Play Mode.</summary>
internal static class HeadlessEditor
{
    internal static int Run(string? path, bool serve)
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
                try { host.Dispatcher.RunUntil(host.WaitUntilStoppedAsync()); }
                finally { host.StopAsync().GetAwaiter().GetResult(); }
                return 0;
            }
            finally
            {
                try
                {
                    Undo.Clear();
                    Scene.Unload();
                }
                finally { assets.Dispose(); }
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

    // Only synchronous editor operations that do not require frames, panels or a graphics device.
    private static bool SupportsTool(string name) => name is
        "runtime_health" or "runtime_state" or "runtime_logs" or "runtime_refresh" or
        "runtime_live_scene" or "runtime_scene_query" or "runtime_scene_file" or "runtime_prefab_file" or
        "runtime_object_get" or "runtime_object_create" or "runtime_object_modify" or
        "runtime_object_transform" or "runtime_object_duplicate" or "runtime_object_delete" or
        "runtime_component_types" or "runtime_component_add" or "runtime_component_set" or
        "runtime_component_remove" or "runtime_batch" or "runtime_undo";
}
