// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;

namespace XEngine.Editor.GUI.CustomEditors;

[CustomEditor(typeof(SpriteSkin))]
public sealed class SpriteSkinEditor : CustomEditor
{
    private sealed class Options
    {
        internal int Columns = 12, Rows = 12;
        internal string Error = "";
        internal readonly List<string> Names = [];
    }
    private readonly ConditionalWeakTable<SpriteSkin, Options> _options = new();

    public override void OnGUI(Paper paper, string id, object target)
    {
        var skin = (SpriteSkin)target;
        var options = _options.GetValue(skin, static _ => new());
        Undo.SnapshotIfInteracting(skin, paper);
        DrawDefaultInspector(paper, id, skin);
        Origami.Label(paper, id + "_info", $"{skin.Bones.Length} bones · {skin.Vertices.Length} vertices · {skin.Triangles.Length / 3} triangles").Show();
        if (Application.IsPlaying) return;
        if (skin.GetComponent<SpriteRenderer>() is not { DrawMode: SpriteDrawMode.Simple, DisplayedSprite: not null })
        {
            Origami.Label(paper, id + "_source", "Assign a sprite and set Draw Mode to Simple.").Show();
            return;
        }
        void Edit(string name, Func<bool> action)
        {
            Undo.RegisterFullObjectHierarchyUndo(skin.GameObject, name);
            options.Error = action() ? "" : "Check sprite geometry, bone references and scale.";
            if (options.Error == "") EditorSceneManager.MarkSceneDirty(skin.Scene);
            SceneViewPanel.InvalidateAll();
        }
        Origami.Label(paper, id + "_dimensions", $"Grid {options.Columns} × {options.Rows} · generating resets weights").Show();
        Origami.IntSlider(paper, id + "_columns", options.Columns, n => options.Columns = n, 1, 64).Show();
        Origami.IntSlider(paper, id + "_rows", options.Rows, n => options.Rows = n, 1, 64).Show();
        Origami.Button(paper, id + "_grid", "Generate Grid", () =>
            Edit("Generate Skin Mesh", () => skin.GenerateMesh(options.Columns, options.Rows))).Show();
        Origami.Button(paper, id + "_tight", "Copy Sprite Mesh", () =>
            Edit("Copy Sprite Mesh", () => skin.GenerateMesh(0, 0))).Show();
        var tool = SceneViewPanel.ActiveSceneViewEditor as SpriteSkinSceneEditor;
        if (tool?.Target != skin) tool = null;
        Origami.Button(paper, id + "_draw", tool == null ? "Edit Bones & Weights" : "Finish Editing",
            () => SceneViewPanel.ToggleSkinEditor(skin)).Show();
        if (skin.Bones.Length > 0)
        {
            Origami.Button(paper, id + "_bind", "Bind & Auto Weight", () => Edit("Bind Sprite Skin", skin.BindAutomatic)).Show();
            if (skin.BindPoses.Length == skin.Bones.Length)
                Origami.Button(paper, id + "_restore", "Restore Bind Pose", () => Edit("Restore Bind Pose", skin.RestoreBindPose)).Show();
        }
        if (options.Error.Length != 0) Origami.Label(paper, id + "_error", options.Error).Show();
        if (tool == null) return;
        if (skin.Bones.Length > 0)
        {
            var names = options.Names;
            names.Clear();
            for (int i = 0; i < skin.Bones.Length; i++)
                names.Add(skin.Bones[i] is { IsDisposed: false } bone ? $"{i}: {bone.GameObject.Name}" : $"{i}: missing");
            tool.Bone = Math.Clamp(tool.Bone, 0, names.Count - 1);
            Origami.Dropdown(paper, id + "_bone", tool.Bone, index => tool.Bone = index, names).Show();
        }
        if (tool.CanPaint)
            Origami.Button(paper, id + "_mode", tool.Paint ? "Switch to Draw Bones" : "Switch to Paint Weights",
                () => tool.Paint = !tool.Paint).Show();
        else tool.Paint = false;
        if (tool.Paint)
        {
            Origami.Label(paper, id + "_radius", $"Radius {tool.Radius} px · target {tool.Weight:F2}").Show();
            Origami.IntSlider(paper, id + "_size", tool.Radius, n => tool.Radius = n, 4, 160).Show();
            Origami.Slider(paper, id + "_weight", tool.Weight, w => tool.Weight = w, 0, 1).Format("F2").Show();
            Origami.Label(paper, id + "_paint", "Drag to paint · Shift erases · Esc cancels").Show();
        }
        else
        {
            Origami.Label(paper, id + "_help", "Drag from a joint to its tip. Shift starts a new root.").Show();
            Origami.Label(paper, id + "_parent", "New bones are children of the selected bone. Rebind after adding.").Show();
        }
    }
}
