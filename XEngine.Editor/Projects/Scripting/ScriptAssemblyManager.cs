using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Projects.Scripting;

/// <summary>
/// Manages script assembly compilation, loading, and hot-reload.
/// Uses a collectible AssemblyLoadContext so assemblies can be fully unloaded
/// and replaced. A failed reload never terminates the host process.
/// </summary>
public static class ScriptAssemblyManager
{
    // File watchers run on worker threads. Consume only the request whose debounce expired.
    private static long _recompileAt;
    private static bool _isCompiling;
    private static ScriptCompiler.CompileResult? _pendingResult;
    private static bool _pendingHotReload;
    private static Core.Progress.ProgressHandle _updateCompileProgress;
    private const int DebounceMilliseconds = 1000;

    /// <summary>True while a watcher-triggered background compile is running (Unity's
    /// isCompiling): blocks Play-mode entry and shows the compiling progress card.</summary>
    public static bool IsCompiling => _isCompiling;
    internal static string? LastCompileError { get; private set; }
    private static string CompileError(ScriptCompiler.CompileResult result)
    {
        string text = string.IsNullOrWhiteSpace(result.Errors) ? result.Output : result.Errors;
        if (string.IsNullOrWhiteSpace(text)) return "Compilation failed. See Logs/Editor.log.";
        return text.Length > 4096 ? text[^4096..] : text;
    }

    private static long _reloadRequestedAt;
    internal static bool IsReloadPending => _pendingHotReload;

    internal readonly record struct LoadedAssemblyStamp(long Length, long LastWriteUtcTicks);

    private static AssemblyLoadContext? s_scriptContext;
    // Unload is irreversible. Only keep a weak handle for a later collection check,
    // never load new assemblies into a context that has started unloading.
    private static WeakReference? s_retiringContext;
    private static readonly List<Assembly> s_scriptAssemblies = [];
    private static readonly Dictionary<string, LoadedAssemblyStamp> s_loadedAssemblyStamps = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxGCAttempts = 10;

    // The GC verification loop runs synchronously inside Window.Update, so the OS message pump is
    // frozen while it spins. Without a wall-clock budget, ten full collections on a large editor
    // heap can stall the window for tens of seconds (Windows flags it "not responding"), and a
    // wedged finalizer can block GC.WaitForPendingFinalizers forever. Both are bounded here so a
    // persistent pin can be reported without an unbounded wait.
    private static readonly TimeSpan UnloadTimeBudget = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FinalizerWaitTimeout = TimeSpan.FromSeconds(5);

    // Plugin resolution state, refreshed each time assemblies are (re)loaded.
    private static readonly Dictionary<string, string> s_managedPlugins = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<PluginInfo> s_nativePlugins = [];
    private static DllImportResolver? s_nativeResolver;
    private static string s_pluginLoadDir = "";

    // The user assemblies' output folder. NuGet packages declared in Directory.Build.props are
    // copied here, so it is probed for dependencies the script context cannot resolve.
    private static string s_dependencyProbeDir = "";

    /// <summary>Signal that scripts have changed and need recompilation.</summary>
    public static void RequestRecompile()
    {
        Volatile.Write(ref _recompileAt, Environment.TickCount64 + DebounceMilliseconds);
    }

    // A save can precede the watcher notification (or still be in the debounce window).
    // Never enter Play with stale code, even if an external build updated the files first.
    internal static bool CanEnterPlayMode()
    {
        if (IsCompiling || IsReloadPending || IsStartupLoadInProgress) return false;
        if (Project.Current is not { } project) return true;
        if (!ScriptCompiler.IsCompilationStale(project) && !HasLoadedAssemblyChangedOnDisk(project))
            return LastCompileError == null;
        if (Volatile.Read(ref _recompileAt) == 0) RequestRecompile();
        return false;
    }

    /// <summary>Call once per frame. Triggers compilation after debounce period.</summary>
    public static void Update()
    {
        // Hot reload deferred one frame so the "Reloading assemblies…" busy dialog got presented
        // before the blocking save/unload/GC/restore sequence runs.
        if (_pendingHotReload)
        {
            if (Application.IsPlaying || PrefabEditingMode.IsEditing)
            {
                _pendingHotReload = false;
                GUI.Popups.BusyDialog.Close();
                RequestRecompile();
                return;
            }
            if (EditorApplication.Instance?.Ipc?.PrepareReload() == false)
            {
                if (Environment.TickCount64 - _reloadRequestedAt < 10000) return;
                _pendingHotReload = false;
                LastCompileError = "An editor tool did not finish during reload. Save the script again after it completes.";
                Runtime.Debug.LogError(LastCompileError);
                GUI.Popups.BusyDialog.Close();
                return;
            }
            _pendingHotReload = false;
            try
            {
                if (Project.Current is { } projectToReload && !TryHotReload(projectToReload))
                    Toasts.Warning(Loc.Get("progress.reload.failed"), Loc.Get("progress.reload.retry"), RequestRecompile);
            }
            finally
            {
                GUI.Popups.BusyDialog.Close();
            }
            return;
        }

        // Check if background compilation finished
        if (_pendingResult.HasValue)
        {
            // Do not leave the compilation card blocking the user from exiting a prefab stage.
            // Scheduling below checks for play and prefab editing again before touching the scene.
            var result = _pendingResult.Value;
            _pendingResult = null;
            LastCompileError = result.Success ? null : CompileError(result);
            _isCompiling = false;
            Core.Progress.EditorProgress.Finish(_updateCompileProgress, success: result.Success);
            _updateCompileProgress = default;
            EditorAssetBackend.Instance?.RefreshScriptInputWatchers();

            if (result.Success)
            {
                // A previous partial or external build can have changed loaded DLLs even if
                // this incremental compile found no work.
                if (result.RequiresReload || (Project.Current is { } current && HasLoadedAssemblyChangedOnDisk(current)))
                {
                    ScheduleHotReload("[ScriptAssemblyManager] Compilation successful. Attempting hot-reload...");
                    return;
                }
                else
                {
                    Runtime.Debug.LogSuccess("[ScriptAssemblyManager] Script assemblies unchanged.");
                }
            }
            else
            {
                Runtime.Debug.LogError("[ScriptAssemblyManager] Compilation failed. Fix errors and save to retry.");
            }
            return;
        }

        long due = Volatile.Read(ref _recompileAt);
        if (due == 0 || _isCompiling) return;
        if (Project.Current == null) return;

        // A frame-sliced asset-db initialization is mid-flight: importing scripts can request a
        // recompile, but starting it now would let a finished background compile trigger the
        // hot-reload sequence (scene save → unload → restore) while the database is half
        // initialized. The pending request stays queued and runs once the open completes.
        if (EditorAssetBackend.Instance is { IsInitializing: true }) return;

        // Only compile when the editor window is focused (don't spam while user is editing
        // externally). A --serve launch is driven by an agent over MCP and may stay unfocused or
        // minimized forever, so the focus gate would postpone its recompiles indefinitely.
        if (!Window.IsFocused && !Program.Serve && EditorApplication.Instance?.Ipc == null) return;

        // Never close a prefab stage (which can discard edits) to apply a script change.
        if (Application.IsPlaying || PrefabEditingMode.IsEditing) return;

        // Wait for debounce
        if (Environment.TickCount64 < due || Interlocked.CompareExchange(ref _recompileAt, 0, due) != due) return;

        var project = Project.Current;
        // The source set spans Assets and every resolved package root. In particular, a blank
        // project still has XGUI source because it is shipped with the Editor as a built-in package.
        bool hasCompilationSources = ScriptCompiler.HasCompilationSources(project);
        bool hasNuGetPackages = ScriptCompiler.ProjectDeclaresPackages(project);

        // Deleting the last script also needs to unload its old code.
        if (!hasCompilationSources && !hasNuGetPackages)
        {
            if (s_loadedAssemblyStamps.Count != 0)
            {
                ScheduleHotReload("[ScriptAssemblyManager] Last script removed. Attempting hot-reload...");
                return;
            }
            Runtime.Debug.Log("[ScriptAssemblyManager] No scripts or packages found, skipping compilation.");
            return;
        }

        // Staleness guard: a recompile request only means "sources may have changed", not "they
        // did". Requests arrive from file watchers (often redundant — the same save fires Changed
        // twice), from the initial asset scan's ScriptImporter (whose per-script mtime probe is a
        // cheap heuristic that misfires for package-only projects, where GameAssemblyPath never
        // exists), and from a build-profile or plugin .meta edit that touched no script at all.
        // Without this re-check, every one of those runs a full `dotnet build -t:Rebuild` (~dozens
        // of seconds across all package assemblies), which is exactly the "reopened the project but
        // it still takes minutes" symptom: the first open compiles once, then the initial scan
        // requests a second identical full compile. If nothing is actually stale, drop the request.
        if (hasCompilationSources && !ScriptCompiler.IsCompilationStale(project))
        {
            // An external build (IDE / CLI / agent) may have already updated the DLL on disk to
            // match the latest sources while this editor still holds the older copy in memory.
            if (HasLoadedAssemblyChangedOnDisk(project))
            {
                ScheduleHotReload("[ScriptAssemblyManager] Script assemblies changed on disk. Attempting hot-reload...");
                return;
            }
            LastCompileError = null;
            Runtime.Debug.Log("[ScriptAssemblyManager] Script assemblies are up to date; skipping recompile.");
            return;
        }

        _isCompiling = true;
        Runtime.Debug.Log(hasCompilationSources
            ? "[ScriptAssemblyManager] Starting compilation..."
            : "[ScriptAssemblyManager] Restoring packages...");

        // Unity-style compiling card: blocks editing while dotnet build runs on the background
        // thread, live per-assembly detail, auto-closes when the result lands.
        _updateCompileProgress = Core.Progress.EditorProgress.Start(
            Core.Progress.EditorProgressKind.Compile,
            Loc.Get("progress.compile.title"),
            total: 0,
            Core.Progress.EditorProgressVisibility.ImmediatePopup);

        // Notify [OnScriptCompile] listeners only when assemblies will actually reload.
        if (hasCompilationSources)
            Core.ScriptReloadCallbacks.InvokeScriptCompile();

        // Run on background thread result polled on main thread via _pendingResult
        Task.Run(() =>
        {
            try
            {
                _pendingResult = ScriptCompiler.CompileAll(project, p =>
                {
                    string detail = Loc.Get("launcher.progress.compiling",
                        new { assembly = p.AssemblyName, index = p.Index + 1, total = p.Total });
                    GUI.ProjectOpenProgress.SetDetail(detail);
                    Core.Progress.EditorProgress.Report(_updateCompileProgress, p.Index + 1, detail);
                });
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogError($"[ScriptAssemblyManager] Compilation exception: {ex.Message}");
                _pendingResult = new ScriptCompiler.CompileResult { Success = false, Errors = ex.Message };
            }
        });
    }

    // ================================================================
    //  Startup load (frame-paced open step 0)
    // ================================================================

    private enum StartupLoadState { Idle, Compiling }
    private static StartupLoadState _startupLoadState = StartupLoadState.Idle;
    private static ScriptCompiler.CompileResult? _startupCompileResult;
    private static Core.Progress.ProgressHandle _startupCompileProgress;

    /// <summary>True while the frame-paced startup load (open step 0) is mid-flight.</summary>
    public static bool IsStartupLoadInProgress => _startupLoadState != StartupLoadState.Idle;

    /// <summary>
    /// Frame-paced startup load for project-open step 0. The potentially minutes-long `dotnet
    /// build` of stale assemblies runs on a background thread (first call), so the editor keeps
    /// presenting frames — the startup/launcher screen shows live "Compiling …" detail instead of
    /// freezing the window. Subsequent calls return false until the compile finishes; then the
    /// assembly load (fast: DLL copy + LoadFromAssemblyPath) runs synchronously and the call
    /// returns true. Fresh DLLs load synchronously on the first call, exactly like before.
    /// </summary>
    public static bool StartupLoadStep(Project project)
    {
        if (_startupLoadState == StartupLoadState.Idle)
        {
            LastCompileError = null;
            if (!ScriptCompiler.IsCompilationStale(project))
            {
                Core.StartupTrace.Time("Scripts.LoadAssemblies", () => LoadAssembliesCore(project));
                return true;
            }

            _startupLoadState = StartupLoadState.Compiling;
            _startupCompileResult = null;
            _startupCompileProgress = Core.Progress.EditorProgress.Start(
                Core.Progress.EditorProgressKind.Compile,
                Loc.Get("progress.compile.title"),
                total: 0,
                Core.Progress.EditorProgressVisibility.StatusBarOnly);
            Runtime.Debug.Log("[ScriptAssemblyManager] Starting background startup compilation...");
            Task.Run(() =>
            {
                try
                {
                    _startupCompileResult = ScriptCompiler.CompileAll(project, p =>
                    {
                        GUI.ProjectOpenProgress.Report(Loc.Get("launcher.progress.compiling",
                            new { assembly = p.AssemblyName, index = p.Index + 1, total = p.Total }), p.Index, p.Total);
                        Core.Progress.EditorProgress.Report(_startupCompileProgress, p.Index + 1,
                            Loc.Get("launcher.progress.compiling",
                                new { assembly = p.AssemblyName, index = p.Index + 1, total = p.Total }));
                    });
                }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"[ScriptAssemblyManager] Startup compilation exception: {ex.Message}");
                    _startupCompileResult = new ScriptCompiler.CompileResult { Success = false, Errors = ex.Message };
                }
            });
            return false;
        }

        if (_startupLoadState == StartupLoadState.Compiling)
        {
            if (_startupCompileResult == null)
                return false; // background compile still running

            _startupLoadState = StartupLoadState.Idle;
            var result = _startupCompileResult;
            _startupCompileResult = null;
            Core.Progress.EditorProgress.Finish(_startupCompileProgress, success: result is { Success: true });
            _startupCompileProgress = default;

            if (result is { Success: true })
            {
                // Just compiled: do not check again, a second compile here would freeze the window.
                Core.StartupTrace.Time("Scripts.LoadAssemblies", () => LoadCompiledAssemblies(project));
            }
            else
            {
                // Historical failure behavior: log and keep editing without script assemblies —
                // LoadAssembliesCore would re-run the same compile synchronously otherwise.
                LastCompileError = result.HasValue ? CompileError(result.Value) : "Startup compilation failed";
                Runtime.Debug.LogError($"[ScriptAssemblyManager] Startup compilation failed: {result?.Errors}");
            }
            return true;
        }

        return true;
    }

    // ================================================================
    //  Recompile (file-watch driven)
    // ================================================================

    // ================================================================
    //  Assembly Enumeration
    // ================================================================

    public static IReadOnlyList<Assembly> GetScriptAssemblies() => s_scriptAssemblies;

    /// <summary>
    /// Returns all assemblies that registries should scan:
    /// script assemblies first (so hot-reloaded types are found), then default context.
    /// </summary>
    public static IEnumerable<Assembly> GetAllRelevantAssemblies()
    {
        foreach (var asm in s_scriptAssemblies)
            yield return asm;
        foreach (var asm in AssemblyLoadContext.Default.Assemblies)
            yield return asm;
    }

    /// <summary>
    /// Enumerates all types from all relevant assemblies (engine + scripts).
    /// Safely handles <see cref="ReflectionTypeLoadException"/>.
    /// </summary>
    public static IEnumerable<Type> GetAllTypes()
    {
        foreach (var assembly in GetAllRelevantAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray()!;
            }
            catch { continue; }

            foreach (var type in types)
                yield return type;
        }
    }

    // ================================================================
    //  Loading
    // ================================================================

    /// <summary>Load all pre-built user assemblies into a collectible AssemblyLoadContext.</summary>
    public static void LoadAssemblies(Project project)
        => Core.StartupTrace.Time("Scripts.LoadAssemblies", () => LoadAssembliesCore(project));

    private static void LoadAssembliesCore(Project project)
    {
        LastCompileError = null;
        // A freshly created project may have no manifest entry or Assets script, while the Editor
        // distribution still contributes built-in package assemblies (for example XGUI). Compile
        // those package sources before probing DLLs; otherwise the first editor launch silently
        // skips the package and only a later file-system change would load it.
        //
        // Staleness matters as much as existence: after a built-in package version bump the old
        // DLLs still sit in Library/ScriptAssemblies, so a missing-file check alone would load
        // outdated package code on every startup (and a --serve launch never recovers, because the
        // at-runtime recompile path requires window focus plus a file-watcher event).
        if (ScriptCompiler.IsCompilationStale(project))
        {
            var compile = ScriptCompiler.CompileAll(project, static p =>
                GUI.ProjectOpenProgress.SetDetail(
                    Loc.Get("launcher.progress.compiling", new { assembly = p.AssemblyName, index = p.Index + 1, total = p.Total })));
            if (!compile.Success)
            {
                LastCompileError = CompileError(compile);
                Runtime.Debug.LogError($"[ScriptAssemblyManager] Initial package compilation failed: {compile.Errors}");
                return;
            }
        }
        LoadCompiledAssemblies(project);
    }

    private static void LoadCompiledAssemblies(Project project, List<string>? assemblyPaths = null)
    {
        RefreshPluginResolution(project);
        assemblyPaths ??= ScriptCompiler.GetEditorAssemblyPaths(project);

        if (s_scriptContext == null)
        {
            s_scriptContext = new AssemblyLoadContext("XEngineScripts", isCollectible: true);
            // Resolve managed plugin dependencies of user assemblies (engine assemblies fall back
            // to the default context automatically; plugins are not in any context yet).
            s_scriptContext.Resolving += ResolveManagedPlugin;
        }

        // Load every produced user assembly in dependency order.
        foreach (var dll in assemblyPaths)
            LoadAssembly(dll, Path.GetFileNameWithoutExtension(dll));
    }

    /// <summary>Snapshot the project's plugins so the resolvers can satisfy user-assembly imports.</summary>
    private static void RefreshPluginResolution(Project project)
    {
        s_managedPlugins.Clear();
        s_nativePlugins.Clear();
        s_pluginLoadDir = Path.Combine(project.ScriptAssemblyPath, ".loaded");
        s_dependencyProbeDir = project.ScriptAssemblyPath;

        foreach (var plugin in PluginScanner.ScanAll(project))
        {
            if (plugin.IsManaged)
                s_managedPlugins[Path.GetFileNameWithoutExtension(plugin.FileName)] = plugin.AbsolutePath;
            else
                s_nativePlugins.Add(plugin);
        }

        s_nativeResolver ??= ResolveNativePlugin;
    }

    private static Assembly? ResolveManagedPlugin(AssemblyLoadContext context, AssemblyName name)
    {
        if (name.Name == null) return null;

        // Managed plugins shipped with the project (Assets/ or a package) win.
        if (s_managedPlugins.TryGetValue(name.Name, out var path) && File.Exists(path))
        {
            Assembly? plugin = LoadUnlockedCopy(context, path, name.Name, "plugin");
            if (plugin != null) return plugin;
        }

        // Then the dependencies MSBuild put next to the user assemblies: NuGet packages declared in
        // Directory.Build.props. Only the user assembly itself is copied into this context, so
        // without this probe a script that references such a package loads with an unresolvable
        // dependency - game code calling into the package fails at run time, and a Tests assembly
        // that uses a test framework takes the whole project open down with it during type scanning.
        if (!string.IsNullOrEmpty(s_dependencyProbeDir))
        {
            string candidate = Path.Combine(s_dependencyProbeDir, name.Name + ".dll");
            if (File.Exists(candidate))
                return LoadUnlockedCopy(context, candidate, name.Name, "dependency");
        }

        return null;
    }

    /// <summary>
    /// Copies <paramref name="sourcePath"/> into the unlocked load directory under a unique name
    /// and loads that copy into <paramref name="context"/>, so the source stays writable for
    /// rebuilds. <paramref name="kind"/> only labels the copy.
    /// </summary>
    private static Assembly? LoadUnlockedCopy(AssemblyLoadContext context, string sourcePath, string assemblyName, string kind)
    {
        try
        {
            // Copy to the unlocked .loaded directory (under ScriptAssemblies, NOT under Assets, so it
            // is never rescanned as a plugin) so the source file stays writable.
            string tempDir = string.IsNullOrEmpty(s_pluginLoadDir)
                ? Path.Combine(Path.GetDirectoryName(sourcePath)!, ".loaded")
                : s_pluginLoadDir;
            Directory.CreateDirectory(tempDir);
            string tempPath = Path.Combine(tempDir, $"{assemblyName}_{kind}_{Guid.NewGuid():N}.dll");
            File.Copy(sourcePath, tempPath, true);
            return context.LoadFromAssemblyPath(tempPath);
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[ScriptAssemblyManager] Failed to resolve {kind} '{assemblyName}': {ex.Message}");
            return null;
        }
    }

    private static IntPtr ResolveNativePlugin(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        string requested = libraryName;
        foreach (var plugin in s_nativePlugins)
        {
            string stem = Path.GetFileNameWithoutExtension(plugin.FileName);
            if (stem.StartsWith("lib", StringComparison.Ordinal)) stem = stem[3..];

            bool matches = plugin.FileName.Equals(requested, StringComparison.OrdinalIgnoreCase)
                || stem.Equals(requested, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileNameWithoutExtension(plugin.FileName).Equals(requested, StringComparison.OrdinalIgnoreCase);

            if (matches && NativeLibrary.TryLoad(plugin.AbsolutePath, out IntPtr handle))
                return handle;
        }
        return IntPtr.Zero;
    }

    private static void ScheduleHotReload(string message)
    {
        if (Application.IsPlaying || PrefabEditingMode.IsEditing)
        {
            RequestRecompile();
            return;
        }

        if (System.Diagnostics.Debugger.IsAttached)
        {
            LastCompileError = "Script changes pending. Detach the debugger and use Assets > Refresh to apply them.";
            Runtime.Debug.LogWarning("[ScriptAssemblyManager] " + LastCompileError);
            return;
        }

        Runtime.Debug.Log(message);

        // Show the busy dialog and defer the blocking reload to the next frame so it
        // gets presented first (Unity's "Reloading…" phase; the GC loop pumps OS
        // messages so the window stays movable throughout).
        _reloadRequestedAt = Environment.TickCount64;
        _pendingHotReload = true;
        GUI.Popups.BusyDialog.Show(Loc.Get("progress.reload.title"));
    }

    internal static bool HasLoadedAssemblyChangedOnDisk(Project project)
        => HasAssemblyStampChanged(s_loadedAssemblyStamps, ScriptCompiler.GetEditorAssemblyPaths(project));

    internal static bool HasAssemblyStampChanged(
        IReadOnlyDictionary<string, LoadedAssemblyStamp> loadedStamps,
        IEnumerable<string> diskAssemblyPaths)
    {
        // The build plan has one path per assembly. A removed unit may leave its old DLL
        // on disk, so compare the plan itself as well as the files still in it.
        int matched = 0;
        foreach (string dll in diskAssemblyPaths)
        {
            string fullPath = Path.GetFullPath(dll);
            var info = new FileInfo(fullPath);
            if (!info.Exists || !loadedStamps.TryGetValue(fullPath, out var stamp)
                || stamp.Length != info.Length
                || stamp.LastWriteUtcTicks != info.LastWriteTimeUtc.Ticks)
            {
                return true;
            }
            matched++;
        }
        return matched != loadedStamps.Count;
    }

    private static void LoadAssembly(string dllPath, string label)
    {
        if (!File.Exists(dllPath) || s_scriptContext == null) return;

        try
        {
            // Copy to a unique temp path so the original stays unlocked for recompilation
            string tempDir = Path.Combine(Path.GetDirectoryName(dllPath)!, ".loaded");
            Directory.CreateDirectory(tempDir);

            // Purge leftover files from previous sessions
            foreach (var f in Directory.EnumerateFiles(tempDir))
                try { File.Delete(f); } catch { }

            string stem = Path.GetFileNameWithoutExtension(dllPath);
            string tempPath = Path.Combine(tempDir, $"{stem}_{Guid.NewGuid():N}.dll");
            File.Copy(dllPath, tempPath, true);

            // Also copy the .pdb so stack traces resolve to user source lines
            string pdbPath = Path.ChangeExtension(dllPath, ".pdb");
            if (File.Exists(pdbPath))
            {
                try { File.Copy(pdbPath, Path.ChangeExtension(tempPath, ".pdb"), true); } catch { }
            }

            var asm = s_scriptContext.LoadFromAssemblyPath(Path.GetFullPath(tempPath));
            s_scriptAssemblies.Add(asm);
            string fullDllPath = Path.GetFullPath(dllPath);
            var dllInfo = new FileInfo(fullDllPath);
            if (dllInfo.Exists)
                s_loadedAssemblyStamps[fullDllPath] = new LoadedAssemblyStamp(dllInfo.Length, dllInfo.LastWriteTimeUtc.Ticks);

            // CLR runs [ModuleInitializer] methods lazily — on the first *code* access to the
            // module — and a freshly loaded game assembly may never be touched before gameplay
            // code relies on it (e.g. a bootstrapper subscribing to Scene.OnSceneLoaded from
            // [ModuleInitializer] would silently never run). Honor the attribute's contract the
            // way an exe reference load would: run every module initializer explicitly.
            foreach (var module in asm.GetModules())
            {
                try { System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(module.ModuleHandle); }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"[ScriptAssemblyManager] Module initializer of {Path.GetFileName(dllPath)} threw: {ex.Message}");
                }
            }

            // Let this assembly's P/Invokes resolve against the project's native plugins.
            if (s_nativeResolver != null && s_nativePlugins.Count > 0)
                try { NativeLibrary.SetDllImportResolver(asm, s_nativeResolver); } catch { }

            Runtime.Debug.Log($"[ScriptAssemblyManager] Loaded {label} assembly: {Path.GetFileName(dllPath)}");
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[ScriptAssemblyManager] Failed to load {label} assembly: {ex.Message}");
        }
    }

    // ================================================================
    //  Unloading
    // ================================================================

    /// <summary>
    /// Unload the script assembly context, then verify it is truly gone via a forced GC loop.
    /// Returns false if the old generation still has live references. The strong reference to the context
    /// is confined entirely to <see cref="UnloadContext"/>: this method only ever holds the
    /// <see cref="WeakReference"/>, so no live local roots the context across the GC loop.
    /// </summary>
    /// <remarks>
    /// AggressiveOptimization matters here, not just NoInlining: this method runs once per reload,
    /// so it would otherwise be jitted at Tier0, where every stack slot that ever held an object
    /// reference is reported live for the whole method. That is exactly how the previous version
    /// pinned the context - the <c>foreach (var asm in s_scriptAssemblies)</c> temp stayed on the
    /// frame through the GC loop (gcdump root: [local vars] → RuntimeAssembly → LoaderAllocator),
    /// so every hot-reload failed. With full opts the JIT tracks lifetimes precisely.
    /// Only access the weak assembly targets after the GC loop has finished.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool UnloadScriptAssemblies()
    {
        if (s_scriptContext == null && s_retiringContext == null)
            return true;

        var previous = PrepareAssembliesForUnload();
        WeakReference weakCtx = s_retiringContext ?? UnloadContext();

        // An unload either succeeds within the first couple of iterations or a real pin exists.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        int attempts = 0;
        for (; attempts < MaxGCAttempts && weakCtx.IsAlive; attempts++)
        {
            if (stopwatch.Elapsed >= UnloadTimeBudget)
            {
                break;
            }

            GC.Collect();

            // Bounded finalizer wait: a blocked finalizer (native interop deadlock, user finalizer)
            // would otherwise freeze the main thread forever.
            Task.Run(() => GC.WaitForPendingFinalizers()).Wait(FinalizerWaitTimeout);

            GC.Collect();

            // Keep the OS queue drained so the window answers move/resize while the loop spins
            // (the busy dialog itself only repaints between phases).
            XEngine.Runtime.Window.PumpOsMessages();
        }

        if (weakCtx.IsAlive)
        {
            // The old types are still visible to AppDomain and Echo. Loading a second set with
            // the same names could bind scene components to the wrong version. Keep the existing
            // ones available for editing and check for collection again on the next refresh.
            s_retiringContext = weakCtx;
            for (int i = 0; i < previous.Length; i++)
                if (previous[i].TryGetTarget(out var assembly))
                    s_scriptAssemblies.Add(assembly);
            Debug.LogWarning($"[ScriptAssemblyManager] Script context still alive after {attempts} GC attempts " +
                             $"({stopwatch.Elapsed.TotalSeconds:F1}s). Check script threads, timers and callbacks.");
            HoldForRootDiagnostics();
            return false;
        }

        s_retiringContext = null;
        s_loadedAssemblyStamps.Clear();
        Debug.Log("[ScriptAssemblyManager] Unload successful.");
        return true;
    }

    /// <summary>
    /// Opt-in diagnostic for a pinned script context: with <c>XENGINE_HOTRELOAD_HOLD_SECONDS</c> set
    /// the process stays alive (OS queue pumped) for that long after the unload verdict, so a heap
    /// dump can be taken while the collectible context is still rooted
    /// (<c>dotnet-dump collect -p PID</c>, then <c>dumpheap -type LoaderAllocator</c> / <c>gcroot</c>).
    /// Without the variable editing resumes immediately.
    /// </summary>
    private static void HoldForRootDiagnostics()
    {
        string? raw = Environment.GetEnvironmentVariable("XENGINE_HOTRELOAD_HOLD_SECONDS");
        if (string.IsNullOrEmpty(raw) || !int.TryParse(raw, out int seconds) || seconds <= 0) return;
        Debug.LogWarning($"[ScriptAssemblyManager] Holding process {Environment.ProcessId} for {seconds}s for heap-dump root diagnostics (XENGINE_HOTRELOAD_HOLD_SECONDS).");
        var hold = System.Diagnostics.Stopwatch.StartNew();
        while (hold.Elapsed.TotalSeconds < seconds)
        {
            XEngine.Runtime.Window.PumpOsMessages();
            System.Threading.Thread.Sleep(50);
        }
    }

    /// <summary>
    /// Preserve load order without keeping any scripts alive across the collection check.
    /// Keep the old disk stamps until collection succeeds so Assets > Refresh can retry.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Assembly>[] PrepareAssembliesForUnload()
    {
        var previous = new WeakReference<Assembly>[s_scriptAssemblies.Count];
        for (int i = 0; i < previous.Length; i++)
        {
            var assembly = s_scriptAssemblies[i];
            previous[i] = new WeakReference<Assembly>(assembly);
            TypeDescriptor.Refresh(assembly);
        }
        s_scriptAssemblies.Clear();
        return previous;
    }

    /// <summary>
    /// Nulls the static field and unloads the context. The only strong reference to the context
    /// lives in this method's <c>ctx</c> local, which goes out of scope on return so the caller's
    /// GC loop can collect it. NoInlining keeps that local out of the caller's stack frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UnloadContext()
    {
        AssemblyLoadContext ctx = s_scriptContext!;
        s_scriptContext = null;
        var weak = new WeakReference(ctx);
        ctx.Unload();
        return weak;
    }

    // ================================================================
    //  Hot-Reload
    // ================================================================

    /// <summary>Check if compiled assemblies exist for this project.</summary>
    public static bool HasScriptAssemblies(Project project)
        => Directory.Exists(project.ScriptAssemblyPath)
           && Directory.EnumerateFiles(project.ScriptAssemblyPath, "*.dll").Any();

    /// <summary>
    /// Apply compiled scripts in process. Keep the scene intact until the snapshot succeeds,
    /// then restore it even when the previous assembly context cannot yet be collected.
    /// </summary>
    internal static bool TryHotReload(Project project)
    {
        var app = EditorApplication.Instance;
        bool released = false;
        bool initialized = false;
        bool hasSnapshot = false;
        bool dirty = EditorSceneManager.IsSceneDirty(Scene.Current);
        try
        {
            if (Application.IsPlaying || PrefabEditingMode.IsEditing || ScriptCompiler.IsCompilationStale(project))
            {
                RequestRecompile();
                app?.ResumeIpcAfterCancelledReload();
                return true;
            }

            // Detect missing or invalid external build outputs before unloading working code.
            var paths = ScriptCompiler.GetEditorAssemblyPaths(project);
            for (int i = 0; i < paths.Count; i++)
                if (!string.Equals(AssemblyName.GetAssemblyName(paths[i]).Name,
                        Path.GetFileNameWithoutExtension(paths[i]), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unexpected assembly identity in {paths[i]}");

            hasSnapshot = SaveSceneForReload(project);
            if (Window.InternalWindow != null)
                app?.SaveProjectState();
            XEngine.Runtime.Window.PumpOsMessages();

            released = true;
            app?.ReleaseScriptReferences();
            bool unloaded = UnloadScriptAssemblies();
            if (unloaded)
            {
                XEngine.Runtime.Window.PumpOsMessages();
                LoadCompiledAssemblies(project, paths);
            }

            app?.ReinitializeAfterReload();
            initialized = true;
            if (unloaded)
                EditorAssetBackend.Instance?.ReimportStalePostprocessorAssets();

            XEngine.Runtime.Window.PumpOsMessages();
            RestoreAfterReload(app, project, hasSnapshot, dirty);
            if (!unloaded)
            {
                LastCompileError = "Previous scripts still referenced. Release the references and use Assets > Refresh.";
                return false;
            }
            if (s_scriptAssemblies.Count != paths.Count)
            {
                LastCompileError = "Some script assemblies failed to load. See Logs/Editor.log and retry with Assets > Refresh.";
                return false;
            }

            Importers.AssetPostprocessorPipeline.DispatchAllAssets(
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
                didDomainReload: true);

            LastCompileError = null;
            Runtime.Debug.LogSuccess("[ScriptAssemblyManager] Hot-reload successful!");
            return true;
        }
        catch (Exception ex)
        {
            LastCompileError = $"Hot-reload failed: {ex.Message}";
            Runtime.Debug.LogError($"[ScriptAssemblyManager] {LastCompileError}\n{ex.StackTrace}");
            try
            {
                if (!released)
                    app?.ResumeIpcAfterCancelledReload();
                else
                {
                    if (!initialized)
                        app?.ReinitializeAfterReload();
                    if (Scene.Current == null && hasSnapshot)
                        RestoreAfterReload(app, project, true, dirty);
                }
            }
            catch (Exception recoveryError)
            {
                Runtime.Debug.LogError($"[ScriptAssemblyManager] Recovery failed: {recoveryError.Message}. Snapshot: {project.AutoSaveScenePath}");
            }
            return false;
        }
    }

    private static void RestoreAfterReload(EditorApplication? app, Project project, bool hasSnapshot, bool dirty)
    {
        if (hasSnapshot)
        {
            app?.RestoreAutoSavedScene(project.AutoSaveScenePath);
            if (Scene.Current == null || File.Exists(project.AutoSaveScenePath))
                throw new InvalidOperationException($"Could not restore the scene from {project.AutoSaveScenePath}");
            EditorSceneManager.SetSceneDirty(Scene.Current, dirty);
        }
        app?.RestoreSelectionAfterReload();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SaveSceneForReload(Project project)
    {
        var scene = Scene.Current;
        if (scene == null) return false;

        Guid savedId = scene.AssetID;
        EchoObject echo;
        try
        {
            scene.AssetID = Guid.Empty;
            echo = Serializer.Serialize(scene) ?? throw new InvalidOperationException("Could not serialize the active scene.");
        }
        finally { scene.AssetID = savedId; }

        File.WriteAllText(project.AutoSaveScenePath, echo.WriteToString());

        string? originalPath = EditorSceneManager.CurrentScenePath;
        string sidecar = (originalPath ?? "") + "\n" + savedId.ToString();
        File.WriteAllText(project.AutoSaveScenePath + ".meta", sidecar);

        // Persist full multi-scene layout when >1 scenes (or unloaded stubs) are open.
        string multiPath = project.AutoSaveScenePath + ".multiscene";
        if (EditorSceneManager.SceneCount > 1)
        {
            var multiSnap = EditorSceneManager.CaptureMemorySnapshot();
            var root = EchoObject.NewCompound();
            root["activeIndex"] = new EchoObject(multiSnap.ActiveIndex);
            var list = EchoObject.NewList();
            for (int i = 0; i < multiSnap.Entries.Count; i++)
            {
                var e = multiSnap.Entries[i];
                var item = EchoObject.NewCompound();
                item["path"] = new EchoObject(e.Path ?? "");
                item["displayName"] = new EchoObject(e.DisplayName);
                item["isLoaded"] = new EchoObject(e.IsLoaded);
                item["isDirty"] = new EchoObject(e.IsDirty);
                item["guid"] = new EchoObject(e.AssetGuid.ToString());
                if (e.SerializedScene != null)
                    item["scene"] = e.SerializedScene;
                list.ListAdd(item);
            }
            root["entries"] = list;
            File.WriteAllText(multiPath, root.WriteToString());
        }
        else if (File.Exists(multiPath))
        {
            File.Delete(multiPath);
        }
        return true;
    }
}
