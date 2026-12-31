using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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

    internal static void NewAdditive()
    {
        if (!CanSwitch) return;
        EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Additive);
    }

    internal static void Open(string path)
        => RequestSwitch(() => EditorSceneManager.OpenScene(path, OpenSceneMode.Single));

    internal static void OpenAdditive(string path)
    {
        if (!CanSwitch) return;
        EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
    }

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
        var dirtySlots = EditorSceneManager.GetDirtySceneSlots();
        if (dirtySlots.Count == 0 || Scene.Current == null)
        {
            switchScene();
            return null;
        }

        var project = Project.Current;
        var scene = Scene.Current;
        var version = EditorSceneManager.ChangeVersion;
        bool StillCurrent() => CanSwitch && ReferenceEquals(project, Project.Current)
            && ReferenceEquals(scene, Scene.Current) && version == EditorSceneManager.ChangeVersion;

        string message;
        if (dirtySlots.Count == 1)
        {
            message = Loc.Get("dialog.unsaved_scene_body", new { name = dirtySlots[0].DisplayName });
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine("The following scenes have unsaved changes:");
            for (int i = 0; i < dirtySlots.Count; i++)
                sb.Append("  - ").AppendLine(dirtySlots[i].DisplayName);
            message = sb.ToString().TrimEnd();
        }

        var dialog = Modal.Custom(Loc.Get("dialog.unsaved_scene"),
            paper => Origami.Label(paper, "scene_changes", message).Show(), 460);
        dialog.Button(dirtySlots.Count > 1 ? "Save All" : Loc.Get("menu.file.save_scene"), () =>
        {
            Modal.Remove(dialog);
            if (!StillCurrent()) return;
            SaveDirtyScenesThen(dirtySlots, switchScene);
        }, OrigamiVariant.Primary);
        dialog.Button(Loc.Get("dialog.discard_scene"), () =>
        {
            Modal.Remove(dialog);
            if (StillCurrent()) switchScene();
        });
        dialog.Button(Loc.Get("common.cancel"), () => Modal.Remove(dialog));
        return dialog;
    }

    private static void SaveDirtyScenesThen(List<EditorSceneSlot> dirtySlots, Action afterSave)
    {
        // Save all dirty scenes with paths immediately; prompt Save As for the first untitled one if any.
        for (int i = 0; i < dirtySlots.Count; i++)
        {
            EditorSceneSlot slot = dirtySlots[i];
            if (slot.Scene == null || slot.Scene.IsDisposed || !slot.IsDirty) continue;
            if (!string.IsNullOrEmpty(slot.Path))
            {
                if (!EditorSceneManager.SaveScene(slot.Scene, slot.Path))
                    return;
            }
            else
            {
                SaveScene(slot.Scene, saveAs: true, afterSave: () => SaveDirtyScenesThen(dirtySlots, afterSave));
                return;
            }
        }
        if (!EditorSceneManager.IsDirty)
            afterSave();
    }

    internal static void Save(bool saveAs = false, Action? afterSave = null)
        => SaveScene(Scene.Current, saveAs, afterSave);

    internal static void SaveAll()
    {
        if (Project.Current == null || Application.IsPlaying) return;
        if (PrefabEditingMode.IsEditing)
        {
            PrefabEditingMode.Save();
            return;
        }
        var dirtySlots = EditorSceneManager.GetDirtySceneSlots();
        if (dirtySlots.Count == 0)
        {
            Save();
            return;
        }
        SaveDirtyScenesThen(dirtySlots, static () => { });
    }

    internal static void SaveScene(Scene? targetScene, bool saveAs = false, Action? afterSave = null)
    {
        if (Project.Current is not { } project || targetScene is not { IsDisposed: false } scene || Application.IsPlaying) return;
        if (PrefabEditingMode.IsEditing)
        {
            if (!saveAs) PrefabEditingMode.Save();
            return;
        }

        EditorSceneSlot? slot = EditorSceneManager.FindSlot(scene);
        string? existingPath = slot?.Path ?? (ReferenceEquals(scene, Scene.Current) ? EditorSceneManager.CurrentScenePath : null);
        bool StillValid() => CanSwitch && ReferenceEquals(project, Project.Current) && !scene.IsDisposed;

        if (!saveAs && !string.IsNullOrEmpty(existingPath))
        {
            if (EditorSceneManager.SaveScene(scene, existingPath) && StillValid())
                afterSave?.Invoke();
            return;
        }

        EditorApplication.OpenFileDialog(FileDialogMode.Save, path =>
        {
            if (!StillValid() || !TryScenePath(project, path, out var relative)) return;
            if (!relative.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)) relative += ".scene";
            if (!EditorSceneManager.SaveScene(scene, relative)) return;
            Toasts.Success(Loc.Get("save.saved"), Loc.Get("save.scene", new { name = scene.Name }));
            afterSave?.Invoke();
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
