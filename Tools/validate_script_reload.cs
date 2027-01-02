#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// Run in an isolated temp directory. No window, native renderer, or restart fallback.
using System.Reflection;
using System.Runtime.CompilerServices;
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.Build;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Projects.Settings;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

Environment.SetEnvironmentVariable("XENGINE_NPM_DISABLE", "1");
Application.IsEditor = true;
Application.IsPlaying = false;
Application.IsHeadless = true;
XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("script-reload-");
try
{
    PackageManager.BuiltInPackagesPathOverride = root.CreateSubdirectory("BuiltIns").FullName;
    root.CreateSubdirectory("Game/Assets");
    var project = Project.Open(Path.Combine(root.FullName, "Game"));
    project.SetActive(addToRecent: false);
    EditorRegistries.Initialize();
    var settings = EditorRegistries.GetSettings<BuildSettings>();
    bool earlySave = false;
    OnLog recordSave = (message, _, _) => earlySave |= message.Contains("SaveSettings skipped", StringComparison.Ordinal);
    Debug.OnLog += recordSave;
    try
    {
        var defines = ScriptCompiler.GetEditorPlatformDefines().Split(';');
        Check(defines.Contains("XENGINE_DESKTOP"), "Startup lost desktop defines");
        Check(!earlySave && settings.PlatformProfiles.Count == 0, "Reading startup defines created or saved a profile");
        var profile = settings.GetProfile<DesktopBuildProfile>(typeof(DesktopBuildPipeline));
        profile.ScriptingDefineSymbols.Add("RELOAD_TEST_DEFINE");
        Check(ScriptCompiler.GetEditorPlatformDefines().Split(';').Contains("RELOAD_TEST_DEFINE"),
            "Existing platform defines were ignored");
        settings.PlatformProfiles.Clear();
    }
    finally { Debug.OnLog -= recordSave; }
    File.WriteAllText(Path.Combine(root.FullName, "NuGet.Config"),
        "<configuration><packageSources><clear /></packageSources></configuration>");
    string script = Path.Combine(project.AssetsPath, "ReloadProbe.cs");
    File.WriteAllText(script, "public sealed class ReloadProbe : XEngine.Runtime.MonoBehaviour { public object Target; }");
    var compile = ScriptCompiler.CompileAll(project);
    Check(compile.Success && compile.RequiresReload, compile.Errors + compile.Output);
    Check(ScriptAssemblyManager.HasLoadedAssemblyChangedOnDisk(project), "First DLL ignored");
    compile = ScriptCompiler.CompileAll(project);
    Check(compile.Success && !compile.RequiresReload, "Unchanged sources triggered a reload");

    var app = new EditorApplication();
    typeof(EditorApplication).GetProperty("Instance")!.SetValue(null, app);
    var main = new Paper(new TestRenderer(), 240, 160, new FontAtlasSettings());
    var detached = new Paper(new TestRenderer(), 240, 160, new FontAtlasSettings());
    var primary = new EditorSurfaceHost(0, new DockSpace(DockNode.Leaf()), default);
    var secondary = new EditorSurfaceHost(1, new DockSpace(DockNode.Leaf()), default);
    const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
    typeof(Game).GetField("_paper", fields)!.SetValue(app, main);
    typeof(EditorApplication).GetField("_mainSurfaceHost", fields)!.SetValue(app, primary);
    typeof(EditorSurfaceHost).GetField("_paper", fields)!.SetValue(secondary, detached);
    Check(app.Workspace.RegisterHost(primary) && app.Workspace.RegisterHost(secondary), "Surface registration");
    BuiltInAssets.Initialize();
    ScriptAssemblyManager.LoadAssemblies(project);
    app.ReinitializeAfterReload();
    PopulateCaches(main, detached);
    EditorSceneManager.CurrentScenePath = "Scenes/Unsaved.scene";
    EditorSceneManager.MarkDirty();
    Selection.ActiveObject = Scene.Current!.AllObjects.Single();
    CheckBlockedSnapshot(project);
    File.WriteAllText(script, "public sealed class ReloadProbe : XEngine.Runtime.MonoBehaviour { public object Target; public int NewField; }");
    compile = ScriptCompiler.CompileAll(project);
    Check(compile.Success && compile.RequiresReload, "Changed script did not recompile");
    CheckPinnedReload(project);
    // The original reference is now out of scope. A regular Assets > Refresh should retry
    // even though the compiled assembly on disk is already up to date.
    ScriptAssemblyManager.RequestRecompile();
    Thread.Sleep(1100);
    ScriptAssemblyManager.Update();
    Check(ScriptAssemblyManager.IsReloadPending, "Refresh did not schedule the retry");
    ScriptAssemblyManager.Update();
    Check(!ScriptAssemblyManager.IsReloadPending && ScriptAssemblyManager.LastCompileError == null,
        "Refresh failed after releasing the pin");
    CheckRestored(true);
    for (int round = 0; round < 3; round++)
    {
        Check(!ScriptAssemblyManager.HasLoadedAssemblyChangedOnDisk(project), "Unchanged on disk");
        PopulateCaches(main, detached);
        if (round == 2)
        {
            File.Move(script, script + ".disabled");
            Check(File.Exists(project.GameAssemblyPath) && ScriptAssemblyManager.HasLoadedAssemblyChangedOnDisk(project),
                "Removed unit with leftover DLL ignored");
        }
        Check(ScriptAssemblyManager.TryHotReload(project), $"Pinned script context in round {round}");
        Check(Scene.Current != null && !File.Exists(project.AutoSaveScenePath), "Scene was not restored");
        Check(main.ElementCount == 1 && detached.ElementCount == 1, "Stale frame callbacks");
    }
    Check(ScriptAssemblyManager.GetScriptAssemblies().Count == 0, "Deleted script reloaded");
    main.Canvas.Dispose();
    detached.Canvas.Dispose();
    Console.WriteLine("PASS blocked snapshot, play deferral, pinned context, retry without restarting, dirty scene, selection, repeated unload, undo, UI callbacks and last script removal");
}
finally
{
    root.Delete(recursive: true);
}

// Keep collectible locals off the stack during the GC loop.
[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckBlockedSnapshot(Project project)
{
    var scene = Scene.Current!;
    var id = scene.AssetID = Guid.NewGuid();
    Directory.CreateDirectory(project.AutoSaveScenePath);
    try
    {
        Check(!ScriptAssemblyManager.TryHotReload(project), "Reload proceeded after a failed snapshot");
        Check(ReferenceEquals(scene, Scene.Current) && scene.AssetID == id && EditorSceneManager.IsDirty,
            "Failed snapshot changed the scene");
    }
    finally { Directory.Delete(project.AutoSaveScenePath); }
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckPinnedReload(Project project)
{
    var previous = ScriptAssemblyManager.GetScriptAssemblies().Single();
    int pid = Environment.ProcessId;
    ScriptAssemblyManager.RequestRecompile();
    Thread.Sleep(1100);
    Application.IsPlaying = true;
    try
    {
        ScriptAssemblyManager.Update();
        Check(!ScriptAssemblyManager.IsReloadPending && !ScriptAssemblyManager.IsCompiling, "Reload scheduled during play");
    }
    finally { Application.IsPlaying = false; }
    ScriptAssemblyManager.Update();
    Check(ScriptAssemblyManager.IsReloadPending, "Request lost on leaving play mode");
    ScriptAssemblyManager.Update();
    Check(Environment.ProcessId == pid && !ScriptAssemblyManager.IsReloadPending &&
        ScriptAssemblyManager.LastCompileError?.Contains("referenced") == true,
        "Expected the editor to stay open and report the pin");
    Check(ReferenceEquals(previous, ScriptAssemblyManager.GetScriptAssemblies().Single()),
        "The pinned context was mixed with a new generation");
    Check(ScriptAssemblyManager.HasLoadedAssemblyChangedOnDisk(project), "Stale assembly marked as applied");
    CheckRestored(false);
    GC.KeepAlive(previous);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckRestored(bool updated)
{
    var go = Scene.Current!.AllObjects.Single();
    var type = ScriptAssemblyManager.GetScriptAssemblies().Single().GetType("ReloadProbe", true)!;
    Check(go.GetComponents().Any(c => c.GetType() == type) && (type.GetField("NewField") != null) == updated,
        "Wrong script generation");
    Check(EditorSceneManager.CurrentScenePath == "Scenes/Unsaved.scene" && EditorSceneManager.IsDirty &&
        ReferenceEquals(go, Selection.ActiveObject), "Unsaved edit state or selection lost");
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void PopulateCaches(Paper main, Paper detached)
{
    var type = ScriptAssemblyManager.GetScriptAssemblies().Single().GetType("ReloadProbe", true)!;
    if (Scene.Current == null)
    {
        var scene = new Scene();
        var go = new GameObject("Probe");
        go.AddComponent(type);
        scene.Add(go);
        Scene.Load(scene);
    }
    Check(Scene.Current!.AllObjects.Single().GetComponents().Any(c => c.GetType() == type), "Script was not restored");
    Undo.RelinkSceneReferences(Scene.Current);

    main.BeginFrame(.016f);
    main.Box("pooled").OnClick(type, static (captured, _) => GC.KeepAlive(captured));
    main.Box("tail").OnClick(_ => GC.KeepAlive(type));
    main.EndFrame();
    main.BeginFrame(.016f);
    main.Box("active").OnClick(_ => GC.KeepAlive(type));
    main.EndFrame();
    detached.BeginFrame(.016f);
    detached.Box("detached").OnClick(_ => GC.KeepAlive(type));
    detached.EndFrame();
}

sealed class TestRenderer : ICanvasRenderer
{
    public object CreateTexture(uint width, uint height) => new Int2((int)width, (int)height);
    public Int2 GetTextureSize(object texture) => (Int2)texture;
    public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
    public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> drawCalls) { }
    public void Dispose() { }
}
