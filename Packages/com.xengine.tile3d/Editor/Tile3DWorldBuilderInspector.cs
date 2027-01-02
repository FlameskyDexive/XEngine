// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Inspector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Resources;

namespace XEngine.Tile3D.Editor;

[CustomEditor(typeof(Tile3DWorldBuilder))]
internal sealed class Tile3DWorldBuilderInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        Tile3DWorldBuilder builder = (Tile3DWorldBuilder)target;
        if (EditorTheme.DefaultFont == null) return;

        Undo.SnapshotIfInteracting(builder, paper);

        EditorGUI.Row(paper, $"{id}_w", "Width", () =>
            Origami.NumericField<int>(paper, $"{id}_wv", builder.Width, v => builder.Width = v).Min(1).Show());
        EditorGUI.Row(paper, $"{id}_h", "Height", () =>
            Origami.NumericField<int>(paper, $"{id}_hv", builder.Height, v => builder.Height = v).Min(1).Show());
        EditorGUI.Row(paper, $"{id}_seed", "Seed", () =>
            Origami.NumericField<int>(paper, $"{id}_sv", builder.Seed, v => builder.Seed = v).Show());
        EditorGUI.Row(paper, $"{id}_cs", "Chunk Size", () =>
            Origami.NumericField<int>(paper, $"{id}_csv", builder.ChunkSize, v => builder.ChunkSize = v).Min(1).Show());
        EditorGUI.Row(paper, $"{id}_cell", "Cell Size", () =>
            Origami.NumericField<float>(paper, $"{id}_cellv", builder.CellSize, v => builder.CellSize = v).Min(0.05f).Show());
        EditorGUI.Row(paper, $"{id}_wh", "Wall Height", () =>
            Origami.NumericField<float>(paper, $"{id}_whv", builder.WallHeight, v => builder.WallHeight = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_by", "Base Y", () =>
            Origami.NumericField<float>(paper, $"{id}_byv", builder.BaseY, v => builder.BaseY = v).Show());
        EditorGUI.Row(paper, $"{id}_uv", "UV Scale", () =>
            Origami.NumericField<float>(paper, $"{id}_uvv", builder.UvScale, v => builder.UvScale = v).Min(0.01f).Show());

        EditorGUI.Row(paper, $"{id}_walls", "Generate Walls", () =>
            Origami.Checkbox(paper, $"{id}_wallsv", builder.GenerateWalls, v => builder.GenerateWalls = v).Show());
        EditorGUI.Row(paper, $"{id}_merge", "Merge Coplanar Runs", () =>
            Origami.Checkbox(paper, $"{id}_mergev", builder.MergeRuns, v => builder.MergeRuns = v).Show());
        EditorGUI.Row(paper, $"{id}_cap", "Bottom Cap", () =>
            Origami.Checkbox(paper, $"{id}_capv", builder.GenerateBottomCap, v => builder.GenerateBottomCap = v).Show());
        EditorGUI.Row(paper, $"{id}_col", "Generate Colliders", () =>
            Origami.Checkbox(paper, $"{id}_colv", builder.GenerateColliders, v => builder.GenerateColliders = v).Show());
        EditorGUI.Row(paper, $"{id}_bos", "Build On Start", () =>
            Origami.Checkbox(paper, $"{id}_bosv", builder.BuildOnStart, v => builder.BuildOnStart = v).Show());

        PropertyGridUtils.DrawField(paper, $"{id}_mat", "Material",
            typeof(AssetRef<Material>), builder.Material,
            v => builder.Material = (AssetRef<Material>)v!, 0);

        using (paper.Row($"{id}_btns").Height(30).RowBetween(6).Margin(0, 0, 6, 0).Enter())
        {
            Origami.Button(paper, $"{id}_rebuild", "Rebuild World", () =>
            {
                builder.Rebuild();
                EditorSceneManager.MarkDirty();
            }).Primary().Width(UnitValue.Stretch()).Height(28).Show();

            Origami.Button(paper, $"{id}_reroll", "Randomize Seed", () =>
            {
                builder.Seed = Environment.TickCount;
                builder.Rebuild();
                EditorSceneManager.MarkDirty();
            }).Width(UnitValue.Stretch()).Height(28).Show();
        }

        using (paper.Column($"{id}_stats").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(4).Padding(8, 8, 6, 6).Margin(0, 0, 6, 0).ColBetween(2).Enter())
        {
            paper.Box($"{id}_s1").Height(16).IsNotInteractable()
                .Text($"Chunks: {builder.LastChunkCount} · Verts: {builder.LastVertexCount} · Tris: {builder.LastTriangleCount}",
                    EditorTheme.DefaultFont)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"{id}_s2").Height(16).IsNotInteractable()
                .Text($"Layers: {builder.Pipeline.Layers.Count} · Last build: {builder.LastBuildMilliseconds:F2} ms",
                    EditorTheme.DefaultFont)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
        }
    }
}
