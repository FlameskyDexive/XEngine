using System;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Interactive scene commands shared by File, Hierarchy, shortcuts and Project.</summary>
internal static class SceneFileCommands
{
    internal static bool CanSwitch => Project.Current != null && !Application.IsPlaying && !PrefabEditingMode.IsEditing;

    internal static void New() => RequestSwitch(EditorSceneManager.NewScene);

    internal static void Open(string path)
        => RequestSwitch(() => EditorSceneManager.OpenScene(path));

    internal static void ChooseScene()
    {
        if (CanSwitch) ChooseScenePath(Open);
    }

    internal static void ChooseScenePath(Action<string> onSelected)
    {
        if (Project.Current is not { } project) return;
        EditorApplication.OpenFileDialog(FileDialogMode.Open, path =>
        {
            if (!ReferenceEquals(project, Project.Current) || !TryScenePath(project, path, out var relative)
                || !relative.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)) return;
            onSelected(relative);
        }, project.AssetsPath, ["*.scene"], [Loc.Get("editor.filter_scene")]);
    }

    internal static DialogModal? RequestSwitch(Action switchScene)
    {
        if (!CanSwitch) return null;
        Undo.CommitNumericEdits();
        if (!EditorSceneManager.IsDirty || Scene.Current == null)
        {
            switchScene();
            return null;
        }

        var project = Project.Current;
        var scene = Scene.Current;
        var version = EditorSceneManager.ChangeVersion;
        bool StillCurrent() => CanSwitch && ReferenceEquals(project, Project.Current)
            && ReferenceEquals(scene, Scene.Current) && version == EditorSceneManager.ChangeVersion;

        var message = Loc.Get("dialog.unsaved_scene_body", new { name = scene.Name });
        var dialog = Modal.Custom(Loc.Get("dialog.unsaved_scene"),
            paper => Origami.Label(paper, "scene_changes", message).Show(), 450);
        dialog.Button(Loc.Get("menu.file.save_scene"), () =>
        {
            Modal.Remove(dialog);
            if (StillCurrent()) Save(false, switchScene);
        }, OrigamiVariant.Primary);
        dialog.Button(Loc.Get("dialog.discard_scene"), () =>
        {
            Modal.Remove(dialog);
            if (StillCurrent()) switchScene();
        });
        dialog.Button(Loc.Get("common.cancel"), () => Modal.Remove(dialog));
        return dialog;
    }

    internal static void Save(bool saveAs = false, Action? afterSave = null)
    {
        if (Project.Current is not { } project || Scene.Current is not { } scene || Application.IsPlaying) return;
        if (PrefabEditingMode.IsEditing)
        {
            if (!saveAs) PrefabEditingMode.Save();
            return;
        }
        bool StillCurrent() => CanSwitch && ReferenceEquals(project, Project.Current) && ReferenceEquals(scene, Scene.Current);
        void Complete(bool saved)
        {
            if (saved && StillCurrent() && !EditorSceneManager.IsDirty) afterSave?.Invoke();
        }

        if (!saveAs && EditorSceneManager.CurrentScenePath != null)
        {
            Complete(EditorSceneManager.Save());
            return;
        }

        EditorApplication.OpenFileDialog(FileDialogMode.Save, path =>
        {
            if (!StillCurrent() || !TryScenePath(project, path, out var relative)) return;
            if (!relative.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)) relative += ".scene";
            if (!EditorSceneManager.SaveAs(relative)) return;
            Toasts.Success(Loc.Get("save.saved"), Loc.Get("save.scene", new { name = scene.Name }));
            Complete(true);
        }, project.AssetsPath, ["*.scene"], [Loc.Get("editor.filter_scene")]);
    }

    private static bool TryScenePath(Project project, string? path, out string relative)
    {
        relative = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        relative = Path.GetRelativePath(project.AssetsPath, path).Replace('\\', '/');
        if (!Path.IsPathRooted(relative) && relative is not ("." or "..")
            && !relative.StartsWith("../", StringComparison.Ordinal) && !relative.Contains("/../", StringComparison.Ordinal))
            return true;
        Toasts.Warning(Loc.Get("editor.filter_scene"), Loc.Get("dialog.scene_in_assets"));
        return false;
    }
}
