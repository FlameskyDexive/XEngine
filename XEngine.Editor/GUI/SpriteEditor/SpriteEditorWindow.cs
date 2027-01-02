// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Canvas = XEngine.Quill.Canvas;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Dock window for editing a texture's sprites. Sprite config lives in the texture's <c>.meta</c>
/// (via <see cref="TextureSpriteMeta"/>). In Multiple mode the canvas is a full authoring surface
/// (drag to make rects, move/resize, slice); in Single mode there is one fixed full-texture rect and only
/// the border + pivot are editable. Rects use corner + whole-edge resize handles, green border handles, and
/// a draggable pivot. Apply writes the sprite settings and reimports the texture.
/// </summary>
public partial class SpriteEditorWindow : DockPanel
{
    [MenuItem("Window/Tools/Sprite Editor", priority: 200)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(SpriteEditorWindow));

    private enum DragMode { None, Create, Move, ResizeRect, MovePivot, MoveBorder }
    // Matches the component order of SpriteSliceData.Border.
    private enum BorderSide { None = -1, Left, Top, Right, Bottom }

    private const float HandleDraw = 7f;
    private const float HandleHit = 8f;
    private const float EdgeHit = 5f;
    private const float PivotRadius = 6f;
    private const float PivotHit = 9f;
    internal const float ToolbarHeight = 21f;
    internal const float ToolbarButtonHeight = 21f;

    private Guid _textureGuid;
    private AssetRef<Texture2D> _texture;
    private SpriteEditTarget _target = new();
    private SpriteImportSettings _settings => _target.Settings;
    private Action? _duplicateAction, _deleteAction, _sliceAction, _reviewAction;
    private string? _applyError;
    private DialogModal? _closeDialog;

    private readonly Canvas2DView _view = new();
    private int _selected = -1;
    private bool _needsFrame = true;

    private bool _slicingOpen;
    private float _slicingBtnX, _slicingBtnY;

    private float _cvX, _cvY, _cvW, _cvH;

    private DragMode _drag = DragMode.None;
    private int _resizeHandle = -1;
    private BorderSide _borderSide = BorderSide.None;
    private Float4 _startRect;
    private Float2 _startContent;
    private Float2 _createStart, _createEnd;
    private EditSnapshot? _dragBefore;
    private bool _dragChanged;

    public override string Title => $"Sprite: {_texture.Res?.Name ?? "?"}";
    public override string Icon => EditorIcons.Image;
    public override Float2 MinimumSize => new(720f, 420f);

    private bool IsSingle => _settings.Mode == SpriteMode.Single;

    // --- Open / persistence ----------------------------------------------------------

    public static void OpenFor(Guid textureGuid)
    {
        var panel = new SpriteEditorWindow();
        panel.Load(textureGuid);
        EditorApplication.Instance?.OpenPanelInstance(panel, 1100, 720);
    }

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        if (_textureGuid == Guid.Empty) return false;
        state["texture"] = _textureGuid.ToString();
        state["selected"] = _selected;
        state["slicingOpen"] = _slicingOpen;
        state["zoom"] = _view.Zoom;
        state["panX"] = _view.Pan.X;
        state["panY"] = _view.Pan.Y;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        if (Guid.TryParse(state["texture"]?.GetValue<string>(), out Guid guid))
            Load(guid);
        if (state["selected"] is System.Text.Json.Nodes.JsonValue selected && selected.TryGetValue(out int selectedIndex))
            _selected = selectedIndex;
        if (state["slicingOpen"] is System.Text.Json.Nodes.JsonValue slicing && slicing.TryGetValue(out bool slicingOpen))
            _slicingOpen = slicingOpen;
        if (state["zoom"] is System.Text.Json.Nodes.JsonValue zoom && zoom.TryGetValue(out float storedZoom))
            _view.Zoom = storedZoom;
        if (state["panX"] is System.Text.Json.Nodes.JsonValue panX && panX.TryGetValue(out float storedPanX)
            && state["panY"] is System.Text.Json.Nodes.JsonValue panY && panY.TryGetValue(out float storedPanY))
        {
            _view.Pan = new Float2(storedPanX, storedPanY);
            _needsFrame = false;
        }
    }

    private void Load(Guid textureGuid)
    {
        _textureGuid = textureGuid;
        _texture = new AssetRef<Texture2D>(textureGuid);
        _texture.EnsureLoaded();
        _target = SpriteEditRegistry.Get(textureGuid);
        _needsFrame = true;
        SelectInitialSlice();
    }

    public override bool CanClose(Action retryClose)
    {
        if (_closeDialog != null && Modal.Contains(_closeDialog)) return false;
        if (_drag != DragMode.None) DragEnd();
        if (!_target.Dirty || _textureGuid == Guid.Empty) return true;

        string name = _texture.Res?.Name ?? EditorAssetBackend.Instance?.GuidToPath(_textureGuid) ?? Title;
        string message = Loc.Get("dialog.unsaved_sprite_body", new { name });
        var dialog = new DialogModal
        {
            Title = "Sprite Editor",
            Width = 440,
            DrawContent = paper =>
            {
                paper.Box("se_close_message").Height(UnitValue.Auto)
                    .Text(message, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSize).Wrap(XEngine.Scribe.TextWrapMode.Wrap);
                DrawApplyError(paper);
            }
        };
        void Resolve(bool apply)
        {
            if (!Modal.Contains(dialog)) return;
            if (apply) ApplyChanges();
            else if (_target.Dirty) SpriteEditRegistry.Reload(_textureGuid);
            if (_target.Dirty) return;
            Modal.Remove(dialog);
            _closeDialog = null;
            retryClose();
        }
        dialog.Button(Loc.Get("dialog.discard_scene"), () => Resolve(false));
        dialog.Button(Loc.Get("common.cancel"), () => Modal.Remove(dialog));
        dialog.Button(Loc.Get("inspector.apply"), () => Resolve(true), OrigamiVariant.Primary);

        _closeDialog = dialog;
        var app = EditorApplication.Instance;
        Modal.Push(dialog, app?.Workspace.FindOwner(this)?.Paper ?? app?.PaperInstance);
        return false;
    }

    internal bool OwnsSaveShortcut()
    {
        if (EditorApplication.Instance is not { } app) return ReferenceEquals(DockSpace.FocusedPanel, this);
        var host = app.Workspace.FindOwner(this);
        if (host == null || !host.IsPanelVisible(this)) return false;
        if (host.Id == 0) return ReferenceEquals(DockSpace.FocusedPanel, this);

        // Returning to a detached window via its title bar need not generate a dock tab press.
        return host.IsNativeFocused && (ReferenceEquals(DockSpace.FocusedPanel, this)
            || (host.DockSpace.Root.IsLeaf && host.DockSpace.FloatingWindows.Count == 0));
    }

    private void ApplyChanges()
    {
        if (!_target.Dirty || _textureGuid == Guid.Empty) return;
        try
        {
            TextureAssetEditor.ApplySpriteChanges(_target);
            _applyError = null;
        }
        catch (Exception ex)
        {
            _applyError = ex.Message;
            Debug.LogError($"[Sprite Editor] Apply failed for {_texture.Res?.Name}: {ex.Message}");
        }
    }

    private void RevertChanges()
    {
        _applyError = null;
        // Register the reload as an undo step, like any other edit (but without Mutate's forced
        // Dirty = true, since Reload already correctly clears it). Without this, the prior Mutate
        // records already on the (global) undo stack are unaware the settings were just reloaded,
        // so a Ctrl+Z would replay a stale pre-revert snapshot and silently resurrect the edits
        // Revert just discarded.
        EditSnapshot before = Capture();
        SpriteEditRegistry.Reload(_textureGuid);
        EditSnapshot after = Capture();
        Undo.RegisterAction("Revert Sprite Changes", () => Restore(before), () => Restore(after));

        SelectInitialSlice();
    }

    private void SelectInitialSlice()
    {
        // Multiple mode can also contain a single, full-texture sprite.
        _selected = _settings.Slices.Count == 1 ? 0 : -1;
        EnsureSingleSlice();
    }

    // Single mode always has exactly one full-texture slice; keep pivot/border of any existing one.
    private void EnsureSingleSlice()
    {
        if (!IsSingle || _texture.Res is not Texture2D tex) return;
        if (_settings.Slices.Count == 0)
            _settings.Slices.Add(new SpriteSliceData
            {
                SpriteId = string.IsNullOrWhiteSpace(_settings.SingleSpriteId) ? SpriteSliceData.NewId() : _settings.SingleSpriteId,
                Name = tex.Name,
                Alignment = _settings.GeneratedPivot,
            });
        var slice = _settings.Slices[0];
        slice.Rect = new SpriteRect(0, 0, (int)tex.Width, (int)tex.Height);
        if (_settings.Slices.Count > 1) _settings.Slices = new List<SpriteSliceData> { slice };
        _selected = 0;
    }

    private bool Valid(int i) => i >= 0 && i < _settings.Slices.Count;

    // --- Undo -----------------------------------------------------------------------

    private sealed class EditSnapshot
    {
        public SpriteMode Mode;
        public List<SpriteSliceData> Slices = new();
        public float PixelsPerUnit;
        public bool GenerateTightMesh;
        public float TightMeshDetail;
        public byte TightMeshAlphaThreshold;
    }

    private static SpriteSliceData CloneSlice(SpriteSliceData s) => s.Snapshot();

    private EditSnapshot Capture() => new()
    {
        Mode = _settings.Mode,
        Slices = _settings.Slices.ConvertAll(CloneSlice),
        PixelsPerUnit = _settings.PixelsPerUnit,
        GenerateTightMesh = _settings.GenerateTightMesh,
        TightMeshDetail = _settings.TightMeshDetail,
        TightMeshAlphaThreshold = _settings.TightMeshAlphaThreshold,
    };

    private void Restore(EditSnapshot s)
    {
        _settings.Mode = s.Mode;
        _settings.Slices = s.Slices.ConvertAll(CloneSlice);
        _settings.PixelsPerUnit = s.PixelsPerUnit;
        _settings.GenerateTightMesh = s.GenerateTightMesh;
        _settings.TightMeshDetail = s.TightMeshDetail;
        _settings.TightMeshAlphaThreshold = s.TightMeshAlphaThreshold;
        if (_selected >= _settings.Slices.Count) _selected = _settings.Slices.Count - 1;
        _target.Dirty = true;
    }

    private void Mutate(string desc, Action change, bool coalesce = false)
    {
        EditSnapshot before = Capture();
        change();
        EditSnapshot after = Capture();
        if (coalesce)
            Undo.RegisterCoalescableAction(desc, () => Restore(before), () => Restore(after));
        else
            Undo.RegisterAction(desc, () => Restore(before), () => Restore(after));
        _target.Dirty = true;
    }

    // --- Root ------------------------------------------------------------------------

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (EditorTheme.DefaultFont == null) return;
        EnsureSingleSlice();

        // Live field edits can be applied without leaving the Border or Pivot input.
        if (_target.Dirty && _drag == DragMode.None && !Modal.IsOpen && !ContextMenu.IsOpen
            && EditorSurfaceInput.IsShortcutPressed(paper, "Global/Save") && OwnsSaveShortcut())
            ApplyChanges();

        using (paper.Column("se_root").Width(UnitValue.Stretch()).Height(UnitValue.Stretch()).Enter())
        {
            DrawToolbar(paper);
            paper.Box("se_hdiv").Width(UnitValue.Stretch()).Height(1)
                .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            using (paper.Row("se_body").Width(UnitValue.Stretch()).Height(UnitValue.Stretch()).Enter())
            {
                DrawCanvas(paper);
                paper.Box("se_vdiv").Width(1).Height(UnitValue.Stretch())
                    .BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
                DrawSidebar(paper, height, width);
            }
        }

        if (IsSingle) _slicingOpen = false;
        if (_slicingOpen)
            DrawSlicingPopover(paper);

        if (_closeDialog != null)
        {
            if (Modal.Contains(_closeDialog)) return;
            _closeDialog = null;
        }
        if (Modal.IsOpen) return;
        if ((Input.GetMouseButton(1) || Input.GetMouseButton(2)) && PointerInCanvas(paper))
        {
            _view.PanBy(paper.PointerDelta);
            ClampPan();
        }

        if (Input.GetKeyDown(KeyCode.Delete) && !IsSingle && _drag == DragMode.None && PointerInCanvas(paper) && Valid(_selected))
            DeleteSelected();
    }

    private bool PointerInCanvas(Paper paper)
    {
        Float2 p = paper.PointerPos;
        return p.X >= _cvX && p.X <= _cvX + _cvW && p.Y >= _cvY && p.Y <= _cvY + _cvH;
    }

    private void DeleteSelected()
    {
        if (IsSingle || !Valid(_selected)) return;
        int idx = _selected;
        var slice = _settings.Slices[idx];
        void Delete()
        {
            if (!Valid(idx) || !ReferenceEquals(_settings.Slices[idx], slice)) return;
            Mutate("Delete Sprite", () =>
            {
                _settings.Slices.RemoveAt(idx);
                _selected = Math.Min(idx, _settings.Slices.Count - 1);
            });
        }
        var uses = SpriteReslicePlan.References(_textureGuid, slice.SpriteId);
        if (uses.Length > 0) ConfirmRemoval(slice.Name, uses, Delete);
        else Delete();
    }

    // --- Toolbar + slicing popup -----------------------------------------------------

    private void DrawToolbar(Paper paper)
    {
        using (paper.Row("se_toolbar").Width(UnitValue.Stretch()).Height(ToolbarHeight)
            .Padding(8, 0).ColBetween(6).Enter())
        {
            if (!IsSingle)
            {
                using (paper.Box("se_slicing_wrap").Width(UnitValue.Auto).Height(UnitValue.Stretch())
                    .Margin(UnitValue.Auto, UnitValue.ZeroPixels)
                    .OnPostLayout((h, r) => { _slicingBtnX = (float)r.Min.X; _slicingBtnY = (float)r.Max.Y; })
                    .Enter())
                    Origami.Button(paper, "se_slicing", $"{EditorIcons.BorderAll}  Slicing", () => _slicingOpen = !_slicingOpen)
                        .Height(ToolbarButtonHeight).Show();
            }

            if (_target.Dirty)
                paper.Box("se_dirty").Width(62).Height(ToolbarButtonHeight)
                    .Text("Unsaved", EditorTheme.DefaultFont!).TextColor(EditorTheme.AccentText)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

            Origami.IconButton(paper, "se_frame", EditorIcons.RotateLeft, () =>
            {
                _view.Reset();
                _needsFrame = true;
            }).Width(ToolbarButtonHeight).Height(ToolbarButtonHeight).Tooltip("Frame texture").Show();

            paper.Box("se_spacer").Width(UnitValue.Stretch());

            Origami.Button(paper, "se_revert", "Revert", RevertChanges).Ghost().Disabled(!_target.Dirty)
                .Height(ToolbarButtonHeight).Show();
            Origami.Button(paper, "se_apply", "Apply", ApplyChanges)
                .Disabled(!_target.Dirty || _textureGuid == Guid.Empty)
                .Height(ToolbarButtonHeight).Show();
        }
    }

    // Anchored popover (ColorField-style) under the Slicing button: labeled settings + a Slice button.
    private void DrawSlicingPopover(Paper paper)
    {
        paper.Box("se_slice_backdrop")
            .PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch())
            .Layer(Layer.Overlay)
            .OnClick(_ => _slicingOpen = false);

        using (paper.Column("se_slice_pop")
            .PositionType(PositionType.SelfDirected).Position(_slicingBtnX, _slicingBtnY + 4)
            .Width(300).Height(UnitValue.Auto)
            .Layer(Layer.Overlay + 1)
            .BackgroundColor(Origami.Current.Popover)
            .BorderColor(System.Drawing.Color.FromArgb(255, 60, 62, 72)).BorderWidth(1).Rounded(6)
            .Padding(8).ColBetween(6)
            .StopEventPropagation()
            .Enter())
        {
            DrawSlicingSettings(paper);
            if (_settings.Slices.Count > 0)
                Origami.Button(paper, "se_slice_review", "Review mappings", _reviewAction ??= () => RunSliceCore(true))
                    .FullWidth().Tooltip("Review even exact matches if the artwork moved within an unchanged grid.").Show();
            Origami.Button(paper, "se_slice_do", $"{EditorIcons.BorderAll}  Slice", _sliceAction ??= () => RunSliceCore(false))
                .Primary().FullWidth().Show();
        }
    }

    private void DrawSlicingSettings(Paper paper)
    {
        EditorGUI.Row(paper, "sp_mode", "Mode", () =>
            Origami.EnumDropdown<SpriteSlicingTool>(paper, "sp_mode_v", _settings.SlicingTool,
                v => { _settings.SlicingTool = v; _target.Dirty = true; }).Show());

        EditorGUI.Row(paper, "sp_pivot", "Generated Pivot", () =>
            Origami.EnumDropdown<SpriteAlignment>(paper, "sp_pivot_v", _settings.GeneratedPivot,
                v => { _settings.GeneratedPivot = v; _target.Dirty = true; }).Show());

        switch (_settings.SlicingTool)
        {
            case SpriteSlicingTool.GridBySize:
                Int2Row(paper, "sp_cell", "Pixel Size", _settings.GridCellSize, v => _settings.GridCellSize = v);
                Int2Row(paper, "sp_off", "Offset", _settings.GridOffset, v => _settings.GridOffset = v);
                Int2Row(paper, "sp_pad", "Padding", _settings.GridPadding, v => _settings.GridPadding = v);
                BoolRow(paper, "sp_keep", "Keep Empty Rects", _settings.KeepEmptyRects, v => _settings.KeepEmptyRects = v);
                break;
            case SpriteSlicingTool.GridByCount:
                Int2Row(paper, "sp_count", "Column / Row Count", _settings.GridCellCount, v => _settings.GridCellCount = v);
                Int2Row(paper, "sp_off", "Offset", _settings.GridOffset, v => _settings.GridOffset = v);
                Int2Row(paper, "sp_pad", "Padding", _settings.GridPadding, v => _settings.GridPadding = v);
                BoolRow(paper, "sp_keep", "Keep Empty Rects", _settings.KeepEmptyRects, v => _settings.KeepEmptyRects = v);
                break;
            case SpriteSlicingTool.Isometric:
                Int2Row(paper, "sp_cell", "Pixel Size", _settings.GridCellSize, v => _settings.GridCellSize = v);
                Int2Row(paper, "sp_off", "Offset", _settings.GridOffset, v => _settings.GridOffset = v);
                BoolRow(paper, "sp_keep", "Keep Empty Rects", _settings.KeepEmptyRects, v => _settings.KeepEmptyRects = v);
                BoolRow(paper, "sp_alt", "Is Alternate", _settings.IsoIsAlternate, v => _settings.IsoIsAlternate = v);
                break;
            case SpriteSlicingTool.Automatic:
                Origami.Label(paper, "sp_auto", "Detects rects from connected opaque (alpha) regions.").Show();
                break;
        }
    }

    private void Int2Row(Paper paper, string id, string label, Int2 value, Action<Int2> set)
        => EditorGUI.Row(paper, id, label, () =>
            Origami.Int2Field(paper, $"{id}_v", value, v => { set(v); _target.Dirty = true; }).Show());

    private void BoolRow(Paper paper, string id, string label, bool value, Action<bool> set)
        => EditorGUI.Row(paper, id, label, () =>
            Origami.Checkbox(paper, $"{id}_v", value, v => { set(v); _target.Dirty = true; }).Show());

    private void RunSliceCore(bool forceReview)
    {
        if (_texture.Res is not Texture2D tex) return;
        int texW = (int)tex.Width, texH = (int)tex.Height;
        byte[]? alpha = (_settings.SlicingTool == SpriteSlicingTool.Automatic || !_settings.KeepEmptyRects)
            ? SpriteSlicer.ReadAlpha(tex) : null;
        _slicingOpen = false;
        var generated = SpriteSlicer.Generate(_settings, texW, texH, alpha, tex.Name);
        if (_settings.Slices.Count == 0) SetSlices(generated);
        else ReviewSlices(generated, forceReview);
    }

    // --- Canvas ----------------------------------------------------------------------

    private void DrawCanvas(Paper paper)
    {
        PaperCursor cursor = HoverCursor(paper, out BorderSide hoveredBorder, out bool hoveredPivot);
        using (paper.Box("se_canvas").Width(UnitValue.Stretch()).Height(UnitValue.Stretch())
            .BackgroundColor(System.Drawing.Color.FromArgb(255, 24, 25, 29)).Clip()
            .Cursor(cursor)
            .OnScroll(e =>
            {
                float factor = e.Delta > 0 ? Canvas2DView.ZoomStep : 1f / Canvas2DView.ZoomStep;
                _view.ZoomBy(factor, e.RelativePosition);
                ClampPan();
            })
            // A one-pixel edit can be smaller than Paper's drag threshold. Capture
            // the guide or pivot on press and include the final move on release.
            .OnPress(e =>
            {
                if (!hoveredPivot && hoveredBorder == BorderSide.None) return;
                _drag = hoveredPivot ? DragMode.MovePivot : DragMode.MoveBorder;
                _borderSide = hoveredBorder;
                _startContent = ContentAt(e.PointerPosition);
                _dragBefore = Capture();
                _dragChanged = false;
            })
            .OnClick(e => ClickSelect(e.PointerPosition))
            .OnDragStart(e => DragStart(e.StartPosition))
            .OnDragging(e => DragUpdate(e.PointerPosition))
            .OnRelease(e =>
            {
                if (_drag is DragMode.MoveBorder or DragMode.MovePivot) DragUpdate(e.PointerPosition);
                DragEnd();
            })
            .OnPostLayout((handle, rect) =>
            {
                _cvX = (float)rect.Min.X; _cvY = (float)rect.Min.Y;
                _cvW = (float)rect.Size.X; _cvH = (float)rect.Size.Y;

                if (_needsFrame && _texture.Res is Texture2D t && _cvW > 1 && _cvH > 1)
                {
                    _view.Frame(t.Width, t.Height, new Float2(_cvW, _cvH));
                    ClampPan();
                    _needsFrame = false;
                }

                paper.Draw(ref handle, (canvas, r) =>
                {
                    BorderSide active = _drag == DragMode.MoveBorder ? _borderSide : hoveredBorder;
                    DrawContent(canvas, (float)r.Min.X, (float)r.Min.Y, (float)r.Size.X, (float)r.Size.Y, active);
                    if (!Valid(_selected)) return;
                    var slice = _settings.Slices[_selected];
                    if (active != BorderSide.None)
                        DrawReadout(canvas, paper.PointerPos, $"{active}  {slice.Border[(int)active]:0.##} px");
                    else if (hoveredPivot || _drag == DragMode.MovePivot)
                    {
                        Float2 p = slice.PivotIn(slice.PivotUnit);
                        DrawReadout(canvas, paper.PointerPos, slice.PivotUnit == PivotUnitMode.Pixels
                            ? $"Pivot  X {p.X:0.###}   Y {p.Y:0.###} px"
                            : $"Pivot  X {p.X:0.#####}   Y {p.Y:0.#####}");
                    }
                });
            })
            .Enter())
        {
        }
    }

    // --- Coordinate helpers ----------------------------------------------------------

    private Float2 ContentAt(Float2 pointer) => _view.CanvasToContent(pointer - new Float2(_cvX, _cvY));

    private Float2 ScreenOf(Float2 content) => new Float2(_cvX, _cvY) + _view.ContentToCanvas(content);

    private static Float4 DisplayRect(SpriteRect rc, int texH) => new(rc.X, texH - rc.MaxY, rc.Width, rc.Height);

    private static SpriteRect ToSpriteRect(float dx, float dy, float dw, float dh, int texH)
    {
        int rx = (int)MathF.Round(dx), ry = (int)MathF.Round(dy);
        int rw = Math.Max(1, (int)MathF.Round(dw)), rh = Math.Max(1, (int)MathF.Round(dh));
        return new SpriteRect(rx, texH - ry - rh, rw, rh);
    }

    private static void ClampDisplay(ref float dx, ref float dy, ref float dw, ref float dh, int texW, int texH)
    {
        dw = Math.Clamp(dw, 1, texW);
        dh = Math.Clamp(dh, 1, texH);
        dx = Math.Clamp(dx, 0, texW - dw);
        dy = Math.Clamp(dy, 0, texH - dh);
    }

    private static Float2 ClampContent(Float2 c, int texW, int texH)
        => new(Math.Clamp(c.X, 0, texW), Math.Clamp(c.Y, 0, texH));

    private static Float2 PivotContent(SpriteSliceData s, int texH)
    {
        Float2 p = s.PivotIn(PivotUnitMode.Pixels);
        return new Float2(s.Rect.X + p.X, texH - (s.Rect.Y + p.Y));
    }

    // Handle content positions. Corners: 0=TL,2=TR,4=BR,6=BL. Edge-mids (for hit math): 1,3,5,7.
    private static Float2 HandleContent(Float4 dr, int i) => i switch
    {
        0 => new Float2(dr.X, dr.Y),
        1 => new Float2(dr.X + dr.Z * 0.5f, dr.Y),
        2 => new Float2(dr.X + dr.Z, dr.Y),
        3 => new Float2(dr.X + dr.Z, dr.Y + dr.W * 0.5f),
        4 => new Float2(dr.X + dr.Z, dr.Y + dr.W),
        5 => new Float2(dr.X + dr.Z * 0.5f, dr.Y + dr.W),
        6 => new Float2(dr.X, dr.Y + dr.W),
        _ => new Float2(dr.X, dr.Y + dr.W * 0.5f),
    };

    private static Float2 BorderHandleContent(Float4 dr, Float4 b, BorderSide side) => side switch
    {
        BorderSide.Left => new Float2(dr.X + b.X, dr.Y + dr.W * 0.5f),
        BorderSide.Top => new Float2(dr.X + dr.Z * 0.5f, dr.Y + b.Y),
        BorderSide.Right => new Float2(dr.X + dr.Z - b.Z, dr.Y + dr.W * 0.5f),
        _ => new Float2(dr.X + dr.Z * 0.5f, dr.Y + dr.W - b.W),
    };

    private static bool HorizontalDrag(BorderSide side) => side is BorderSide.Left or BorderSide.Right;

    private static BorderSide Opposite(BorderSide side) => side switch
    {
        BorderSide.Left => BorderSide.Right,
        BorderSide.Top => BorderSide.Bottom,
        BorderSide.Right => BorderSide.Left,
        _ => BorderSide.Top,
    };

    private static float MaxInset(SpriteSliceData s, BorderSide side)
    {
        int span = HorizontalDrag(side) ? s.Rect.Width : s.Rect.Height;
        return MathF.Max(0, span - s.Border[(int)Opposite(side)]);
    }

    // --- Interaction -----------------------------------------------------------------

    private void ClickSelect(Float2 pointer)
    {
        if (_drag != DragMode.None || IsSingle) return;
        if (_texture.Res is not Texture2D tex) return;
        _selected = HitBody(ContentAt(pointer), (int)tex.Height);
    }

    private void DragStart(Float2 pointer)
    {
        if (_drag is DragMode.MoveBorder or DragMode.MovePivot) return;
        if (_texture.Res is not Texture2D tex) { _drag = DragMode.None; return; }
        int texW = (int)tex.Width, texH = (int)tex.Height;
        Float2 content = ContentAt(pointer);

        _dragBefore = Capture();
        _dragChanged = false;

        if (!IsSingle && Valid(_selected))
        {
            SpriteSliceData s = _settings.Slices[_selected];
            int corner = HitCorner(pointer, s.Rect, texH);
            int handle = corner >= 0 ? corner : HitEdge(pointer, s.Rect, texH);
            if (handle >= 0)
            {
                _drag = DragMode.ResizeRect;
                _resizeHandle = handle;
                _startRect = DisplayRect(s.Rect, texH);
                return;
            }
        }

        if (IsSingle) { _drag = DragMode.None; return; }

        int body = HitBody(content, texH);
        if (body >= 0)
        {
            _selected = body;
            _drag = DragMode.Move;
            _startRect = DisplayRect(_settings.Slices[body].Rect, texH);
            _startContent = content;
            return;
        }

        _createStart = _createEnd = ClampContent(content, texW, texH);
        _drag = DragMode.Create;
    }

    private void DragUpdate(Float2 pointer)
    {
        if (_texture.Res is not Texture2D tex) return;
        int texW = (int)tex.Width, texH = (int)tex.Height;
        Float2 content = ContentAt(pointer);

        switch (_drag)
        {
            case DragMode.Create:
                _createEnd = ClampContent(content, texW, texH);
                break;

            case DragMode.Move when Valid(_selected):
            {
                Float2 delta = content - _startContent;
                float dx = _startRect.X + delta.X, dy = _startRect.Y + delta.Y, dw = _startRect.Z, dh = _startRect.W;
                ClampDisplay(ref dx, ref dy, ref dw, ref dh, texW, texH);
                _settings.Slices[_selected].Rect = ToSpriteRect(dx, dy, dw, dh, texH);
                _dragChanged = true;
                break;
            }

            case DragMode.ResizeRect when Valid(_selected):
            {
                Float2 c = ClampContent(content, texW, texH);
                float left = _startRect.X, top = _startRect.Y, right = _startRect.X + _startRect.Z, bottom = _startRect.Y + _startRect.W;
                if (_resizeHandle is 0 or 6 or 7) left = c.X;
                if (_resizeHandle is 2 or 3 or 4) right = c.X;
                if (_resizeHandle is 0 or 1 or 2) top = c.Y;
                if (_resizeHandle is 4 or 5 or 6) bottom = c.Y;

                float dx = MathF.Min(left, right), dy = MathF.Min(top, bottom);
                float dw = MathF.Max(1, MathF.Abs(right - left)), dh = MathF.Max(1, MathF.Abs(bottom - top));
                ClampDisplay(ref dx, ref dy, ref dw, ref dh, texW, texH);
                _settings.Slices[_selected].Rect = ToSpriteRect(dx, dy, dw, dh, texH);
                _dragChanged = true;
                break;
            }

            case DragMode.MovePivot when Valid(_selected) && _dragBefore != null:
            {
                SpriteSliceData s = _settings.Slices[_selected];
                SpriteSliceData before = _dragBefore.Slices[_selected];
                Float2 start = before.PivotIn(before.PivotUnit);
                Float2 delta = content - _startContent;
                delta.Y = -delta.Y;
                if (before.PivotUnit == PivotUnitMode.Pixels)
                    delta = new Float2(MathF.Round(delta.X), MathF.Round(delta.Y));
                else
                    delta /= new Float2(Math.Max(1, before.Rect.Width), Math.Max(1, before.Rect.Height));
                _dragChanged = delta != Float2.Zero;
                s.Alignment = _dragChanged ? SpriteAlignment.Custom : before.Alignment;
                s.CustomPivot = _dragChanged ? start + delta : before.CustomPivot;
                break;
            }

            case DragMode.MoveBorder when Valid(_selected) && _dragBefore != null:
            {
                SpriteSliceData s = _settings.Slices[_selected];
                SpriteSliceData before = _dragBefore.Slices[_selected];
                Float2 delta = content - _startContent;
                float offset = HorizontalDrag(_borderSide) ? delta.X : delta.Y;
                if (_borderSide is BorderSide.Right or BorderSide.Bottom) offset = -offset;
                // Coincident guides share a handle. The first movement separates the
                // guide on that side, then the drag stays attached to it.
                if (!_dragChanged && offset > 0 && before.Border[(int)_borderSide] == MaxInset(before, _borderSide))
                {
                    _borderSide = Opposite(_borderSide);
                    offset = -offset;
                }
                int index = (int)_borderSide;
                float start = before.Border[index];
                float inset = MathF.Round(start + offset, MidpointRounding.AwayFromZero);
                s.Border[index] = offset == 0 ? start : Math.Clamp(inset, 0, MaxInset(before, _borderSide));
                _dragChanged = s.Border[index] != start;
                break;
            }
        }
    }

    private void DragEnd()
    {
        string? desc = null;

        if (_drag == DragMode.Create && _texture.Res is Texture2D tex)
        {
            int texW = (int)tex.Width, texH = (int)tex.Height;
            float dx = MathF.Min(_createStart.X, _createEnd.X), dy = MathF.Min(_createStart.Y, _createEnd.Y);
            float dw = MathF.Abs(_createEnd.X - _createStart.X), dh = MathF.Abs(_createEnd.Y - _createStart.Y);
            if (dw >= 2 && dh >= 2)
            {
                ClampDisplay(ref dx, ref dy, ref dw, ref dh, texW, texH);
                if (_settings.Mode == SpriteMode.None) _settings.Mode = SpriteMode.Multiple;
                _settings.Slices.Add(new SpriteSliceData
                {
                    SpriteId = SpriteSliceData.NewId(),
                    Name = $"{tex.Name}_{_settings.Slices.Count}",
                    Rect = ToSpriteRect(dx, dy, dw, dh, texH),
                    Alignment = _settings.GeneratedPivot,
                    CustomPivot = Sprite.PivotFromAlignment(_settings.GeneratedPivot),
                    PivotUnit = PivotUnitMode.Normalized,
                });
                _selected = _settings.Slices.Count - 1;
                desc = "Create Sprite";
            }
        }
        else if (_dragChanged)
        {
            desc = _drag switch
            {
                DragMode.Move => "Move Sprite",
                DragMode.ResizeRect => "Resize Sprite",
                DragMode.MovePivot => "Move Pivot",
                DragMode.MoveBorder => "Edit Border",
                _ => null,
            };
        }

        if (desc != null && _dragBefore != null)
        {
            EditSnapshot before = _dragBefore, after = Capture();
            Undo.RegisterAction(desc, () => Restore(before), () => Restore(after));
            _target.Dirty = true;
        }

        _drag = DragMode.None;
        _borderSide = BorderSide.None;
        _dragChanged = false;
        _dragBefore = null;
    }

    private int HitBody(Float2 content, int texH)
    {
        for (int i = _settings.Slices.Count - 1; i >= 0; i--)
        {
            Float4 dr = DisplayRect(_settings.Slices[i].Rect, texH);
            if (content.X >= dr.X && content.X <= dr.X + dr.Z && content.Y >= dr.Y && content.Y <= dr.Y + dr.W)
                return i;
        }
        return -1;
    }

    private static readonly int[] s_corners = { 0, 2, 4, 6 };

    private int HitCorner(Float2 pointer, SpriteRect rc, int texH)
    {
        Float4 dr = DisplayRect(rc, texH);
        foreach (int i in s_corners)
            if (Dist(ScreenOf(HandleContent(dr, i)), pointer) <= HandleHit)
                return i;
        return -1;
    }

    // Whole-edge hit: near an edge line, within its span. Returns 7=L,3=R,1=T,5=B.
    private int HitEdge(Float2 pointer, SpriteRect rc, int texH)
    {
        Float4 dr = DisplayRect(rc, texH);
        Float2 tl = ScreenOf(HandleContent(dr, 0)), tr = ScreenOf(HandleContent(dr, 2));
        Float2 br = ScreenOf(HandleContent(dr, 4)), bl = ScreenOf(HandleContent(dr, 6));

        if (MathF.Abs(pointer.X - tl.X) <= EdgeHit && Between(pointer.Y, tl.Y, bl.Y)) return 7;
        if (MathF.Abs(pointer.X - tr.X) <= EdgeHit && Between(pointer.Y, tr.Y, br.Y)) return 3;
        if (MathF.Abs(pointer.Y - tl.Y) <= EdgeHit && Between(pointer.X, tl.X, tr.X)) return 1;
        if (MathF.Abs(pointer.Y - bl.Y) <= EdgeHit && Between(pointer.X, bl.X, br.X)) return 5;
        return -1;
    }

    private BorderSide HitBorder(Float2 pointer, SpriteSliceData s, int texH)
    {
        Float4 dr = DisplayRect(s.Rect, texH);
        Float2 tl = ScreenOf(HandleContent(dr, 0)), br = ScreenOf(HandleContent(dr, 4));
        BorderSide handle = BorderSide.None, line = BorderSide.None;
        float handleDistance = HandleHit, lineDistance = EdgeHit;
        for (BorderSide side = BorderSide.Left; side <= BorderSide.Bottom; side++)
        {
            if (s.Border[(int)side] == 0 && MaxInset(s, side) == 0) continue;
            Float2 p = ScreenOf(BorderHandleContent(dr, s.Border, side));
            float distance = Dist(p, pointer);
            if (distance <= handleDistance)
            {
                handle = side;
                handleDistance = distance;
            }

            // In Multiple mode the outer edges resize the sprite. Keep zero borders
            // accessible from the green squares without taking over those edges.
            if (!IsSingle && s.Border[(int)side] <= 0) continue;
            bool horizontal = HorizontalDrag(side);
            if (horizontal ? !Between(pointer.Y, tl.Y, br.Y) : !Between(pointer.X, tl.X, br.X)) continue;
            float gap = MathF.Abs(horizontal ? pointer.X - p.X : pointer.Y - p.Y);
            if (gap <= lineDistance)
            {
                line = side;
                lineDistance = gap;
            }
        }
        if (handle != BorderSide.None) return handle;
        if (!IsSingle && line != BorderSide.None)
        {
            float edgeX = MathF.Min(MathF.Abs(pointer.X - tl.X), MathF.Abs(pointer.X - br.X));
            float edgeY = MathF.Min(MathF.Abs(pointer.Y - tl.Y), MathF.Abs(pointer.Y - br.Y));
            if (MathF.Min(edgeX, edgeY) <= lineDistance || HitCorner(pointer, s.Rect, texH) >= 0)
                return BorderSide.None;
        }
        return line;
    }

    private static bool Between(float v, float a, float b) => v >= MathF.Min(a, b) - EdgeHit && v <= MathF.Max(a, b) + EdgeHit;

    private static float Dist(Float2 a, Float2 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private void ClampPan()
    {
        if (_texture.Res is not Texture2D tex) return;
        float cw = tex.Width * _view.Zoom, ch = tex.Height * _view.Zoom;
        Float2 p = _view.Pan;
        p.X = Math.Clamp(p.X, MathF.Min(0, _cvW - cw), MathF.Max(0, _cvW - cw));
        p.Y = Math.Clamp(p.Y, MathF.Min(0, _cvH - ch), MathF.Max(0, _cvH - ch));
        _view.Pan = p;
    }

    // OS cursor shape for whatever the pointer is over (or the active drag).
    private PaperCursor HoverCursor(Paper paper, out BorderSide hoveredBorder, out bool hoveredPivot)
    {
        hoveredBorder = BorderSide.None;
        hoveredPivot = false;
        if (_texture.Res is not Texture2D tex || !PointerInCanvas(paper)) return PaperCursor.Default;
        int texH = (int)tex.Height;
        Float2 pointer = paper.PointerPos;

        if (_drag != DragMode.None)
            return _drag switch
            {
                DragMode.MovePivot => PaperCursor.Grabbing,
                DragMode.Move => PaperCursor.ResizeAll,
                DragMode.Create => PaperCursor.Crosshair,
                DragMode.MoveBorder => HorizontalDrag(_borderSide) ? PaperCursor.ResizeHorizontal : PaperCursor.ResizeVertical,
                DragMode.ResizeRect => ResizeCursor(_resizeHandle),
                _ => PaperCursor.Default,
            };

        if (_slicingOpen) return PaperCursor.Default;
        if (Valid(_selected))
        {
            SpriteSliceData s = _settings.Slices[_selected];
            hoveredPivot = Dist(ScreenOf(PivotContent(s, texH)), pointer) <= PivotHit;
            if (hoveredPivot) return PaperCursor.Grab;

            hoveredBorder = HitBorder(pointer, s, texH);
            if (hoveredBorder != BorderSide.None)
                return HorizontalDrag(hoveredBorder) ? PaperCursor.ResizeHorizontal : PaperCursor.ResizeVertical;

            if (!IsSingle)
            {
                int corner = HitCorner(pointer, s.Rect, texH);
                if (corner >= 0) return ResizeCursor(corner);
                int edge = HitEdge(pointer, s.Rect, texH);
                if (edge >= 0) return ResizeCursor(edge);
            }
        }

        if (!IsSingle)
        {
            return HitBody(ContentAt(pointer), texH) >= 0 ? PaperCursor.ResizeAll : PaperCursor.Crosshair;
        }
        return PaperCursor.Default;
    }

    private static PaperCursor ResizeCursor(int handle) => handle switch
    {
        0 or 4 => PaperCursor.ResizeNWSE, // TL / BR
        2 or 6 => PaperCursor.ResizeNESW, // TR / BL
        1 or 5 => PaperCursor.ResizeVertical, // T / B edge
        _ => PaperCursor.ResizeHorizontal,   // L / R edge (3, 7)
    };

    // --- Drawing ---------------------------------------------------------------------

    private void DrawContent(Canvas canvas, float ox, float oy, float ow, float oh, BorderSide active)
    {
        DrawCheckerboard(canvas, ox, oy, ow, oh);

        if (_texture.Res is not Texture2D tex)
        {
            canvas.DrawText("Texture not loaded", ox + 12, oy + 12, new Color32(200, 200, 200, 200), 14, EditorTheme.DefaultFont!);
            return;
        }

        int texW = (int)tex.Width, texH = (int)tex.Height;

        // Draw the texture in screen space with a flipped V (textures are stored Y-up), the same brush idiom
        // the scene view uses for its render target. Matches how the slice rects are placed via ScreenOf.
        Float2 imgTL = ScreenOf(Float2.Zero);
        float imgW = texW * _view.Zoom, imgH = texH * _view.Zoom;
        canvas.SetBrushTexture(tex);
        canvas.SetBrushTextureTransform(
            XEngine.Vector.Spatial.Transform2D.CreateTranslation(imgTL.X, imgTL.Y + imgH) *
            XEngine.Vector.Spatial.Transform2D.CreateScale(imgW, -imgH));
        canvas.RectFilled(imgTL.X, imgTL.Y, imgW, imgH, new Color32(255, 255, 255, 255));
        canvas.ClearBrushTexture();

        for (int i = 0; i < _settings.Slices.Count; i++)
        {
            SpriteSliceData slice = _settings.Slices[i];
            Float4 dr = DisplayRect(slice.Rect, texH);
            Float2 tl = ScreenOf(new Float2(dr.X, dr.Y));
            StrokeRectShadowed(canvas, tl.X, tl.Y, dr.Z * _view.Zoom, dr.W * _view.Zoom);
            if (i != _selected)
                DrawBorders(canvas, dr, slice.Border, false, BorderSide.None);
        }

        if (_drag == DragMode.Create)
            DrawCreatePreview(canvas);

        if (Valid(_selected))
            DrawSelectionOverlays(canvas, _settings.Slices[_selected], texH, active);
    }

    private void DrawCreatePreview(Canvas canvas)
    {
        float dx = MathF.Min(_createStart.X, _createEnd.X), dy = MathF.Min(_createStart.Y, _createEnd.Y);
        float dw = MathF.Abs(_createEnd.X - _createStart.X), dh = MathF.Abs(_createEnd.Y - _createStart.Y);
        if (dw < 1 || dh < 1) return;

        Float2 tl = ScreenOf(new Float2(dx, dy));
        float sw = dw * _view.Zoom, sh = dh * _view.Zoom;
        var accent = ToC32(EditorTheme.Purple400);
        canvas.RectFilled(tl.X, tl.Y, sw, sh, new Color32(accent.R, accent.G, accent.B, 48));
        StrokeRectShadowed(canvas, tl.X, tl.Y, sw, sh);
    }

    private void DrawBorders(Canvas canvas, Float4 dr, Float4 border, bool selected, BorderSide active)
    {
        bool enabled = border.X > 0 || border.Y > 0 || border.Z > 0 || border.W > 0;
        if (!enabled && !selected) return;

        var white = new Color32(255, 255, 255, 255);
        var shadow = new Color32(0, 0, 0, 180);
        var green = new Color32(90, 220, 130, 255);
        Float2 tl = ScreenOf(HandleContent(dr, 0)), br = ScreenOf(HandleContent(dr, 4));
        for (BorderSide side = BorderSide.Left; side <= BorderSide.Bottom; side++)
        {
            Float2 p = ScreenOf(BorderHandleContent(dr, border, side));
            bool hot = side == active;
            if (enabled)
            {
                canvas.SetStrokeColor(hot ? new Color32(140, 255, 175, 255) : green);
                canvas.SetStrokeWidth(hot ? 2f : 1f);
                canvas.BeginPath();
                if (HorizontalDrag(side)) { canvas.MoveTo(p.X, tl.Y); canvas.LineTo(p.X, br.Y); }
                else { canvas.MoveTo(tl.X, p.Y); canvas.LineTo(br.X, p.Y); }
                canvas.Stroke();
            }
            // Keep the grips available to drag the first inset from zero.
            if (selected) DrawHandleSquare(canvas, p, hot ? white : green, shadow);
        }
    }

    private void DrawSelectionOverlays(Canvas canvas, SpriteSliceData s, int texH, BorderSide active)
    {
        Float4 dr = DisplayRect(s.Rect, texH);
        DrawBorders(canvas, dr, s.Border, true, active);
        if (!IsSingle)
        {
            var white = new Color32(255, 255, 255, 255);
            var shadow = new Color32(0, 0, 0, 180);
            foreach (int i in s_corners)
                DrawHandleSquare(canvas, ScreenOf(HandleContent(dr, i)), white, shadow);
        }

        Float2 pv = ScreenOf(PivotContent(s, texH));
        if (_drag == DragMode.MovePivot)
        {
            Float2 tl = ScreenOf(HandleContent(dr, 0)), br = ScreenOf(HandleContent(dr, 4));
            canvas.SetStrokeColor(new Color32(110, 195, 255, 190));
            canvas.SetStrokeWidth(1f);
            canvas.BeginPath();
            canvas.MoveTo(tl.X, pv.Y); canvas.LineTo(br.X, pv.Y);
            canvas.MoveTo(pv.X, tl.Y); canvas.LineTo(pv.X, br.Y);
            canvas.Stroke();
        }
        DrawPivotMarker(canvas, pv);
    }

    internal static void DrawPivotMarker(Canvas canvas, Float2 pv)
    {
        // Leave the artwork visible inside the ring for fine alignment.
        canvas.SetStrokeColor(new Color32(0, 0, 0, 210));
        canvas.SetStrokeWidth(4f);
        canvas.BeginPath();
        canvas.Circle(pv.X, pv.Y, PivotRadius);
        canvas.Stroke();
        canvas.SetStrokeColor(new Color32(110, 195, 255, 255));
        canvas.SetStrokeWidth(2f);
        canvas.BeginPath();
        canvas.Circle(pv.X, pv.Y, PivotRadius);
        canvas.Stroke();
        canvas.CircleFilled(pv.X, pv.Y, 1f, new Color32(255, 255, 255, 255));
    }

    private void DrawReadout(Canvas canvas, Float2 pointer, string text)
    {
        var font = EditorTheme.DefaultFont!;
        Float2 size = canvas.MeasureText(text, EditorTheme.FontSize, font);
        float w = size.X + 14, h = size.Y + 8;
        float x = pointer.X + 14, y = pointer.Y - h - 12;
        if (x + w > _cvX + _cvW) x = pointer.X - w - 14;
        if (y < _cvY) y = pointer.Y + 14;
        x = Math.Clamp(x, _cvX, _cvX + MathF.Max(0, _cvW - w));
        y = Math.Clamp(y, _cvY, _cvY + MathF.Max(0, _cvH - h));
        canvas.RoundedRectFilled(x, y, w, h, 4f, new Color32(20, 24, 28, 240));
        canvas.DrawText(text, x + 7, y + 4, new Color32(155, 255, 185, 255), EditorTheme.FontSize, font);
    }

    private static void DrawHandleSquare(Canvas canvas, Float2 p, Color32 fill, Color32 shadow)
    {
        canvas.RectFilled(p.X - HandleDraw * 0.5f + 1, p.Y - HandleDraw * 0.5f + 1, HandleDraw, HandleDraw, shadow);
        canvas.RectFilled(p.X - HandleDraw * 0.5f, p.Y - HandleDraw * 0.5f, HandleDraw, HandleDraw, fill);
    }

    private static void StrokeRectShadowed(Canvas canvas, float x, float y, float w, float h)
    {
        canvas.SetStrokeWidth(1f);
        canvas.SetStrokeColor(new Color32(0, 0, 0, 200));
        canvas.BeginPath(); canvas.Rect(x + 1, y + 1, w, h); canvas.Stroke();
        canvas.SetStrokeColor(new Color32(255, 255, 255, 235));
        canvas.BeginPath(); canvas.Rect(x, y, w, h); canvas.Stroke();
    }

    private static void DrawCheckerboard(Canvas canvas, float x, float y, float w, float h)
    {
        var a = new Color32(46, 47, 52, 255);
        var b = new Color32(38, 39, 44, 255);
        canvas.RectFilled(x, y, w, h, b);
        const float tile = 10f;
        int cols = (int)(w / tile) + 1, rows = (int)(h / tile) + 1;
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                if (((row + col) & 1) != 0) continue;
                float tx = x + col * tile, ty = y + row * tile;
                float tw = MathF.Min(tile, x + w - tx), th = MathF.Min(tile, y + h - ty);
                if (tw > 0 && th > 0) canvas.RectFilled(tx, ty, tw, th, a);
            }
    }

    private static Color32 ToC32(System.Drawing.Color c) => new(c.R, c.G, c.B, c.A);

    // --- Sidebar ---------------------------------------------------------------------

    private void DrawSidebar(Paper paper, float windowHeight, float windowWidth)
    {
        float sideWidth = Math.Clamp(windowWidth * 0.34f, 240f, 300f);
        float sideHeight = Math.Max(1, windowHeight - ToolbarHeight - 1);
        Origami.ScrollView(paper, "se_side", sideWidth, sideHeight).Padding(8).ColSpacing(6).Body(() =>
        {
            DrawApplyError(paper);
            DrawAssetSettings(paper);
            if (Valid(_selected))
                DrawRectSettings(paper, _settings.Slices[_selected]);
        });
    }

    private void DrawApplyError(Paper paper)
    {
        if (_target.Dirty && _applyError != null)
            paper.Box("se_apply_error").Height(UnitValue.Auto)
                .Text(_applyError, EditorTheme.DefaultFont!).TextColor(EditorTheme.Red400)
                .FontSize(EditorTheme.FontSizeSmall).Wrap(XEngine.Scribe.TextWrapMode.Wrap);
    }

    private void DrawAssetSettings(Paper paper)
    {
        Origami.Header(paper, "se_h_asset", "Asset Settings").Show();

        EditorGUI.Row(paper, "se_ppu", "Pixels Per Unit", () =>
            Origami.NumericField<float>(paper, "se_ppu_v", _settings.PixelsPerUnit,
                v => Mutate("Edit Pixels Per Unit", () => _settings.PixelsPerUnit = MathF.Max(0.0001f, v), true)).Min(0.0001f).Show());

        EditorGUI.Row(paper, "se_tight", "Tight Mesh", () =>
            Origami.Checkbox(paper, "se_tight_v", _settings.GenerateTightMesh,
                v => Mutate("Toggle Tight Mesh", () => _settings.GenerateTightMesh = v)).Show());

        if (_settings.GenerateTightMesh)
        {
            EditorGUI.Row(paper, "se_detail", "Detail", () =>
                Origami.NumericField<float>(paper, "se_detail_v", _settings.TightMeshDetail,
                    v => Mutate("Edit Tight Mesh Detail", () => _settings.TightMeshDetail = MathF.Max(0.1f, v), true)).Min(0.1f).Show());

            EditorGUI.Row(paper, "se_alpha", "Alpha Threshold", () =>
                Origami.NumericField<int>(paper, "se_alpha_v", _settings.TightMeshAlphaThreshold,
                    v => Mutate("Edit Alpha Threshold", () => _settings.TightMeshAlphaThreshold = (byte)Math.Clamp(v, 0, 255), true)).Min(0).Show());
        }
    }

    private void DrawRectSettings(Paper paper, SpriteSliceData s)
    {
        // Reserve space for two numeric fields even in a narrow dock.
        void SpriteRow(string id, string label, Action draw)
            => EditorGUI.Row(paper, id, label, draw, labelWidth: 80f);

        paper.Box("se_sp1").Height(6);
        Origami.Header(paper, "se_h_rect", IsSingle ? "Sprite" : "Rect Settings").Line().Show();

        SpriteRow("se_name", "Name", () =>
            Origami.TextField(paper, "se_name_v", s.Name, v => Mutate("Edit Name", () => s.Name = v, true)).Show());

        if (!IsSingle)
        {
            using (paper.Row("se_rect_ops").Height(26).RowBetween(4).Enter())
            {
                Origami.Button(paper, "se_duplicate", "Duplicate", _duplicateAction ??= DuplicateSelected).Width(94).Show();
                Origami.Button(paper, "se_delete", "Delete", _deleteAction ??= DeleteSelected).Width(74).Show();
            }
            SpriteRow("se_pos", "Position", () =>
                Origami.Int2Field(paper, "se_pos_v", new Int2(s.Rect.X, s.Rect.Y), v =>
                    Mutate("Edit Position", () => { SpriteRect r = s.Rect; r.X = v.X; r.Y = v.Y; s.Rect = r; }, true)).Show());

            SpriteRow("se_size", "Size", () =>
                Origami.Int2Field(paper, "se_size_v", new Int2(s.Rect.Width, s.Rect.Height), v =>
                    Mutate("Edit Size", () => { SpriteRect r = s.Rect; r.Width = Math.Max(1, v.X); r.Height = Math.Max(1, v.Y); s.Rect = r; }, true)).Show());
        }

        SpriteRow("se_border", "Border (px)", () =>
        {
            using (paper.Column("se_border_fields").Height(UnitValue.Auto).ColBetween(2).Enter())
            {
                using (paper.Row("se_border_lt").Height(UnitValue.Auto).RowBetween(4).Enter())
                {
                    DrawBorderField(paper, s, BorderSide.Left, "L");
                    DrawBorderField(paper, s, BorderSide.Top, "T");
                }
                using (paper.Row("se_border_rb").Height(UnitValue.Auto).RowBetween(4).Enter())
                {
                    DrawBorderField(paper, s, BorderSide.Right, "R");
                    DrawBorderField(paper, s, BorderSide.Bottom, "B");
                }
            }
        });

        SpriteRow("se_align", "Pivot", () =>
            Origami.EnumDropdown(paper, "se_align_v", s.Alignment, alignment =>
            {
                if (alignment == s.Alignment) return;
                Mutate("Edit Pivot", () =>
                {
                    if (alignment == SpriteAlignment.Custom) s.CustomPivot = s.PivotIn(s.PivotUnit);
                    s.Alignment = alignment;
                });
            }).ItemHeight(18f).Show());

        SpriteRow("se_punit", "Pivot Unit", () =>
            Origami.EnumDropdown(paper, "se_punit_v", s.PivotUnit, unit =>
            {
                if (unit == s.PivotUnit) return;
                Mutate("Edit Pivot Unit", () =>
                {
                    s.CustomPivot = s.PivotIn(unit);
                    s.PivotUnit = unit;
                });
            }).Show());

        SpriteRow("se_pivot", "Custom Pivot", () =>
        {
            using (paper.Row("se_pivot_v").Height(UnitValue.Auto).RowBetween(4).Enter())
            {
                DrawPivotField(paper, s, 0, "X");
                DrawPivotField(paper, s, 1, "Y");
            }
        });
    }

    private void DrawPivotField(Paper paper, SpriteSliceData s, int axis, string label)
    {
        Origami.NumericField(paper, $"se_pivot_{label}", s.PivotIn(s.PivotUnit)[axis], value =>
        {
            Float2 p = s.PivotIn(s.PivotUnit);
            if (!float.IsFinite(value) || p[axis] == value) return;
            p[axis] = value;
            Mutate($"Edit Pivot {label}", () =>
            {
                s.CustomPivot = p;
                s.Alignment = SpriteAlignment.Custom;
            }, true);
        }).DraggableLabel(label, EditorTheme.Ink300, compact: true)
            .Format(s.PivotUnit == PivotUnitMode.Pixels ? "0.###" : "0.######").SelectAllOnFocus().Show();
    }

    private void DrawBorderField(Paper paper, SpriteSliceData s, BorderSide side, string label)
    {
        int index = (int)side;
        Origami.NumericField(paper, $"se_border_{label}", s.Border[index], value =>
        {
            if (!float.IsFinite(value)) return;
            float inset = Math.Clamp(value, 0, MaxInset(s, side));
            if (inset != s.Border[index])
                Mutate($"Edit {side} Border", () => s.Border[index] = inset, true);
        }).DraggableLabel(label, EditorTheme.Ink300, compact: true)
            .Format("0.##").SelectAllOnFocus().Show();
    }

    // --- Pan/zoom view -------------------------------------------------------------

    /// <summary>Pan/zoom state for the texture canvas: converts between content space (texture pixels,
    /// top-left origin) and canvas-local pixels, and applies the matching transform to the Quill canvas.</summary>
    private sealed class Canvas2DView
    {
        public const float MinZoom = 0.05f;
        public const float MaxZoom = 40f;
        public const float ZoomStep = 1.10f;

        private Float2 _pan;
        private float _zoom = 1f;

        public Float2 Pan
        {
            get => _pan;
            set => _pan = value;
        }

        public float Zoom
        {
            get => _zoom;
            set => _zoom = Math.Clamp(value, MinZoom, MaxZoom);
        }

        public Float2 ContentToCanvas(Float2 content) => content * _zoom + _pan;
        public Float2 CanvasToContent(Float2 canvas) => (canvas - _pan) / _zoom;

        public void ApplyTransform(Canvas canvas)
        {
            canvas.TransformBy(XEngine.Vector.Spatial.Transform2D.CreateTranslation(_pan.X, _pan.Y));
            canvas.TransformBy(XEngine.Vector.Spatial.Transform2D.CreateScale(_zoom, _zoom));
        }

        public void PanBy(Float2 deltaCanvasPixels) => _pan += deltaCanvasPixels;

        public void ZoomBy(float factor, Float2 anchorCanvas)
        {
            Float2 contentAnchor = CanvasToContent(anchorCanvas);
            Zoom = _zoom * factor;
            _pan = anchorCanvas - contentAnchor * _zoom;
        }

        public void Reset() { _pan = Float2.Zero; _zoom = 1f; }

        public void Frame(float contentWidth, float contentHeight, Float2 viewportSize, float paddingPixels = 24f)
        {
            if (contentWidth <= 0 || contentHeight <= 0) { Reset(); return; }

            float availW = MathF.Max(1f, viewportSize.X - paddingPixels * 2);
            float availH = MathF.Max(1f, viewportSize.Y - paddingPixels * 2);
            Zoom = MathF.Min(availW / contentWidth, availH / contentHeight);

            Float2 contentCenter = new(contentWidth * 0.5f, contentHeight * 0.5f);
            _pan = viewportSize * 0.5f - contentCenter * _zoom;
        }
    }
}
