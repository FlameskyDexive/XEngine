using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Material texture-slot control in its two Unity presentations: the 32×18 mini
/// thumbnail and the default 64px block (thumbnail + Select). Thumbnail ownership stays with the
/// database.</summary>
internal static class MaterialTextureField
{
    private const string StateKey = "material.textureField";

    /// <summary>Unity's default texture property: a 64px block at the right of the field column.</summary>
    internal const float LargeWidth = 56f;
    internal const float LargeImageHeight = 44f;
    internal const float LargeSelectHeight = 16f;

    private sealed class State
    {
        internal bool Editable;
        internal WeakReference<Material>? Target;
        internal Action? Changed;
    }

    /// <param name="large">Unity's default 64px block instead of the 32×18 mini control.</param>
    /// <param name="assigned">False when the material holds no texture for this property and the
    /// shader's default ("white", "black") is in effect. Unity shows such a slot as empty, so the
    /// default texture is not presented as an assignment.</param>
    /// <param name="targets">Several materials selected together; <paramref name="material"/> is the
    /// first of them and the assignment is made on all of them.</param>
    internal static void Draw(Paper paper, string id, string label, Material material, ShaderProperty prop,
        AssetRef<Texture2D> value, Action? onChanged, bool large = false, bool assigned = true, IReadOnlyList<Material>? targets = null)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        var metrics = Origami.Current.Metrics;

        // No AssetRef.GetInstance/EnsureLoaded: UI painting must not synchronously load source textures.
        var live = value.ResWeak;
        var texture = value.AssetID == Guid.Empty ? live : EditorAssetBackend.Instance?.GetThumbnailTexture(value.AssetID);
        if (texture?.IsDisposed == true || !assigned) texture = null;
        string description = !assigned ? "None (Texture2D)"
            : value.AssetID != Guid.Empty
                ? EditorAssetBackend.Instance?.GetEntry(value.AssetID)?.Path ?? $"Unresolved ({value.AssetID})"
                : live != null ? live.Name : "None (Texture2D)";

        // The row's element storage keeps the gesture state. Delayed picker callbacks verify that
        // the row they were opened from is still the one on screen before writing.
        var row = paper.Row(id).Height(large ? LargeImageHeight + LargeSelectHeight + 2f : metrics.RowHeight)
            .Padding(metrics.PaddingLarge + EditorGUI.CompactInspectorLeftGutterExtra,
                metrics.PaddingLarge + EditorGUI.CompactInspectorRightGutterExtra, 0, 0)
            .Margin(0, 0, 0, large ? (metrics.Fields?.RowSpacing ?? metrics.SpacingLarge) : 0).Clip();
        var state = paper.GetElementStorage<State?>(row._handle, StateKey);
        if (state == null) paper.SetElementStorage(row._handle, StateKey, state = new State());
        state.Editable = !Origami.IsReadOnly && !material.IsDisposed;
        state.Changed = onChanged;
        if (state.Target == null) state.Target = new(material);
        else state.Target.SetTarget(material);

        using (row.Enter())
        {
            if (large)
            {
                DrawLarge(paper, id, label, material, prop, value, state, texture, description, row._handle.Data.ID, targets);
                return;
            }

            bool dragTarget = state.Editable && EditorGUI.IsCompatibleDragTarget(typeof(Texture2D));
            var control = paper.Row($"{id}_texture").Size(32, 18).Margin(0, -2, UnitValue.Stretch(), UnitValue.Stretch())
                .Tooltip(description).RowBetween(0);
            using (control.Enter())
            {
                var image = paper.Box($"{id}_image").Size(18, 18)
                    .BackgroundColor(EditorTheme.Glass).BorderWidth(1)
                    .BorderColor(dragTarget ? EditorTheme.Purple400 : EditorTheme.BorderSoft)
                    .OnClick(value.AssetID, static (guid, _) => { if (guid != Guid.Empty) Selection.Ping(guid); });
                if (texture != null)
                {
                    var borrowed = texture;
                    var handle = image._handle;
                    paper.DrawVersioned(ref handle, "material.textureThumbnail", 0, 0, borrowed, null, (canvas, rect) =>
                    {
                        if (borrowed.IsDisposed || borrowed.Width == 0 || borrowed.Height == 0) return;
                        float scale = MathF.Min(16f / borrowed.Width, 16f / borrowed.Height);
                        float w = borrowed.Width * scale, h = borrowed.Height * scale;
                        canvas.DrawImage(borrowed, (float)rect.Min.X + 1 + (16 - w) * .5f,
                            (float)rect.Min.Y + 1 + (16 - h) * .5f, w, h,
                            XEngine.Vector.Color32.FromArgb(255, 255, 255, 255));
                    });
                }
                paper.Box($"{id}_pick").Size(14, 18).Text(EditorIcons.CircleDot, font)
                    .FontSize(10).TextColor(state.Editable ? EditorTheme.Ink300 : EditorTheme.Ink200)
                    .Alignment(TextAlignment.MiddleCenter).Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick((paper, element: row._handle.Data.ID, state, material, prop, value, targets), static (cap, e) =>
                    {
                        e.StopPropagation();
                        if (!cap.state.Editable) return;
                        var assign = CreateAssignment(cap.paper, cap.element, cap.state, cap.material, cap.prop, cap.value, cap.targets);
                        SelectorModal.Open("Select Texture2D", typeof(Texture2D), SelectorTabs.Assets, assign, cap.paper);
                    });
                if (state.Editable)
                {
                    EditorDragFeedback.Reference(paper, typeof(Texture2D));
                    if (paper.IsParentHovered && DragDrop.IsDropFrameFor(paper)
                        && DragDrop.Payload is AssetDragPayload payload && payload.AssetType != null
                        && typeof(Texture2D).IsAssignableFrom(payload.AssetType))
                    {
                        if (AssetDatabase.Get(payload.AssetGuid) is Texture2D dropped)
                            CreateAssignment(paper, row._handle.Data.ID, state, material, prop, value, targets)(dropped);
                        DragDrop.EndDrag();
                    }
                }
            }
            paper.Box($"{id}_label").Width(UnitValue.Stretch()).Height(18)
                .Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch()).IsNotInteractable()
                .Text(label, font).TextColor(Origami.Current.Ink.C300).FontSize(metrics.FontSize)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }

    /// <summary>Unity's default texture property, drawn inside the row <see cref="Draw"/> opened:
    /// the label on the first line and, at the right of the field column, a block made of the
    /// thumbnail and a Select button.</summary>
    private static void DrawLarge(Paper paper, string id, string label, Material material, ShaderProperty prop,
        AssetRef<Texture2D> value, State state, Texture2D? texture, string description, int element, IReadOnlyList<Material>? targets)
    {
        var metrics = Origami.Current.Metrics;
        var font = EditorTheme.DefaultFont!;
        bool dragTarget = state.Editable && EditorGUI.IsCompatibleDragTarget(typeof(Texture2D));

        paper.Box($"{id}_label").Width(UnitValue.Stretch(MaterialPropertyRows.LabelShare)).Height(metrics.RowHeight)
            .IsNotInteractable().Text(label, font).FontSize(metrics.Fields?.FontSize ?? metrics.FontSize)
            .TextColor(Origami.Current.Ink.C300).Alignment(TextAlignment.MiddleLeft).TextTruncate();

        using (paper.Box($"{id}_slot").Width(UnitValue.Stretch(MaterialPropertyRows.FieldShare)).Height(UnitValue.Auto).Enter())
        using (paper.Column($"{id}_col").Width(LargeWidth).Height(LargeImageHeight + LargeSelectHeight + 2f)
            .Margin(UnitValue.Stretch(), 0, 0, 0).RowBetween(2).Enter())
        {
            var image = paper.Box($"{id}_image").Width(LargeWidth).Height(LargeImageHeight)
                .BackgroundColor(EditorTheme.Glass).BorderWidth(1).Rounded(2).Clip()
                .BorderColor(dragTarget ? EditorTheme.Purple400 : EditorTheme.BorderSoft)
                .Tooltip(description)
                .OnClick(value.AssetID, static (guid, _) => { if (guid != Guid.Empty) Selection.Ping(guid); });
            if (texture is { IsDisposed: false, Width: > 0, Height: > 0 } borrowed)
            {
                var handle = image._handle;
                paper.DrawVersioned(ref handle, "material.textureBlock", 0, 0, borrowed, null, (canvas, rect) =>
                {
                    if (borrowed.IsDisposed || borrowed.Width == 0 || borrowed.Height == 0) return;
                    float scale = MathF.Min((LargeWidth - 2) / borrowed.Width, (LargeImageHeight - 2) / borrowed.Height);
                    float w = borrowed.Width * scale, h = borrowed.Height * scale;
                    canvas.DrawImage(borrowed, (float)rect.Min.X + 1 + ((LargeWidth - 2) - w) * .5f,
                        (float)rect.Min.Y + 1 + ((LargeImageHeight - 2) - h) * .5f, w, h,
                        XEngine.Vector.Color32.FromArgb(255, 255, 255, 255));
                });
            }
            else
            {
                using (paper.Column($"{id}_none").Width(UnitValue.Stretch()).Height(UnitValue.Stretch()).Enter())
                {
                    paper.Box($"{id}_none1").Height(UnitValue.Stretch()).IsNotInteractable().Text("None", font)
                        .FontSize(EditorTheme.FontSizeSmall - 1).TextColor(EditorTheme.Ink300).Alignment(TextAlignment.BottomCenter);
                    paper.Box($"{id}_none2").Height(14).IsNotInteractable().Text("(Texture)", font)
                        .FontSize(EditorTheme.FontSizeSmall - 1).TextColor(EditorTheme.Ink300).Alignment(TextAlignment.Center);
                }
            }

            int trigger = paper.Box($"{id}_select").Width(LargeWidth).Height(LargeSelectHeight).Rounded(2)
                .BackgroundColor(System.Drawing.Color.FromArgb(62, 62, 62)).BorderWidth(1).BorderColor(EditorTheme.BorderSoft)
                .Hovered.BackgroundColor(System.Drawing.Color.FromArgb(80, 80, 80)).End()
                .Text("Select", font).FontSize(EditorTheme.FontSizeSmall - 1)
                .TextColor(state.Editable ? EditorTheme.Ink300 : EditorTheme.Ink200).Alignment(TextAlignment.MiddleCenter)
                .OnClick((paper, element, state, material, prop, value, targets), static (cap, e) =>
                {
                    e.StopPropagation();
                    if (!cap.state.Editable) return;
                    var assign = CreateAssignment(cap.paper, cap.element, cap.state, cap.material, cap.prop, cap.value, cap.targets);
                    SelectorModal.Open("Select Texture2D", typeof(Texture2D), SelectorTabs.Assets, assign, cap.paper);
                })._handle.Data.ID;

            if (state.Editable)
            {
                EditorDragFeedback.Reference(paper, typeof(Texture2D));
                // The whole block is the drop target; the click above only opens the picker.
                if (paper.IsParentHovered && DragDrop.IsDropFrameFor(paper)
                    && DragDrop.Payload is AssetDragPayload payload && payload.AssetType != null
                    && typeof(Texture2D).IsAssignableFrom(payload.AssetType))
                {
                    if (AssetDatabase.Get(payload.AssetGuid) is Texture2D dropped)
                        CreateAssignment(paper, element, state, material, prop, value, targets)(dropped);
                    DragDrop.EndDrag();
                }
                if (paper.IsElementFocused(trigger) && (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter)))
                {
                    var assign = CreateAssignment(paper, element, state, material, prop, value, targets);
                    SelectorModal.Open("Select Texture2D", typeof(Texture2D), SelectorTabs.Assets, assign, paper);
                }
            }
        }
    }

    private static Action<object?> CreateAssignment(Paper paper, int element, State state, Material material,
        ShaderProperty prop, AssetRef<Texture2D> expected, IReadOnlyList<Material>? targets)
    {
        var owner = new WeakReference<Paper>(paper);
        var visibleState = new WeakReference<State>(state);
        string propertyName = prop.Name;
        var expectedTexture = MaterialTextureIdentity.Capture(expected);
        MaterialTextureEdit edit;
        try { edit = new MaterialTextureEdit(material, prop.Name); }
        catch { return static _ => { }; }
        return asset =>
        {
            if (!owner.TryGetTarget(out var currentPaper) || !visibleState.TryGetTarget(out var currentState)
                || !currentState.Editable || currentState.Target == null || !currentState.Target.TryGetTarget(out var visible)) return;
            var field = currentPaper.FindElementByID(element);
            if (!field.IsValid || !ReferenceEquals(currentState, currentPaper.GetElementStorage<State?>(field, StateKey))) return;
            Material? current;
            try { current = edit.Current(); } catch { return; }
            if (current == null || !ReferenceEquals(current, visible)) return;
            var now = current._properties.GetTextureRef(propertyName);
            if (!current._properties.HasTexture(propertyName))
                foreach (var declaration in current.Shader.Properties)
                    if (declaration.Name == propertyName) { now = new(declaration.Texture2DValue); break; }
            if (!expectedTexture.Matches(now)) return;
            if (asset != null && (asset is not Texture2D texture || texture.IsDisposed)) return;
            // Unity's targets: a change made on one material selected with others is made on all of them.
            bool changed = MaterialTargets.Many(targets)
                ? MaterialTextureEdit.AssignAll(targets, propertyName, new AssetRef<Texture2D>(asset as Texture2D))
                : edit.Assign(new AssetRef<Texture2D>(asset as Texture2D));
            if (!changed) return;
            currentState.Changed?.Invoke();
        };
    }
}
