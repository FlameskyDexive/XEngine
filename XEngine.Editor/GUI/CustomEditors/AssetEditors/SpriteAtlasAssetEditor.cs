using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(SpriteAtlas))]
public sealed class SpriteAtlasAssetEditor : AssetImporterEditor
{
    private Guid _guid;
    private long _revision, _modified;
    private int _padding, _extrude, _maxSize;
    private bool _dirty, _trim, _include;
    private readonly List<Guid> _items = [];
    private readonly List<Guid> _users = [];
    private Guid _picked;
    private string _hint = "";
    private SpriteAtlasPage? _previewPage;
    private string _pageSummary = "";
    private string[] _previewSlots = [];
    private int _previewSlot;

    private void RefreshPreview(SpriteAtlasPage page)
    {
        if (ReferenceEquals(page, _previewPage)) return;
        _previewPage = page;
        _previewSlot = 0;
        _previewSlots = new string[page.SecondaryPages.Count + 1];
        _previewSlots[0] = "_MainTex";
        page.SecondaryPages.Keys.CopyTo(_previewSlots, 1);
        _picked = default;
        _users.Clear();
        long area = (long)page.Width * page.Height;
        if (area <= 0) { _pageSummary = ""; return; }
        long used = 0;
        var slots = new HashSet<(int X, int Y)>();
        foreach (var region in page.Regions)
            if (slots.Add((region.Rect.X, region.Rect.Y))) used += (long)region.Rect.Width * region.Rect.Height;
        _pageSummary = $"{page.Width} × {page.Height}   ·   {page.Regions.Length} sprites / {slots.Count} regions   ·   {100d * used / area:F1}%   ·   {page.SecondaryPages.Count} maps   ·   {area * (page.SecondaryPages.Count + 1) / 256d:N1} KiB";
        if (slots.Count != page.Regions.Length)
            _pageSummary += Ui("   ·   重复点击共享区域切换精灵", "   ·   Click again to cycle shared sprites");
    }

    private static string Ui(string zh, string en) =>
        EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true, HasImporterSettings: false, SupportsSubAssets: true, SupportsMultiEdit: false,
        SupportsPreview: true, PreviewKind: AssetPreviewKind.Texture2D, ThumbnailKind: AssetPreviewKind.Sprite);

    internal static bool CanPack(Guid id)
    {
        if (id == Guid.Empty || EditorAssetBackend.Instance is not { } db) return false;
        if (db.GetEntry(id) is { } entry) return entry.IsFolder || entry.ImporterType == nameof(TextureImporter);
        if (db.TryGetParentGuid(id, out Guid parent) && db.GetEntry(parent)?.ImporterType == nameof(TextureImporter))
            foreach (var sub in db.GetSubAssets(parent))
                if (sub.Guid == id && sub.Type == typeof(Sprite)) return true;
        return false;
    }

    private void Load(AssetEntry entry, SpriteAtlas atlas)
    {
        _guid = entry.Guid;
        _revision = entry.ImportRevision;
        _modified = entry.LastModifiedTicks;
        _padding = atlas.Padding;
        _extrude = atlas.Extrude;
        _maxSize = atlas.MaxSize;
        _include = atlas.IncludeInBuild;
        _trim = atlas.Trim;
        _items.Clear();
        _items.AddRange(atlas.Packables);
        _picked = Guid.Empty;
        _users.Clear();
        _hint = "";
        _dirty = false;
    }

    private void Add(Guid id)
    {
        if (!CanPack(id)) { _hint = Ui("请选择普通纹理、Sprite 或文件夹。", "Choose a Sprite, source texture or folder."); return; }
        if (_items.Contains(id)) return;
        _items.Add(id);
        _dirty = true;
    }

    private void Save(AssetEntry entry)
    {
        if (entry.Guid != _guid || entry.LastModifiedTicks != _modified)
        {
            _hint = Ui("图集已在外部修改，请先重新载入。", "Atlas changed on disk. Reload first.");
            return;
        }
        using var draft = new SpriteAtlas
        {
            Padding = _padding, Extrude = _extrude, MaxSize = _maxSize, Trim = _trim,
            IncludeInBuild = _include, Packables = _items.ToArray()
        };
        if (!AnimationAssetEditorUtil.Save(draft, entry))
        {
            _hint = Ui("保存失败，详见控制台。", "Save failed. Check the console.");
            return;
        }
        _guid = default;
        EditorAssetBackend.Instance?.RefreshSpriteAtlases(true);
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (asset is not SpriteAtlas atlas || EditorAssetBackend.Instance is not { } db)
        {
            Origami.Label(paper, id + "_missing", Ui("图集加载失败", "Cannot load atlas")).Show();
            return;
        }
        if (entry.Guid != _guid || !_dirty && _revision != entry.ImportRevision) Load(entry, atlas);
        id += entry.Guid.ToString("N");
        Origami.Header(paper, id + "_src", Ui("打包对象", "Objects for Packing")).Show();
        using (paper.Box(id + "_drop").Height(36).BackgroundColor(EditorTheme.Toolbar).Rounded(4).Enter())
        {
            Origami.Label(paper, id + "_target", Ui("拖入 Sprite、纹理或文件夹", "Drop sprites, textures or folders")).Show();
            if (paper.IsParentHovered && DragDrop.Payload is AssetDragPayload drag)
            {
                if (DragDrop.IsDragging) DragDrop.SetVisualMode(paper, DragVisualMode.Link);
                if (DragDrop.IsDropFrameFor(paper))
                {
                    DragDrop.EndDrag();
                    _hint = "";
                    foreach (var source in drag.AssetGuids) Add(source);
                }
            }
        }
        for (int i = 0; i < _items.Count; ++i)
        {
            Guid source = _items[i];
            string path = db.GuidToPathIncludingSubAssets(source) ?? $"? {source}";
            EditorGUI.Row(paper, $"{id}_item{i}", path, () =>
            {
                using (paper.Row($"{id}_commands{i}").Height(24).RowBetween(4).Enter())
                {
                    Origami.Button(paper, $"{id}_find{i}", Ui("定位", "Locate"), () => Selection.Ping(source)).Width(66).Show();
                    Origami.Button(paper, $"{id}_del{i}", "−", () => { _items.Remove(source); _dirty = true; }).Width(26).Show();
                }
            });
        }
        using (paper.Row(id + "_add").Height(25).RowBetween(4).Enter())
        {
            Browse(typeof(Sprite), "+ Sprite");
            Browse(typeof(Texture2D), Ui("+ 纹理", "+ Texture"));
        }
        void Browse(Type type, string label) => Origami.Button(paper, id + label, label, () =>
            SelectorModal.Open(label, type, SelectorTabs.Assets, selected =>
            {
                if (_guid == entry.Guid && selected is EngineObject item) Add(item.AssetID);
            })).Width(90).Show();

        Origami.Header(paper, id + "_pack", Ui("打包设置", "Packing Settings")).Show();
        EditorGUI.Row(paper, id + "_build", Ui("自动绑定并随包发布", "Include in Build"), () =>
            Origami.Checkbox(paper, id + "_b", _include, v => { _include = v; _dirty = true; }).Show());
        EditorGUI.Row(paper, id + "_padding", Ui("间距", "Padding"), () =>
            Origami.NumericField(paper, id + "_p", _padding, v => { _padding = Math.Max(0, (int)v); _dirty = true; }).Show());
        EditorGUI.Row(paper, id + "_extrude", Ui("边缘扩展", "Extrude"), () =>
            Origami.NumericField(paper, id + "_e", _extrude, v => { _extrude = Math.Max(0, (int)v); _dirty = true; }).Show());
        EditorGUI.Row(paper, id + "_max", Ui("最大尺寸", "Max Size"), () =>
            Origami.NumericField(paper, id + "_m", _maxSize, v => { _maxSize = Math.Clamp((int)v, 1, SpriteAtlasPacker.MaxPageSize); _dirty = true; }).Show());
        EditorGUI.Row(paper, id + "_trim", Ui("裁剪透明边缘", "Trim"), () =>
            Origami.Checkbox(paper, id + "_t", _trim, v => { _trim = v; _dirty = true; }).Show());
        using (paper.Row(id + "_actions").Height(28).RowBetween(4).Enter())
        {
            Origami.Button(paper, id + "_save", _dirty ? Ui("应用并预览", "Apply & Preview") : Ui("重新打包", "Repack"),
                () => Save(entry)).Primary().Width(126).Show();
            if (_dirty) Origami.Button(paper, id + "_revert", Ui("还原", "Revert"),
                () => Load(entry, atlas)).Width(75).Show();
        }
        if (_hint.Length > 0) Origami.Label(paper, id + "_hint", _hint).Show();
        var message = db.GetSpriteAtlasError(entry.Guid) ?? atlas.ImportMessage;
        if (message.Length > 0) Origami.Label(paper, id + "_warnings", message).Ellipsis().Tooltip(message).Show();

        var page = atlas.Page;
        RefreshPreview(page);
        if (page.Regions.Length == 0) return;
        Origami.Header(paper, id + "_output", Ui("打包结果", "Packed Page")).Show();
        Origami.Label(paper, id + "_info", _pageSummary).Ellipsis().Tooltip(_pageSummary).Show();
        if (_previewSlots.Length > 1)
            Origami.Dropdown(paper, id + "_map", _previewSlot, v => _previewSlot = v, _previewSlots)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList).Show();
        if (_picked == Guid.Empty)
            Origami.Label(paper, id + "_pick", Ui("点击预览中的精灵查看引用", "Click a region to inspect references")).Show();
        else
        {
            var path = db.GuidToPathIncludingSubAssets(_picked) ?? "";
            Origami.Label(paper, id + "_from", path).Ellipsis().Tooltip(path).Show();
            foreach (var region in page.Regions)
                if (region.SpriteId == _picked)
                {
                    Origami.Label(paper, id + "_details", $"{region.SourceRect.Width} × {region.SourceRect.Height} → {region.Rect.Width} × {region.Rect.Height}   Pivot ({region.SourcePivot.X:F2}, {region.SourcePivot.Y:F2})").Show();
                    break;
                }
            Origami.Label(paper, id + "_count", Ui($"已保存的直接引用 · {_users.Count}", $"Saved direct references · {_users.Count}")).Show();
            for (int i = 0; i < _users.Count; i++)
            {
                Guid user = _users[i];
                Origami.Button(paper, $"{id}_user{i}", db.GuidToPathIncludingSubAssets(user) ?? user.ToString(), () => Selection.Ping(user)).FullWidth().Show();
            }
        }
    }

    public override bool HasPreview(EngineObject? asset) => asset is SpriteAtlas { Page.Regions.Length: > 0 };

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not SpriteAtlas atlas || width <= 0 || height <= 0) return;
        var page = atlas.Page;
        RefreshPreview(page);
        Guid selected = page.Texture;
        if (_previewSlot > 0 && _previewSlot < _previewSlots.Length &&
            page.SecondaryPages.TryGetValue(_previewSlots[_previewSlot], out Guid map)) selected = map;
        if (page.Width <= 0 || page.Height <= 0 || AssetDatabase.Get(selected) is not Texture2D texture) return;
        float scale = Math.Min(width / page.Width, height / page.Height);
        float w = page.Width * scale, h = page.Height * scale;
        float left = (width - w) * .5f, top = (height - h) * .5f;
        paper.Box(id + "_preview").Size(width, height).Clip().BackgroundColor(EditorTheme.Neutral600).StopEventPropagation()
            .OnClick(this, (self, e) =>
            {
                if (self._guid != atlas.AssetID || EditorAssetBackend.Instance is not { } db) return;
                float px = (e.RelativePosition.X - left) / scale, py = (top + h - e.RelativePosition.Y) / scale;
                int hit = -1;
                bool next = false;
                for (int i = 0; i < page.Regions.Length; i++)
                {
                    var region = page.Regions[i];
                    var r = region.Rect;
                    if (px < r.X || px >= r.MaxX || py < r.Y || py >= r.MaxY) continue;
                    if (next) { hit = i; break; }
                    if (hit < 0) hit = i;
                    next = self._picked == region.SpriteId;
                }
                self._picked = default;
                self._users.Clear();
                if (hit < 0) return;
                var picked = page.Regions[hit];
                self._picked = picked.SpriteId;
                Selection.Ping(picked.SourceTexture);
                self._users.AddRange(db.Dependencies.GetDependents(picked.SpriteId));
            })
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, bounds) =>
            {
                if (texture.IsDisposed) return;
                float x = bounds.Min.X + left, y = bounds.Min.Y + top;
                canvas.SetBrushTexture(texture);
                canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(x, y + h) * Transform2D.CreateScale(w, -h));
                canvas.RectFilled(x, y, w, h, new Color32(255, 255, 255, 255));
                canvas.ClearBrushTexture();
                SpriteRect highlight = default;
                foreach (var region in page.Regions)
                {
                    var r = region.Rect;
                    if (r.Width * scale < 3 || r.Height * scale < 3) continue;
                    if (_picked == region.SpriteId) highlight = r;
                    canvas.RectBorder(x + r.X * scale, y + h - r.MaxY * scale, r.Width * scale, r.Height * scale, 1,
                        new Color32(115, 197, 255, 166));
                }
                if (highlight.Width > 0)
                    canvas.RectBorder(x + highlight.X * scale, y + h - highlight.MaxY * scale,
                        highlight.Width * scale, highlight.Height * scale, 1, new Color32(255, 206, 72, 255));
            }));
    }
}
