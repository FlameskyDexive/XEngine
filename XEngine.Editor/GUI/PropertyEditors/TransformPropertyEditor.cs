// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.GUI.Popups;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;

namespace XEngine.Editor.GUI.PropertyEditors;

/// <summary>
/// PropertyEditor for Transform fields. Shows a reference picker that lets
/// users select a Transform from a GameObject in the current scene.
/// </summary>
[CustomPropertyEditor(typeof(Transform))]
public class TransformPropertyEditor : PropertyEditor
{
    public override void OnGUI(Paper paper, string id, string label, object? value, Action<object?> onChange, int depth)
        => Draw(paper, id, label, value as Transform, onChange);

    internal void Draw(Paper paper, string id, string label, Transform? value, Action<object?> onChange, bool mixed = false)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        var go = mixed ? null : value?.GameObject;
        bool hasValue = go.IsValid();

        string displayName = mixed ? "—" : hasValue ? $"{go!.Name} (Transform)" : "None (Transform)";
        string icon = hasValue ? EditorIcons.ArrowsUpDownLeftRight : EditorIcons.Circle;

        // Match AssetRefPropertyEditor / Unity 7 Inspector row metrics, gutters, and label column.
        var m = Origami.Current.Metrics;
        float rh = m.RowHeight;
        bool unityInspector = EditorGUI.UsesCompactInspectorStyle;
        float leftPadding = m.PaddingLarge + (unityInspector ? EditorGUI.CompactInspectorLeftGutterExtra : 0f);
        float rightPadding = m.PaddingLarge + (unityInspector ? EditorGUI.CompactInspectorRightGutterExtra : 0f);
        float labelWidth = EditorGUI.InspectorLabelWidth(m.LabelWidth);
        float rowGap = m.Fields?.RowSpacing ?? m.SpacingLarge;

        // Check if a compatible payload is being dragged over this field
        bool isDragTarget = DragDrop.IsDragging && DragDrop.Payload is GameObjectDragPayload;

        using (paper.Row(id).Height(UnitValue.Auto).MinHeight(rh)
            .Padding(leftPadding, rightPadding, 0, 0).RowBetween(m.Padding)
            .Margin(0, 0, 0, rowGap).Enter())
        {
            // Label
            if (!string.IsNullOrEmpty(label))
                paper.Box($"{id}_lbl")
                    .Width(labelWidth).Height(rh).Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
                    .IsNotInteractable()
                    .Text(label, font).TextColor(Origami.Current.Ink.C300)
                    .FontSize(m.Fields?.FontSize ?? m.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();

            // Field row
            var fieldEl = paper.Row($"{id}_field")
                .Height(rh)
                .BackgroundColor(isDragTarget ? Color.FromArgb(60, EditorTheme.Purple400) : EditorTheme.Glass)
                .Hovered.BorderColor(EditorTheme.BorderStrong).End()
                .Rounded(3).Padding(3, 2, 0, 0).RowBetween(2)
                .BorderColor(isDragTarget ? EditorTheme.Purple400 : EditorTheme.BorderSoft).BorderWidth(1)
                .OnClick(go, (g, e) =>
                {
                    if (g.IsValid())
                        Selection.Ping(g!.Identifier);
                })
                .OnDoubleClick((onChange, go), (cap, _) =>
                {
                    if (cap.go.IsValid())
                        Selection.Select(cap.go!);
                    else
                        SelectorModal.Open("Select Transform", typeof(Transform), SelectorTabs.Scene, cap.onChange);
                });

            using (fieldEl.Enter())
            {
                EditorDragFeedback.Reference(paper, typeof(Transform));
                // Accept GameObject drop -> extract Transform
                if (DragDrop.IsDropFrameFor(paper) && paper.IsParentHovered && DragDrop.Payload is GameObjectDragPayload goDrop)
                {
                    var droppedGO = goDrop.GameObjects.Length > 0 ? goDrop.GameObjects[0] : null;
                    if (droppedGO != null)
                        onChange(droppedGO.Transform);
                    DragDrop.EndDrag();
                }

                // Icon
                paper.Box($"{id}_ico")
                    .Width(16).Height(rh)
                    .IsNotInteractable()
                    .Text(icon, font)
                    .TextColor(hasValue ? EditorTheme.Purple400 : EditorTheme.Ink300)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter);

                // Name
                paper.Box($"{id}_name")
                    .Width(UnitValue.Stretch()).Height(rh).Clip()
                    .IsNotInteractable()
                    .Text(displayName, font)
                    .TextColor(hasValue ? EditorTheme.Ink500 : EditorTheme.Ink200)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();

                // Picker button
                paper.Box($"{id}_pick")
                    .Width(20).Height(rh).Rounded(4)
                    .StopEventPropagation()
                    .Text(EditorIcons.CircleDot, font).TextColor(EditorTheme.Ink200)
                    .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick(onChange, (cb, _) =>
                        SelectorModal.Open("Select Transform", typeof(Transform), SelectorTabs.Scene, cb));
            }
        }
    }
}
