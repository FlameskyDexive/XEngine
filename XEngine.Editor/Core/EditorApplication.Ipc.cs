using System;
using System.IO;
using XEngine.Ai.Harness;
using XEngine.Ai.Server;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Runtime;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Core;

public partial class EditorApplication
{
    internal EditorIpcServer? Ipc { get; private set; }
    private bool _ipcSceneOpened;
    private bool _agentPlay;
    private string? _expectedScene;

    private static bool HasUnsavedChanges => EditorSceneManager.IsDirty || PrefabEditingMode.IsEditing ||
        SpriteEditRegistry.HasUnsavedChanges();

    internal void EnterAgentPlayMode()
    {
        _agentPlay = true;
        try { EnterPlayMode(); }
        finally { _agentPlay = false; }
    }

    private void BuildIpcMenu(ContextBuilder menu)
    {
        if (Program.Serve || Project.Current == null)
        {
            menu.Item(Program.Serve ? "MCP via stdio" : "Open a project to enable IPC", () => { }, false);
            return;
        }
        menu.Item(Project.Current.Name, () => Toasts.Info("Project", Project.Current.RootPath));
        if (Ipc is { } server)
        {
            var state = server.State;
            menu.Item($"{state.GraphicsBackend} · {state.Status} · PID {state.Pid}", () => Toasts.Info("Instance", state.InstanceId));
            menu.Item($"{server.ToolCount} tools · {server.SessionCount} active IPC sessions", () => { }, false);
            menu.Item(Program.AllowEval ? "C# Eval enabled" : "C# Eval disabled", () => { }, false);
            if (state.LastError is { } error)
                menu.Item("Show last error", () => Toasts.Warning("AI / MCP", error));
            menu.Separator();
        }
        menu.Item(Ipc == null ? "Enable IPC for this session" : "Restart IPC listener", () =>
        {
            if (Ipc is { IsIdle: false } || ScriptAssemblyManager.IsReloadPending) return;
            StopIpc();
            StartIpc(manual: true);
            _ipcSceneOpened = true;
            MountIpcTools();
            UpdateIpc();
        }, !ProjectOpenProgress.IsActive && Ipc is not { IsIdle: false });

        menu.Separator();
        CliInstallStatus cliStatus = CliInstaller.Status();
        string cliLabel = cliStatus.Installed && cliStatus.InUserPath
            ? "Update 'xengine' CLI in PATH (installed)"
            : "Install 'xengine' CLI to PATH";
        menu.Item(cliLabel, () =>
        {
            CliInstallResult res = CliInstaller.Install();
            if (res.Success)
                Toasts.Info("xengine CLI", res.PathHint ?? $"Installed to {res.ShimDirectory}");
            else
                Toasts.Warning("xengine CLI", res.Error ?? "Installation failed.");
        });

        menu.Item("Refresh Project AI Harness", () =>
        {
            HarnessInstallResult res = HarnessInstaller.Install(Project.Current.RootPath);
            if (res.Success)
                Toasts.Info("AI Harness", $"Installed {res.Skills.Count} skills in {Project.Current.Name}.");
            else
                Toasts.Warning("AI Harness", res.Error ?? "Harness refresh failed.");
        });

        WorkflowPackListResult packs = WorkflowPackCatalog.List(Project.Current.RootPath);
        if (packs.Packs.Count > 0)
        {
            menu.Separator();
            foreach (WorkflowPackDescriptor pack in packs.Packs)
            {
                string packId = pack.Id;
                bool isEnabled = pack.Enabled;
                string label = isEnabled
                    ? $"Disable Workflow Pack: {pack.Name}"
                    : $"Enable Workflow Pack: {pack.Name}";
                menu.Item(label, () =>
                {
                    WorkflowPackToggleResult res = isEnabled
                        ? WorkflowPackCatalog.Disable(Project.Current.RootPath, packId)
                        : WorkflowPackCatalog.Enable(Project.Current.RootPath, packId);
                    if (res.Success)
                        Toasts.Info("Workflow Pack", $"{(isEnabled ? "Disabled" : "Enabled")} '{pack.Name}'.");
                    else
                        Toasts.Warning("Workflow Pack", res.Error ?? $"Failed to update '{pack.Name}'.");
                });
            }
        }
    }

    internal void ResumeIpcAfterCancelledReload()
    {
        // PrepareReload cancelled the current tool lifetime before the snapshot was attempted.
        if (Ipc == null) return;
        Ipc.Unmount();
        MountIpcTools();
    }

    private void MountIpcTools()
    {
        if (Ipc == null) return;
        try { Ipc.Mount(McpToolAssemblyScan.Collect()); }
        catch (Exception e)
        {
            StopIpc();
            Runtime.Debug.LogWarning($"Failed to register editor IPC tools: {e.Message}");
        }
    }

    private void StartIpc(bool manual = false)
    {
        if (Ipc != null || Program.Serve || Project.Current is not { } project) return;
        if (!manual && !Program.Ipc && !File.Exists(Path.Combine(project.RootPath, ".xengine", "ipc.enabled"))) return;
        try
        {
            string last = Path.Combine(project.LibraryPath, "LastScene.txt");
            _expectedScene = !manual && File.Exists(last) ? File.ReadAllText(last).Trim().Replace('\\', '/') : null;
            Ipc = new EditorIpcServer(project.RootPath, Runtime.Graphics.BackendDevice!.Backend.ToString(),
                EditorLog.LogPath ?? Path.Combine(project.LogsPath, "Editor.log"),
                ResolveAiEdition(), Program.AllowEval, HandleIpc);
        }
        catch (Exception e)
        {
            Runtime.Debug.LogWarning($"Editor IPC unavailable: {e.Message}");
            if (manual) Toasts.Warning("AI / MCP", e.Message);
        }
    }

    private void StopIpc()
    {
        Ipc?.Dispose();
        Ipc = null;
        _ipcSceneOpened = false;
    }

    private void UpdateIpc()
    {
        if (Ipc == null) return;
        bool compiling = ScriptAssemblyManager.IsCompiling || ScriptAssemblyManager.IsStartupLoadInProgress;
        bool importing = EditorAssetBackend.Instance is { IsInitializing: true };
        string? error = ScriptAssemblyManager.LastCompileError;
        string phase = ScriptAssemblyManager.IsReloadPending ? "reloading"
            : compiling ? "compiling" : error != null ? "compile_failed"
            : importing ? "importing" : !_ipcSceneOpened || ProjectOpenProgress.IsActive ? "loading"
            : Runtime.Resources.Scene.Current == null ? "loading_scene" : "ready";
        if (phase == "ready" && !string.IsNullOrEmpty(_expectedScene))
        {
            if (EditorSceneManager.CurrentScenePath == null)
            {
                phase = "scene_failed";
                error = $"Could not restore {_expectedScene}. Open a scene manually.";
            }
            else _expectedScene = null;
        }
        Ipc.Update(phase, EditorSceneManager.CurrentScenePath, Application.IsPlaying, HasUnsavedChanges, compiling, importing, error);
    }

    private string? HandleIpc(string action)
    {
        if (action == "refresh") { UpdateIpc(); return null; }
        if (action == "_editor_focus")
        {
            Window.InternalWindow.Focus();
            return null;
        }
        if (ScriptAssemblyManager.IsReloadPending || ProjectOpenProgress.IsActive) return "EDITOR_BUSY";
        Undo.CommitNumericEdits();
        if (PrefabEditingMode.IsEditing || SpriteEditRegistry.HasUnsavedChanges()) return "EDITOR_DIRTY";
        if (EditorSceneManager.IsDirty && action != "_editor_save_close") return "EDITOR_DIRTY";
        if (Application.IsPlaying) ExitPlayMode();
        if (EditorSceneManager.IsDirty &&
            (action != "_editor_save_close" || !EditorSceneManager.Save() || EditorSceneManager.IsDirty))
            return "EDITOR_DIRTY";
        Game.Quit();
        return null;
    }
}
