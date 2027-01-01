#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_scene_close.cs
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static DialogModal Prompt(Scene target, bool remove)
{
    var dialog = SceneFileCommands.RequestClose(target, remove)
        ?? throw new InvalidOperationException($"Closed dirty scene without confirmation (remove={remove}).");
    Check(Modal.Contains(dialog) && EditorSceneManager.IsSceneDirty(target), "Closed before confirmation.");
    return dialog;
}

static void Click(DialogModal dialog, string key)
{
    foreach (var button in dialog.Buttons)
    {
        if (button.Label != Loc.Get(key)) continue;
        button.OnClick();
        return;
    }
    throw new InvalidOperationException($"Missing button: {key}");
}

var root = Directory.CreateTempSubdirectory("xengine-scene-close-");
try
{
    root.CreateSubdirectory("Assets");
    var project = Project.Open(root.FullName);
    project.SetActive(addToRecent: false);
    Loc.Configure(cfg => cfg.AddProvider(new EmbeddedResourceProvider(
        typeof(EditorApplication).Assembly, "XEngine.Editor.Resources.Locale")).SetLocale("zh"));

    string path = Path.Combine(project.AssetsPath, "Target.scene");
    foreach (bool remove in new[] { false, true })
    foreach (bool save in new[] { false, true })
    {
        var other = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single)!;
        var target = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive)!;
        Check(EditorSceneManager.SaveScene(target, "Target.scene"), "Could not create test scene.");
        string original = File.ReadAllText(path);
        if (!save) Check(EditorSceneManager.SetActiveScene(target), "Could not activate target.");
        EditorSceneManager.MarkSceneDirty(other);
        var obj = new GameObject("Unsaved");
        target.Add(obj);
        Undo.RegisterCreatedObject(obj, "Create unsaved object");
        Undo.FlushFrame();
        EditorSceneManager.MarkSceneDirty(target);
        Selection.Select(obj);

        Click(Prompt(target, remove), "common.cancel");
        Check(!Modal.IsOpen && EditorSceneManager.IsSceneDirty(target) && EditorSceneManager.IsSceneDirty(other),
            "Cancel changed the open scenes or their edits.");
        Check(Selection.IsSelected(obj) && Undo.CanUndo, "Cancel lost selection or undo history.");

        var dismissed = Prompt(target, remove);
        Modal.Remove(dismissed);
        Click(dismissed, "dialog.discard_scene");
        Check(EditorSceneManager.IsSceneDirty(target), "Dismissing the prompt discarded edits.");
        Click(Prompt(target, remove), save ? "menu.file.save_scene" : "dialog.discard_scene");
        Check(!Modal.IsOpen && EditorSceneManager.LoadedSceneCount == 1 && EditorSceneManager.IsSceneDirty(other),
            "Close affected another scene or waited for unrelated edits.");
        var slot = EditorSceneManager.FindSlotByPath("Target.scene");
        Check(remove ? slot == null : slot is { IsLoaded: false }, "Wrong remove/unload result.");
        Check((File.ReadAllText(path) != original) == save, "Wrong save/discard result.");
    }

    var active = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single)!;
    var untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive)!;
    Click(Prompt(untitled, true), "menu.file.save_scene");
    Check(FileDialog.IsOpen, "Untitled scene did not prompt for a path.");
    FileDialog.Close();
    Check(EditorSceneManager.IsSceneDirty(untitled), "Cancelling Save As removed the scene.");

    Click(Prompt(untitled, true), "menu.file.save_scene");
    FileDialog.Close(Directory.CreateDirectory(Path.Combine(project.AssetsPath, "Invalid.scene")).FullName);
    Check(EditorSceneManager.IsSceneDirty(untitled), "Failed Save As removed the scene.");

    Click(Prompt(untitled, true), "menu.file.save_scene");
    string saved = Path.Combine(project.AssetsPath, "New.scene");
    FileDialog.Close(saved);
    Check(File.Exists(saved) && EditorSceneManager.LoadedSceneCount == 1, "Save As did not complete removal.");

    var clean = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive)!;
    var item = new GameObject("Original");
    clean.Add(item);
    Check(EditorSceneManager.SaveScene(clean, "Clean.scene"), "Could not save clean scene.");
    // Inspector edits normally enter the undo history on the next frame.
    Undo.Snapshot(item);
    item.Name = "Pending";
    Click(Prompt(clean, false), "common.cancel");
    Check(item.Name == "Pending" && Undo.CanUndo, "Lost a pending Inspector edit.");

    static void EditAgain(Scene scene) => EditorSceneManager.MarkSceneDirty(scene);
    EditorSceneManager.SceneSaved += EditAgain;
    try { Click(Prompt(clean, false), "menu.file.save_scene"); }
    finally { EditorSceneManager.SceneSaved -= EditAgain; }
    Check(EditorSceneManager.IsSceneDirty(clean), "Closed over changes made by a save handler.");

    Check(EditorSceneManager.SaveScene(clean), "Could not save after the handler ran.");
    EditorSceneManager.MarkSceneDirty(active);
    SceneFileCommands.RequestClose(clean, removeScene: false);
    Check(!Modal.IsOpen && EditorSceneManager.LoadedSceneCount == 1 && EditorSceneManager.IsSceneDirty(active),
        "A clean scene prompted for unrelated changes.");

    bool switched = false;
    Click(SceneFileCommands.RequestSwitch(() => switched = true)!, "common.cancel");
    Check(!switched && EditorSceneManager.IsSceneDirty(active), "Cancel did not stop a scene switch.");
    Click(SceneFileCommands.RequestSwitch(() => switched = true)!, "dialog.discard_scene");
    Check(switched, "Explicit discard did not resume a scene switch.");
    Console.WriteLine("Scene removal and unloading confirmation passed.");
}
finally
{
    Scene.Unload();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}
