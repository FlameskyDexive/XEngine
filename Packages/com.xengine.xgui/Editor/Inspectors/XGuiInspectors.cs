// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.XGUI.Editor;

[CustomEditor(typeof(Graphic))]
internal sealed class GraphicInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        Graphic graphic = (Graphic)target;
        Undo.SnapshotIfInteracting(graphic, paper);
        PropertyGridUtils.Draw(paper, id, graphic);
        if (EditorTheme.DefaultFont != null)
            Origami.Label(paper, id + "_package", "XGUI package Graphic").Show();
    }
}

[CustomEditor(typeof(Image))]
internal sealed class ImageInspector : CustomEditor
{
    public override bool HasPreview(object target) => target is Image;
    public override string GetPreviewTitle(object target) => "Image";
    public override float? PreviewBodyHeight(object target) => UiImagePreview.DefaultBodyHeight;

    public override void OnPreviewGUI(Paper paper, string id, object target, float width, float height)
    {
        if (target is Image img)
            UiImagePreview.DrawSprite(paper, id, img.ActiveSprite, img.Color, width, height, "Image");
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        Image image = (Image)target;
        if (EditorTheme.DefaultFont == null) return;

        Undo.SnapshotIfInteracting(image, paper);

        PropertyGridUtils.DrawField(paper, $"{id}_sprite", "Source Image",
            typeof(AssetRef<Sprite>), image.Sprite,
            v =>
            {
                image.Sprite = (AssetRef<Sprite>)v!;
                InferTypeFromSprite(image);
            }, 0);

        EditorGUI.Row(paper, $"{id}_color", "Color", () =>
            Origami.ColorField(paper, $"{id}_color_v", image.Color, v => image.Color = v).Show());

        PropertyGridUtils.DrawField(paper, $"{id}_mat", "Material",
            typeof(AssetRef<Material>), image.Material,
            v => image.Material = (AssetRef<Material>)v!, 0);

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_ray", "Raycast Target",
            image.RaycastTarget, v => image.RaycastTarget = v);

        XGuiInspectorWidgets.DrawRaycastPaddingFoldout(paper, $"{id}_rpad", image);

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_mask", "Maskable",
            image.Maskable, v => image.Maskable = v);

        EditorGUI.Row(paper, $"{id}_type", "Image Type", () =>
            Origami.EnumDropdown<ImageType>(paper, $"{id}_type_v", image.Type, v => image.Type = v).Show());

        switch (image.Type)
        {
            case ImageType.Simple:
                XGuiInspectorWidgets.BoolRow(paper, $"{id}_pa", "Preserve Aspect",
                    image.PreserveAspect, v => image.PreserveAspect = v);
                DrawSetNativeSizeIfSprite(paper, $"{id}_sns", image);
                break;

            case ImageType.Sliced:
                XGuiInspectorWidgets.BoolRow(paper, $"{id}_fc", "Fill Center",
                    image.FillCenter, v => image.FillCenter = v);
                DrawPixelsPerUnitMultiplierField(paper, $"{id}_ppu", image);
                DrawSetNativeSizeIfSprite(paper, $"{id}_sns", image);
                break;

            case ImageType.Tiled:
                XGuiInspectorWidgets.BoolRow(paper, $"{id}_fc", "Fill Center",
                    image.FillCenter, v => image.FillCenter = v);
                DrawPixelsPerUnitMultiplierField(paper, $"{id}_ppu", image);
                DrawSetNativeSizeIfSprite(paper, $"{id}_sns", image);
                break;

            case ImageType.Filled:
                EditorGUI.Row(paper, $"{id}_fm", "Fill Method", () =>
                    Origami.EnumDropdown<FillMethod>(paper, $"{id}_fm_v", image.FillMethod, v =>
                    {
                        image.FillMethod = v;
                        image.FillOrigin = Math.Clamp(image.FillOrigin, 0, MaxOriginIndex(v));
                    }).Show());
                DrawFillOriginRow(paper, $"{id}_fo", image);
                EditorGUI.Row(paper, $"{id}_fa", "Fill Amount", () =>
                    Origami.Slider(paper, $"{id}_fa_v", image.FillAmount,
                        v => image.FillAmount = v, 0f, 1f).Format("F2").Show());
                if (IsRadial(image.FillMethod))
                    XGuiInspectorWidgets.BoolRow(paper, $"{id}_cw", "Clockwise",
                        image.FillClockwise, v => image.FillClockwise = v);
                XGuiInspectorWidgets.BoolRow(paper, $"{id}_pa", "Preserve Aspect",
                    image.PreserveAspect, v => image.PreserveAspect = v);
                DrawSetNativeSizeIfSprite(paper, $"{id}_sns", image);
                break;
        }
    }

    private static void InferTypeFromSprite(Image img)
    {
        if (img.Sprite.Res is not Sprite s) return;
        img.Type = s.HasBorder ? ImageType.Sliced : ImageType.Simple;
    }

    private static void DrawPixelsPerUnitMultiplierField(Paper paper, string id, Image img)
    {
        EditorGUI.Row(paper, id, "Pixels Per Unit Multiplier", () =>
        {
            using (paper.Row($"{id}_row").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
            {
                using (paper.Box($"{id}_n").Width(UnitValue.Stretch()).Enter())
                    Origami.NumericField<float>(paper, $"{id}_n_v", img.PixelsPerUnitMultiplier,
                        v => img.PixelsPerUnitMultiplier = MathF.Max(0.0001f, v)).Min(0.0001f).Show();

                Origami.IconButton(paper, $"{id}_r", EditorIcons.ArrowsRotate, () => img.PixelsPerUnitMultiplier = 1f)
                    .Width(EditorTheme.RowHeight).Height(EditorTheme.RowHeight)
                    .Tooltip("Reset to 1").Show();
            }
        });
    }

    private static void DrawSetNativeSizeIfSprite(Paper paper, string id, Image img)
    {
        if (img.ActiveSprite == null) return;
        EditorGUI.Row(paper, id, string.Empty, () =>
            XGuiNativeSizeInspector.DrawSetNativeSizeButton(paper, $"{id}_b", img));
    }

    private static void DrawFillOriginRow(Paper paper, string id, Image img)
    {
        int origin = Math.Clamp(img.FillOrigin, 0, MaxOriginIndex(img.FillMethod));

        EditorGUI.Row(paper, id, "Fill Origin", () =>
        {
            var group = Origami.ButtonGroup(paper, $"{id}_g", origin, v => img.FillOrigin = v)
                .Height(EditorTheme.RowHeight).FullWidth();

            switch (img.FillMethod)
            {
                case FillMethod.Horizontal:
                    group.Item("", EditorIcons.AlignLeft, "Left");
                    group.Item("", EditorIcons.AlignRight, "Right");
                    break;
                case FillMethod.Vertical:
                    group.Item("Bottom", tooltip: "Bottom");
                    group.Item("Top", tooltip: "Top");
                    break;
                case FillMethod.Radial90:
                    group.Item("BL", tooltip: "Bottom Left");
                    group.Item("TL", tooltip: "Top Left");
                    group.Item("TR", tooltip: "Top Right");
                    group.Item("BR", tooltip: "Bottom Right");
                    break;
                case FillMethod.Radial180:
                    group.Item("Bottom", tooltip: "Bottom");
                    group.Item("Left", tooltip: "Left");
                    group.Item("Top", tooltip: "Top");
                    group.Item("Right", tooltip: "Right");
                    break;
                case FillMethod.Radial360:
                    group.Item("Bottom", tooltip: "Bottom");
                    group.Item("Right", tooltip: "Right");
                    group.Item("Top", tooltip: "Top");
                    group.Item("Left", tooltip: "Left");
                    break;
            }

            group.Show();
        });
    }

    private static bool IsRadial(FillMethod m)
        => m == FillMethod.Radial90 || m == FillMethod.Radial180 || m == FillMethod.Radial360;

    private static int MaxOriginIndex(FillMethod m) => m switch
    {
        FillMethod.Horizontal => 1,
        FillMethod.Vertical   => 1,
        FillMethod.Radial90   => 3,
        FillMethod.Radial180  => 3,
        FillMethod.Radial360  => 3,
        _ => 0,
    };
}

[CustomEditor(typeof(RawImage))]
internal sealed class RawImageInspector : CustomEditor
{
    public override bool HasPreview(object target) => target is RawImage;
    public override string GetPreviewTitle(object target) => "Raw Image";
    public override float? PreviewBodyHeight(object target) => UiImagePreview.DefaultBodyHeight;

    public override void OnPreviewGUI(Paper paper, string id, object target, float width, float height)
    {
        if (target is RawImage img)
            UiImagePreview.DrawTexture(paper, id, img.RuntimeTexture ?? img.Texture.Res,
                img.UVRect, img.Color, width, height, "Raw Image");
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        RawImage image = (RawImage)target;
        if (EditorTheme.DefaultFont == null) return;

        Undo.SnapshotIfInteracting(image, paper);

        PropertyGridUtils.DrawField(paper, $"{id}_tex", "Texture",
            typeof(AssetRef<Texture2D>), image.Texture,
            v => image.Texture = (AssetRef<Texture2D>)v!, 0);

        EditorGUI.Row(paper, $"{id}_color", "Color", () =>
            Origami.ColorField(paper, $"{id}_color_v", image.Color, v => image.Color = v).Show());

        PropertyGridUtils.DrawField(paper, $"{id}_mat", "Material",
            typeof(AssetRef<Material>), image.Material,
            v => image.Material = (AssetRef<Material>)v!, 0);

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_ray", "Raycast Target",
            image.RaycastTarget, v => image.RaycastTarget = v);

        XGuiInspectorWidgets.DrawRaycastPaddingFoldout(paper, $"{id}_rpad", image);

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_mask", "Maskable",
            image.Maskable, v => image.Maskable = v);

        Rect uv = image.UVRect;
        EditorGUI.Row(paper, $"{id}_uv", "UV Rect", () =>
        {
            using (paper.Column($"{id}_uv_col").Width(UnitValue.Stretch()).Height(UnitValue.Auto).ColBetween(2).Enter())
            {
                using (paper.Row($"{id}_uv_r1").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
                {
                    Origami.NumericField<float>(paper, $"{id}_uv_x", uv.Min.X,
                        v => image.UVRect = new Rect(v, uv.Min.Y, v + uv.Size.X, uv.Max.Y))
                        .DraggableLabel("X", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
                    Origami.NumericField<float>(paper, $"{id}_uv_y", uv.Min.Y,
                        v => image.UVRect = new Rect(uv.Min.X, v, uv.Max.X, v + uv.Size.Y))
                        .DraggableLabel("Y", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
                }
                using (paper.Row($"{id}_uv_r2").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
                {
                    Origami.NumericField<float>(paper, $"{id}_uv_w", uv.Size.X,
                        v => image.UVRect = new Rect(uv.Min.X, uv.Min.Y, uv.Min.X + v, uv.Max.Y))
                        .DraggableLabel("W", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
                    Origami.NumericField<float>(paper, $"{id}_uv_h", uv.Size.Y,
                        v => image.UVRect = new Rect(uv.Min.X, uv.Min.Y, uv.Max.X, uv.Min.Y + v))
                        .DraggableLabel("H", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
                }
            }
        });

        if ((image.RuntimeTexture ?? image.Texture.Res) != null)
        {
            EditorGUI.Row(paper, $"{id}_sns", string.Empty, () =>
                XGuiNativeSizeInspector.DrawSetNativeSizeButton(paper, $"{id}_sns_b", image));
        }
    }
}

[CustomEditor(typeof(Text))]
internal sealed class TextInspector : TextComponentEditor
{
    // Inherits the full TextComponentEditor UI (TextArea, Font, Size, Quality, Rich Text,
    // Color, Alignment bar, Overflow, Best Fit, Material, Maskable) instead of shadowing it
    // with a bare PropertyGrid.
}

[CustomEditor(typeof(RaycastReceiver))]
internal sealed class RaycastReceiverInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        RaycastReceiver receiver = (RaycastReceiver)target;
        Undo.SnapshotIfInteracting(receiver, paper);
        PropertyGridUtils.Draw(paper, id, receiver);
        if (EditorTheme.DefaultFont != null)
            Origami.Label(paper, id + "_hint", "Invisible hit target (no mesh)").Show();
    }
}

[CustomEditor(typeof(RectMask2D))]
internal sealed class RectMask2DInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        RectMask2D mask = (RectMask2D)target;
        Undo.SnapshotIfInteracting(mask, paper);
        PropertyGridUtils.Draw(paper, id, mask);
    }
}

[CustomEditor(typeof(Mask))]
internal sealed class MaskInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        Mask mask = (Mask)target;
        Undo.SnapshotIfInteracting(mask, paper);
        PropertyGridUtils.Draw(paper, id, mask);
    }
}

[CustomEditor(typeof(SafeAreaFitter))]
internal sealed class SafeAreaFitterInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        SafeAreaFitter fitter = (SafeAreaFitter)target;
        if (EditorTheme.DefaultFont == null) return;

        Undo.SnapshotIfInteracting(fitter, paper);

        EditorGUI.Row(paper, $"{id}_mode", "Apply Mode", () =>
            Origami.EnumDropdown<SafeAreaApplyMode>(paper, $"{id}_mode_v", fitter.ApplyMode,
                v => fitter.ApplyMode = v).Show());

        EditorGUI.Row(paper, $"{id}_edges", "Conform Edges", () =>
        {
            using (paper.Row($"{id}_edges_r").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
            {
                DrawEdgeToggle(paper, $"{id}_el", "Left", fitter.ConformLeft, v => fitter.ConformLeft = v);
                DrawEdgeToggle(paper, $"{id}_er", "Right", fitter.ConformRight, v => fitter.ConformRight = v);
                DrawEdgeToggle(paper, $"{id}_et", "Top", fitter.ConformTop, v => fitter.ConformTop = v);
                DrawEdgeToggle(paper, $"{id}_eb", "Bottom", fitter.ConformBottom, v => fitter.ConformBottom = v);
            }
        });

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_symx", "Symmetric Horizontal",
            fitter.SymmetricX, v => fitter.SymmetricX = v);
        XGuiInspectorWidgets.BoolRow(paper, $"{id}_symy", "Symmetric Vertical",
            fitter.SymmetricY, v => fitter.SymmetricY = v);
        XGuiInspectorWidgets.BoolRow(paper, $"{id}_cut", "Cutouts Only",
            fitter.CutoutsOnly, v => fitter.CutoutsOnly = v);

        Float4 pad = fitter.ExtraPadding;
        Origami.Foldout(paper, $"{id}_pad", "Extra Padding").DefaultExpanded(false).AnimateExpansion(false).Body(() =>
        {
            using (paper.Column($"{id}_pad_b").Height(UnitValue.Auto).Margin(14, 0, 0, 0).ColBetween(2).Enter())
            {
                EditorGUI.Row(paper, $"{id}_pl", "Left", () =>
                    Origami.NumericField<float>(paper, $"{id}_pl_v", pad.X,
                        v => fitter.ExtraPadding = new Float4(v, pad.Y, pad.Z, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_pb", "Bottom", () =>
                    Origami.NumericField<float>(paper, $"{id}_pb_v", pad.Y,
                        v => fitter.ExtraPadding = new Float4(pad.X, v, pad.Z, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_pr", "Right", () =>
                    Origami.NumericField<float>(paper, $"{id}_pr_v", pad.Z,
                        v => fitter.ExtraPadding = new Float4(pad.X, pad.Y, v, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_pt", "Top", () =>
                    Origami.NumericField<float>(paper, $"{id}_pt_v", pad.W,
                        v => fitter.ExtraPadding = new Float4(pad.X, pad.Y, pad.Z, v)).Show());
            }
        });

        // Live Screen.SafeArea / Screen.Cutouts diagnostic readout
        Rect safe = Screen.SafeArea;
        int cutoutCount = Screen.Cutouts.Length;
        string source = Screen.IsSimulatedDisplay ? "Simulator" : "Live Window";
        using (paper.Column($"{id}_info").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(4).Padding(8, 8, 6, 6).Margin(0, 0, 4, 0).ColBetween(2).Enter())
        {
            paper.Box($"{id}_i1").Height(16).IsNotInteractable()
                .Text($"{source}: {Screen.Width}×{Screen.Height} ({Screen.CurrentOrientation}) · Cutouts: {cutoutCount}",
                    EditorTheme.DefaultFont)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"{id}_i2").Height(16).IsNotInteractable()
                .Text($"SafeArea: ({safe.Min.X:F0}, {safe.Min.Y:F0})  {safe.Size.X:F0}×{safe.Size.Y:F0}",
                    EditorTheme.DefaultFont)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            if (fitter.GameObject.RectTransform is { } rt)
            {
                paper.Box($"{id}_i3").Height(16).IsNotInteractable()
                    .Text($"Anchors: Min({rt.AnchorMin.X:F3}, {rt.AnchorMin.Y:F3})  Max({rt.AnchorMax.X:F3}, {rt.AnchorMax.Y:F3})",
                        EditorTheme.DefaultFont)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.InkDim)
                    .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            }
        }
    }

    private static void DrawEdgeToggle(Paper paper, string id, string label, bool active, Action<bool> setter)
    {
        var btn = Origami.Button(paper, id, label, () => setter(!active))
            .Height(EditorTheme.RowHeight).Width(UnitValue.Stretch());
        if (active) btn.Primary();
        btn.Show();
    }
}

internal static class XGuiInspectorWidgets
{
    public static void BoolRow(Paper paper, string id, string label, bool value, Action<bool> setter)
        => EditorGUI.Row(paper, id, label, () =>
            Origami.Checkbox(paper, $"{id}_v", value, setter).Show());

    public static void DrawRaycastPaddingFoldout(Paper paper, string id, Graphic graphic)
    {
        Float4 pad = graphic.RaycastPadding;
        Origami.Foldout(paper, id, "Raycast Padding").DefaultExpanded(false).AnimateExpansion(false).Body(() =>
        {
            using (paper.Column($"{id}_body").Height(UnitValue.Auto).Margin(14, 0, 0, 0).ColBetween(2).Enter())
            {
                EditorGUI.Row(paper, $"{id}_l", "Left", () =>
                    Origami.NumericField<float>(paper, $"{id}_lv", pad.X,
                        v => graphic.RaycastPadding = new Float4(v, pad.Y, pad.Z, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_b", "Bottom", () =>
                    Origami.NumericField<float>(paper, $"{id}_bv", pad.Y,
                        v => graphic.RaycastPadding = new Float4(pad.X, v, pad.Z, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_r", "Right", () =>
                    Origami.NumericField<float>(paper, $"{id}_rv", pad.Z,
                        v => graphic.RaycastPadding = new Float4(pad.X, pad.Y, v, pad.W)).Show());
                EditorGUI.Row(paper, $"{id}_t", "Top", () =>
                    Origami.NumericField<float>(paper, $"{id}_tv", pad.W,
                        v => graphic.RaycastPadding = new Float4(pad.X, pad.Y, pad.Z, v)).Show());
            }
        });
    }
}

internal static class XGuiNativeSizeInspector
{
    public static void DrawSetNativeSizeButton(Paper paper, string id, Graphic graphic)
    {
        Origami.Button(paper, id, "Set Native Size", () =>
        {
            var rt = graphic.GameObject.RectTransform;
            if (rt == null) return;
            Undo.Snapshot(rt);
            graphic.SetNativeSize();
            EditorSceneManager.MarkDirty();
        }).Show();
    }
}

[CustomEditor(typeof(ListView))]
internal sealed class ListViewInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        ListView view = (ListView)target;
        if (EditorTheme.DefaultFont == null) return;
        Undo.SnapshotIfInteracting(view, paper);

        EditorGUI.Row(paper, $"{id}_arr", "Arrange", () =>
            Origami.EnumDropdown<ListView.ArrangeType>(paper, $"{id}_arr_v", view.Arrange, v => view.Arrange = v).Show());
        EditorGUI.Row(paper, $"{id}_ps", "Padding Start", () =>
            Origami.NumericField<float>(paper, $"{id}_ps_v", view.PaddingStart, v => view.PaddingStart = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_pe", "Padding End", () =>
            Origami.NumericField<float>(paper, $"{id}_pe_v", view.PaddingEnd, v => view.PaddingEnd = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_rd", "Recycle Distance", () =>
            Origami.NumericField<float>(paper, $"{id}_rd_v", view.RecycleDistance, v => view.RecycleDistance = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_ds", "Default Item Size", () =>
            Origami.NumericField<float>(paper, $"{id}_ds_v", view.DefaultItemSize, v => view.DefaultItemSize = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_lc", "Loop Count", () =>
            Origami.NumericField<int>(paper, $"{id}_lc_v", view.LoopCount, v => view.LoopCount = v).Min(0).Show());

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_snap", "Snap Enabled", view.SnapEnabled, v => view.SnapEnabled = v);
        if (view.SnapEnabled)
        {
            Origami.Foldout(paper, $"{id}_snap_f", "Snap Settings").DefaultExpanded(true).AnimateExpansion(false).Body(() =>
            {
                using (paper.Column($"{id}_snap_b").Height(UnitValue.Auto).Margin(14, 0, 0, 0).ColBetween(2).Enter())
                {
                    EditorGUI.Row(paper, $"{id}_isp", "Item Pivot", () =>
                        Origami.Slider(paper, $"{id}_isp_v", view.ItemSnapPivot, v => view.ItemSnapPivot = v, 0f, 1f).Format("F2").Show());
                    EditorGUI.Row(paper, $"{id}_vsp", "Viewport Pivot", () =>
                        Origami.Slider(paper, $"{id}_vsp_v", view.ViewportSnapPivot, v => view.ViewportSnapPivot = v, 0f, 1f).Format("F2").Show());
                    EditorGUI.Row(paper, $"{id}_ss", "Snap Speed", () =>
                        Origami.NumericField<float>(paper, $"{id}_ss_v", view.SnapSpeed, v => view.SnapSpeed = v).Min(0.01f).Show());
                    EditorGUI.Row(paper, $"{id}_svt", "Velocity Threshold", () =>
                        Origami.NumericField<float>(paper, $"{id}_svt_v", view.SnapVelocityThreshold, v => view.SnapVelocityThreshold = v).Min(0f).Show());
                }
            });
        }

        PropertyGridUtils.DrawField(paper, $"{id}_tpl", "Item Templates", typeof(System.Collections.Generic.List<ItemTemplateData>),
            view.ItemTemplates, _ => { }, 0);

        XGuiVirtualViewInspectorUtil.DrawRuntimeStats(paper, id, view.IsInitialized, view.ItemCount,
            view.ShownItemCount, view.InstantiatedItemCount, view.IdleItemCount,
            view.IsLooping ? $"Loop({view.LoopCount})" : $"Offset {view.ScrollOffset:F0} / {view.TotalSize:F0}");
    }
}

[CustomEditor(typeof(GridView))]
internal sealed class GridViewInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        GridView view = (GridView)target;
        if (EditorTheme.DefaultFont == null) return;
        Undo.SnapshotIfInteracting(view, paper);

        EditorGUI.Row(paper, $"{id}_ft", "Fixed Type", () =>
            Origami.EnumDropdown<GridView.GridFixedType>(paper, $"{id}_ft_v", view.FixedType, v => view.FixedType = v).Show());
        EditorGUI.Row(paper, $"{id}_fc", "Fixed Count", () =>
            Origami.NumericField<int>(paper, $"{id}_fc_v", view.FixedCount, v => view.FixedCount = v).Min(1).Show());
        EditorGUI.Row(paper, $"{id}_arr", "Arrange", () =>
            Origami.EnumDropdown<GridView.ArrangeType>(paper, $"{id}_arr_v", view.Arrange, v => view.Arrange = v).Show());

        XGuiVirtualViewInspectorUtil.Float2Row(paper, $"{id}_is", "Item Size", view.ItemSize, v => view.ItemSize = v);
        XGuiVirtualViewInspectorUtil.Float2Row(paper, $"{id}_ip", "Item Padding", view.ItemPadding, v => view.ItemPadding = v);
        XGuiVirtualViewInspectorUtil.Padding4Foldout(paper, $"{id}_pad", "Content Padding", view.Padding, v => view.Padding = v);

        EditorGUI.Row(paper, $"{id}_rd", "Recycle Distance", () =>
            Origami.NumericField<float>(paper, $"{id}_rd_v", view.RecycleDistance, v => view.RecycleDistance = v).Min(0f).Show());
        XGuiInspectorWidgets.BoolRow(paper, $"{id}_cross", "Allow Cross-Axis Scroll", view.AllowCrossAxisScroll, v => view.AllowCrossAxisScroll = v);

        XGuiInspectorWidgets.BoolRow(paper, $"{id}_snap", "Snap Enabled", view.SnapEnabled, v => view.SnapEnabled = v);
        if (view.SnapEnabled)
        {
            Origami.Foldout(paper, $"{id}_snap_f", "Snap Settings").DefaultExpanded(true).AnimateExpansion(false).Body(() =>
            {
                using (paper.Column($"{id}_snap_b").Height(UnitValue.Auto).Margin(14, 0, 0, 0).ColBetween(2).Enter())
                {
                    XGuiVirtualViewInspectorUtil.Float2Row(paper, $"{id}_isp", "Item Pivot", view.ItemSnapPivot, v => view.ItemSnapPivot = v);
                    XGuiVirtualViewInspectorUtil.Float2Row(paper, $"{id}_vsp", "Viewport Pivot", view.ViewportSnapPivot, v => view.ViewportSnapPivot = v);
                    EditorGUI.Row(paper, $"{id}_ss", "Snap Speed", () =>
                        Origami.NumericField<float>(paper, $"{id}_ss_v", view.SnapSpeed, v => view.SnapSpeed = v).Min(0.01f).Show());
                    EditorGUI.Row(paper, $"{id}_svt", "Velocity Threshold", () =>
                        Origami.NumericField<float>(paper, $"{id}_svt_v", view.SnapVelocityThreshold, v => view.SnapVelocityThreshold = v).Min(0f).Show());
                }
            });
        }

        PropertyGridUtils.DrawField(paper, $"{id}_tpl", "Item Templates", typeof(System.Collections.Generic.List<ItemTemplateData>),
            view.ItemTemplates, _ => { }, 0);

        XGuiVirtualViewInspectorUtil.DrawRuntimeStats(paper, id, view.IsInitialized, view.ItemCount,
            view.ShownItemCount, view.InstantiatedItemCount, view.IdleItemCount,
            $"{view.RowCount}x{view.ColumnCount} · {view.TotalWidth:F0}x{view.TotalHeight:F0}");
    }
}

[CustomEditor(typeof(StaggeredGridView))]
internal sealed class StaggeredGridViewInspector : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        StaggeredGridView view = (StaggeredGridView)target;
        if (EditorTheme.DefaultFont == null) return;
        Undo.SnapshotIfInteracting(view, paper);

        EditorGUI.Row(paper, $"{id}_arr", "Arrange", () =>
            Origami.EnumDropdown<StaggeredGridView.ArrangeType>(paper, $"{id}_arr_v", view.Arrange, v => view.Arrange = v).Show());
        EditorGUI.Row(paper, $"{id}_gc", "Group Count", () =>
            Origami.NumericField<int>(paper, $"{id}_gc_v", view.GroupCount, v => view.GroupCount = v).Min(1).Show());
        EditorGUI.Row(paper, $"{id}_cs", "Item Cross Size", () =>
            Origami.NumericField<float>(paper, $"{id}_cs_v", view.ItemCrossSize, v => view.ItemCrossSize = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_ps", "Padding Start", () =>
            Origami.NumericField<float>(paper, $"{id}_ps_v", view.PaddingStart, v => view.PaddingStart = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_pe", "Padding End", () =>
            Origami.NumericField<float>(paper, $"{id}_pe_v", view.PaddingEnd, v => view.PaddingEnd = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_cps", "Cross Padding Start", () =>
            Origami.NumericField<float>(paper, $"{id}_cps_v", view.CrossPaddingStart, v => view.CrossPaddingStart = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_cpe", "Cross Padding End", () =>
            Origami.NumericField<float>(paper, $"{id}_cpe_v", view.CrossPaddingEnd, v => view.CrossPaddingEnd = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_csp", "Cross Spacing", () =>
            Origami.NumericField<float>(paper, $"{id}_csp_v", view.CrossSpacing, v => view.CrossSpacing = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_msp", "Main Spacing", () =>
            Origami.NumericField<float>(paper, $"{id}_msp_v", view.MainSpacing, v => view.MainSpacing = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_rd", "Recycle Distance", () =>
            Origami.NumericField<float>(paper, $"{id}_rd_v", view.RecycleDistance, v => view.RecycleDistance = v).Min(0f).Show());
        EditorGUI.Row(paper, $"{id}_ds", "Default Item Size", () =>
            Origami.NumericField<float>(paper, $"{id}_ds_v", view.DefaultItemSize, v => view.DefaultItemSize = v).Min(0f).Show());

        PropertyGridUtils.DrawField(paper, $"{id}_tpl", "Item Templates", typeof(System.Collections.Generic.List<ItemTemplateData>),
            view.ItemTemplates, _ => { }, 0);

        XGuiVirtualViewInspectorUtil.DrawRuntimeStats(paper, id, view.IsInitialized, view.ItemCount,
            view.ShownItemCount, view.InstantiatedItemCount, view.IdleItemCount,
            $"{view.GroupCount} lanes · Offset {view.ScrollOffset:F0} / {view.TotalSize:F0}");
    }
}

internal static class XGuiVirtualViewInspectorUtil
{
    public static void Float2Row(Paper paper, string id, string label, Float2 value, Action<Float2> setter)
    {
        EditorGUI.Row(paper, id, label, () =>
        {
            using (paper.Row($"{id}_r").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
            {
                Origami.NumericField<float>(paper, $"{id}_x", value.X, v => setter(new Float2(v, value.Y)))
                    .DraggableLabel("X", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
                Origami.NumericField<float>(paper, $"{id}_y", value.Y, v => setter(new Float2(value.X, v)))
                    .DraggableLabel("Y", EditorTheme.Ink400, compact: true).Width(UnitValue.Stretch()).Show();
            }
        });
    }

    public static void Padding4Foldout(Paper paper, string id, string title, Float4 pad, Action<Float4> setter)
    {
        Origami.Foldout(paper, id, title).DefaultExpanded(false).AnimateExpansion(false).Body(() =>
        {
            using (paper.Column($"{id}_b").Height(UnitValue.Auto).Margin(14, 0, 0, 0).ColBetween(2).Enter())
            {
                EditorGUI.Row(paper, $"{id}_l", "Left", () =>
                    Origami.NumericField<float>(paper, $"{id}_lv", pad.X, v => setter(new Float4(v, pad.Y, pad.Z, pad.W))).Min(0f).Show());
                EditorGUI.Row(paper, $"{id}_bt", "Bottom", () =>
                    Origami.NumericField<float>(paper, $"{id}_btv", pad.Y, v => setter(new Float4(pad.X, v, pad.Z, pad.W))).Min(0f).Show());
                EditorGUI.Row(paper, $"{id}_r", "Right", () =>
                    Origami.NumericField<float>(paper, $"{id}_rv", pad.Z, v => setter(new Float4(pad.X, pad.Y, v, pad.W))).Min(0f).Show());
                EditorGUI.Row(paper, $"{id}_t", "Top", () =>
                    Origami.NumericField<float>(paper, $"{id}_tv", pad.W, v => setter(new Float4(pad.X, pad.Y, pad.Z, v))).Min(0f).Show());
            }
        });
    }

    public static void DrawRuntimeStats(Paper paper, string id, bool initialized, int count, int shown, int created, int idle, string detail)
    {
        using (paper.Column($"{id}_stats").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .BackgroundColor(EditorTheme.Neutral100).Rounded(4).Padding(8, 8, 6, 6).Margin(0, 0, 4, 0).ColBetween(2).Enter())
        {
            string line1 = initialized ? $"Runtime: {count} items · Shown {shown} · Pool {created} ({idle} idle)" : "Edit mode (virtualized at runtime)";
            paper.Box($"{id}_s1").Height(16).IsNotInteractable()
                .Text(line1, EditorTheme.DefaultFont)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.AccentText)
                .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            if (initialized)
            {
                paper.Box($"{id}_s2").Height(16).IsNotInteractable()
                    .Text(detail, EditorTheme.DefaultFont)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                    .Alignment(XEngine.PaperUI.TextAlignment.MiddleLeft).TextTruncate();
            }
        }
    }
}
