using System;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.GUI.Registries;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

using Color = System.Drawing.Color;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;

namespace XEngine.Editor.GUI.PropertyEditors;

/// <summary>
/// PropertyEditor for AssetRef&lt;T&gt; fields (via the IAssetRef interface).
/// Supports asset references, runtime instances, drag-drop from project/hierarchy/inspector.
/// </summary>
[CustomPropertyEditor(typeof(IAssetRef))]
public class AssetRefPropertyEditor : PropertyEditor
{

    public override void OnGUI(Paper paper, string id, string label, object? value, Action<object?> onChange, int depth)
        => Draw(paper, id, label, value, onChange, PropertyGridRenderer.IsMixedField);

    internal ElementBuilder? Draw(Paper paper, string id, string label, object? value, Action<object?> onChange,
        bool mixed = false, bool compact = false, Action? onLabelDragStart = null, bool headerControl = false, Func<bool>? canAssign = null,
        float? rowHeight = null, bool unity7MaterialSlot = false)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return null;

        // Match the Origami PropertyGrid standard row (metrics, muted label, horizontal padding).
        var m = Origami.Current.Metrics;
        float rh = m.RowHeight;
        bool unityInspector = EditorGUI.UsesCompactInspectorStyle;
        var rowOpts = PropertyGridRenderer.CurrentRowOptions;
        float leftPadding = (PropertyGridRenderer.InHorizontalGroup ? 0f : m.PaddingLarge + (unityInspector ? EditorGUI.CompactInspectorLeftGutterExtra : 0f))
            + (rowOpts.IndentLevel > 0 ? rowOpts.IndentLevel * 14f : 0f);
        float rightPadding = PropertyGridRenderer.InHorizontalGroup ? 0f : m.PaddingLarge + (unityInspector ? EditorGUI.CompactInspectorRightGutterExtra : 0f);
        float labelWidth = rowOpts.LabelWidthOverride is > 0f
            ? rowOpts.LabelWidthOverride.Value
            : EditorGUI.InspectorLabelWidth(m.LabelWidth);
        var labelColor = rowOpts.TintColor ?? Origami.Current.Ink.C300;
        if (headerControl) { leftPadding = rightPadding = 0; labelWidth = 44; rh = 18; }
        if (rowHeight is { } height && float.IsFinite(height) && height > 0)
        { rh = height; leftPadding = rightPadding = 0; }
        bool readOnlyHeader = headerControl && Origami.IsReadOnly;

        var assetRef = value as IAssetRef;
        if (assetRef == null) return null;

        Type fieldType = assetRef.InstanceType;
        var instance = mixed ? null : assetRef.GetInstance() as EngineObject;

        bool isAsset = instance != null && instance.AssetID != Guid.Empty;
        bool isInstance = instance != null && instance.AssetID == Guid.Empty;
        string suffix = isAsset ? instance!.GetType().Name : isInstance ? "Instance" : fieldType.Name;
        bool plainMaterialName = unity7MaterialSlot && unityInspector && isAsset && instance is Material;
        string displayName = mixed ? "—" : instance != null ? plainMaterialName ? instance.Name : $"{instance.Name} ({suffix})"
            : assetRef.AssetID != Guid.Empty ? $"Unresolved ({fieldType.Name})" : $"None ({fieldType.Name})";
        string icon = isAsset ? EditorIcons.Cube : isInstance ? EditorIcons.CircleDot : EditorIcons.Circle;
        var iconColor = isAsset ? EditorTheme.Purple400 : isInstance ? EditorTheme.Ink500 : EditorTheme.Ink300;
        AssetTypeStyle materialStyle = AssetTypeStyles.For(".mat", "Material");
        IOrigamiIcon? materialIcon = plainMaterialName ? materialStyle.Icon : null;

        var row = paper.Row(id).Height(UnitValue.Auto).MinHeight(rh)
            .Padding(leftPadding, rightPadding, 0, 0).RowBetween(m.Padding);
        if (!headerControl && !rowHeight.HasValue)
            row.Margin(0, 0, 0, m.Fields?.RowSpacing ?? m.SpacingLarge);
        if (rowHeight.HasValue) row.Width(UnitValue.Stretch());
        using (row.Enter())
        {
            // Label
            if (onLabelDragStart != null && !string.IsNullOrEmpty(label))
            {
                using (paper.Row($"{id}_label_area").Width(labelWidth).Height(rh).RowBetween(4).Enter())
                {
                    var grip = paper.Box($"{id}_grip").Width(10).Height(rh)
                        .Text(EditorIcons.GripLines, font).TextColor(EditorTheme.Ink300)
                        .FontSize(10).Alignment(TextAlignment.MiddleCenter);
                    if (!Origami.IsReadOnly) grip.OnDragStart(onLabelDragStart, static (start, _) => start());
                    else grip.IsNotInteractable();
                    paper.Box($"{id}_lbl").Width(UnitValue.Stretch()).Height(rh).IsNotInteractable()
                        .Text(label, font).TextColor(Origami.Current.Ink.C300)
                        .FontSize(m.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                }
            }
            else if (!string.IsNullOrEmpty(label) && !rowOpts.HideLabel)
            {
                var lbl = paper.Box($"{id}_lbl")
                    .Width(labelWidth).Height(rh).Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
                    .IsNotInteractable()
                    .Text(label, font).TextColor(labelColor)
                    .FontSize(m.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                if (PropertyGridRenderer.CurrentTooltip is string tt) lbl.Tooltip(tt);
            }

            if (headerControl)
            {
                // Material Shader header uses a MiniPulldown caption/arrow, with its existing
                // chooser and assignment callbacks. Generic asset-reference fields stay unchanged.
                var field = paper.Box($"{id}_header_field").Width(UnitValue.Stretch()).Height(rh);
                bool allowed = !readOnlyHeader && canAssign?.Invoke() != false;
                ShaderSelectionPopup.Observe(paper, field, allowed);
                using (field.Enter())
                {
                    int triggerId = field._handle.Data.ID;
                    var shader = instance as XEngine.Runtime.Resources.Shader;
                    // Unity's ShaderPopup with EditorGUI.showMixedValue: materials that disagree on the
                    // shader show a mixed value rather than the first one's shader or "none".
                    string caption = mixed ? "—" : ShaderSelectionPopup.DisplayName(shader);
                    Origami.PopupButton(paper, $"{id}_field", caption,
                        () => ShaderSelectionPopup.Open(paper, triggerId, shader,
                            asset => Assign(assetRef, asset, onChange), canAssign), rh);
                    if (allowed) HandleDrops(paper, assetRef, fieldType, onChange);
                }
                return row;
            }

            bool isDragTarget = EditorGUI.IsCompatibleDragTarget(fieldType);

            var fieldEl = paper.Row($"{id}_field")
                .Height(rh)
                .BackgroundColor(isDragTarget ? Color.FromArgb(60, EditorTheme.Purple400) : EditorTheme.Glass)
                .Hovered.BorderColor(EditorTheme.BorderStrong).End()
                .Rounded(compact ? 3 : 6).Padding(compact ? 3 : m.SpacingLarge, compact ? 2 : m.PaddingSmall, 0, 0).RowBetween(compact ? 2 : m.SpacingLarge)
                .BorderColor(isDragTarget ? EditorTheme.Purple400 : EditorTheme.BorderSoft).BorderWidth(1)
                .OnClick((fieldType, assetRef, onChange, instance, isAsset, isInstance), (cap, e) =>
                {
                    if (cap.instance != null)
                        Selection.Ping(cap.instance!.AssetID);
                })
                .OnDoubleClick((fieldType, assetRef, onChange, instance, isAsset, isInstance, readOnlyHeader), (cap, _) =>
                {
                    if (cap.isAsset)
                    {
                        // Asset -> focus in project
                        Selection.Ping(cap.instance!.AssetID);
                    }
                    else if (cap.isInstance)
                    {
                        // Instance -> select it in inspector
                        Selection.Select(cap.instance!);
                    }
                    else
                    {
                        // None -> open selector
                        if (!cap.readOnlyHeader)
                            OpenAssetSelector(cap.fieldType, asset => Assign(cap.assetRef, asset, cap.onChange));
                    }
                });
            string fieldTooltip = assetRef.AssetID == Guid.Empty
                ? displayName
                : $"{displayName}\n{assetRef.AssetID:D}";
            fieldEl.Tooltip(fieldTooltip);

            using (fieldEl.Enter())
            {
                // Accept drops
                if (!readOnlyHeader) HandleDrops(paper, assetRef, fieldType, onChange);

                // Leading type icon (no chip background)
                var iconBox = paper.Box($"{id}_ico")
                    .Width(compact ? 16 : UnitValue.Auto).Height(rh).IsNotInteractable();
                if (materialIcon != null)
                    iconBox.Icon(paper, materialIcon, materialStyle.IconColor, size: 14f);
                else
                    iconBox.Text(icon, font).TextColor(iconColor)
                        .FontSize(11f).Alignment(TextAlignment.MiddleCenter);

                // Name
                paper.Box($"{id}_name")
                    .Width(UnitValue.Stretch()).Height(rh).Clip()
                    .IsNotInteractable()
                    .Text(displayName, font)
                    .TextColor(instance != null ? EditorTheme.Ink500 : EditorTheme.Ink200)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();

                // Picker button
                paper.Box($"{id}_pick")
                    .Width(compact ? 20 : 18).Height(18).Rounded(4).Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
                    .Text(EditorIcons.CircleDot, font).TextColor(EditorTheme.Ink200)
                    .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick((fieldType, assetRef, onChange, readOnlyHeader), (cap, e) =>
                    {
                        e.StopPropagation();
                        if (cap.readOnlyHeader) return;
                        OpenAssetSelector(cap.Item1, asset => Assign(cap.Item2, asset, cap.Item3));
                    });
            }
        }
        return row;
    }

    private static void HandleDrops(Paper paper, IAssetRef assetRef, Type fieldType, Action<object?> onChange)
    {
        EditorDragFeedback.Reference(paper, fieldType);
        if (!paper.IsParentHovered || !DragDrop.IsDropFrameFor(paper)) return;

        // Asset drop
        if (DragDrop.Payload is AssetDragPayload adp && adp.TryResolveReference(fieldType, out Guid guid))
        {
            var droppedAsset = Runtime.AssetDatabase.Get(guid);
            if (droppedAsset != null)
            {
                Assign(assetRef, droppedAsset, onChange);
            }
            DragDrop.EndDrag();
            return;
        }

        // GameObject drop
        if (DragDrop.Payload is GameObjectDragPayload goDrop && goDrop.GameObjects.Length > 0)
        {
            var go = goDrop.GameObjects[0];

            if (typeof(GameObject).IsAssignableFrom(fieldType) && fieldType.IsInstanceOfType(go))
            {
                // Direct GO reference
                assetRef.SetInstance(go);
                onChange(assetRef);
            }
            else if (typeof(MonoBehaviour).IsAssignableFrom(fieldType))
            {
                // Search GO for matching component
                var comp = go.GetComponent(fieldType);
                if (comp != null)
                {
                    assetRef.SetInstance(comp);
                    onChange(assetRef);
                }
            }
            DragDrop.EndDrag();
            return;
        }

        // Component drop
        if (DragDrop.Payload is ComponentDragPayload cdp && fieldType.IsAssignableFrom(cdp.Component.GetType()))
        {
            assetRef.SetInstance(cdp.Component);
            onChange(assetRef);
            DragDrop.EndDrag();
            return;
        }
    }

    private static void OpenAssetSelector(Type type, Action<object?> onChange)
    {
        SelectorModal.Open($"Select {type.Name}", type, SelectorTabs.Assets, onChange);
    }

    private static void Assign(IAssetRef assetRef, object? asset, Action<object?> onChange)
    {
        if (asset is EngineObject engineObject && engineObject.IsDisposed) return;
        if (asset != null && !assetRef.InstanceType.IsInstanceOfType(asset)) return;
        assetRef.SetInstance(asset);
        onChange(assetRef);
    }

}
