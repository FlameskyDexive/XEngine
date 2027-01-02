// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Animation;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.AnimationEditor;

public static partial class SpriteAnimationUtility
{
    public static bool IsEditable(Guid clip)
    {
        var db = EditorAssetBackend.Instance;
        return clip != Guid.Empty && db != null && !db.TryGetParentGuid(clip, out _) &&
               db.GetEntry(clip) is { } entry && entry.Guid == clip &&
               entry.Path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) &&
               Project.Current?.TryGetEditableAssetPath(entry.Path, out _) == true;
    }

    public static Guid SaveClip(string name, IReadOnlyList<SpriteAnimationFrame> frames, float frameRate,
        bool loop, Guid existingClip = default, string? folder = null, bool saveAsCopy = false)
    {
        var db = RequireEditor();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Enter an animation name.");

        AnimationClip copy;
        if (existingClip == Guid.Empty)
            copy = CreateClip(name, frames, frameRate, loop);
        else
        {
            if (db.Get(existingClip) is not AnimationClip source)
                throw new InvalidOperationException($"Cannot load animation '{name}'.");
            // Work on a copy so a failed save never leaves the imported instance half-edited.
            copy = AnimationWindowBinding.DuplicateClip(source);
            copy.Name = name;
            SetFrames(copy, frames, frameRate, loop);
            if (!saveAsCopy && IsEditable(existingClip))
            {
                if (!AnimationAssetEditorUtil.Save(copy, db.GetEntry(existingClip)!))
                    throw new InvalidOperationException($"Could not save '{name}'.");
                return existingClip;
            }
        }
        return CreateAsset(db, copy, folder);
    }

    private static EditorAssetBackend RequireEditor()
    {
        if (Application.IsPlaying)
            throw new InvalidOperationException("Exit Play mode before editing sprite animations.");
        return EditorAssetBackend.Instance ?? throw new InvalidOperationException("Open a project first.");
    }

    private static Guid CreateAsset(EditorAssetBackend db, EngineObject asset, string? folder)
    {
        const string extension = ".anim";
        var project = Project.Current ?? throw new InvalidOperationException("Open a project first.");
        folder = (folder ?? "").Replace('\\', '/').TrimEnd('/');
        if (folder == "Assets") folder = "";
        else if (folder.StartsWith("Assets/", StringComparison.Ordinal)) folder = folder[7..];
        string stem = asset.Name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        stem = stem.Replace('\\', '_').Replace(':', '_');
        if (string.IsNullOrWhiteSpace(stem)) throw new InvalidOperationException("Enter an asset name.");
        string prefix = folder.Length > 0 ? folder + "/" : "";
        if (!project.TryGetEditableAssetPath(prefix + stem + extension, out var absolute))
            throw new InvalidOperationException("Select a writable folder under Assets.");
        string path = prefix + AssetCreateMenu.FindUniqueName(Path.GetDirectoryName(absolute)!, stem, extension);
        db.CreateAsset(asset, path);
        if (asset.AssetID == Guid.Empty || db.GetEntry(asset.AssetID) == null)
            throw new InvalidOperationException($"Could not create '{path}'.");
        return asset.AssetID;
    }

    /// <summary>Use the existing clip player, with a single scene undo for the entire binding.</summary>
    public static void Bind(GameObject target, IReadOnlyList<Guid> clips, Action<GameObject, AnimationClip> setup,
        string? preferred = null)
    {
        var db = RequireEditor();
        if (target == null || target.IsDisposed || target.Scene == null)
            throw new InvalidOperationException("Select a character in the scene.");
        AnimationClip? initial = null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < clips.Count; ++i)
        {
            if (db.Get(clips[i]) is not AnimationClip clip || GetRootTrack(clip) == null)
                throw new InvalidOperationException($"Cannot load sprite animation {i + 1}.");
            if (string.IsNullOrWhiteSpace(clip.Name) || !names.Add(clip.Name))
                throw new InvalidOperationException($"Use a unique name for each animation. Check '{clip.Name}'.");
            const StringComparison match = StringComparison.OrdinalIgnoreCase;
            if (initial is null || clip.Name.Equals(preferred, match) ||
                (!initial.Name.Equals(preferred, match) && (clip.Name.Equals("Idle", match) ||
                 (clip.Name.Equals("Idle_Down", match) && !initial.Name.Equals("Idle", match)))))
                initial = clip;
        }
        if (initial is null) throw new InvalidOperationException("Add at least one animation.");

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.RegisterFullObjectHierarchyUndo(target, "Bind Sprite Animation");
        try
        {
            var renderer = target.GetComponent<SpriteRenderer>() ?? target.AddComponent<SpriteRenderer>();
            // Retain any pre-existing authoring data, but only one component may drive this sprite.
            if (target.GetComponent<Animator>() is { } legacy) legacy.Enabled = false;
            if (target.GetComponent<SpriteFlipbook>() is { } flipbook) flipbook.Enabled = false;
            if (GetRootTrack(initial)!.TryEvaluateAt(0, out var first))
                renderer.Sprite = first;
            setup(target, initial);
            EditorSceneManager.MarkSceneDirty(target.Scene);
            Undo.CollapseUndoOperations(group);
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
        finally
        {
            Undo.IncrementCurrentGroup();
        }
    }
}
