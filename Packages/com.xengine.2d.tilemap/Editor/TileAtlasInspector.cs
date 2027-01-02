// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Inspector;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;
using XEngine.Vector.Spatial;

namespace XEngine.Tilemaps.Editor;

[CustomAssetEditor(typeof(TileSet))]
public sealed class TileSetInspector : ScriptableObjectAssetEditor
{
    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (asset is TileSet set) TerrainPainter.DrawSheet(paper, id, set);
        base.OnGUI(paper, id, entry, asset);
    }
}

public sealed partial class TerrainPainter
{
    // A sheet transaction never copies the cell buffer. Shared sets are saved once for every layer.
    private readonly record struct Sheet(AssetRef<Texture2D> Atlas, int Columns, int Rows, TileAtlasLayout? Layout)
    {
        internal static Sheet Get(EngineObject owner) => owner is TileSet set
            ? new(set.Atlas, set.Columns, set.Rows, set.AtlasLayout)
            : new(((Tilemap)owner).Atlas, ((Tilemap)owner).Columns, ((Tilemap)owner).Rows, ((Tilemap)owner).AtlasLayout);

        internal void Apply(EngineObject? owner)
        {
            if (owner is TileSet set && CanEdit(set))
            {
                (set.Atlas, set.Columns, set.Rows, set.AtlasLayout) = (Atlas, Columns, Rows, Layout);
                SaveShared(set);
            }
            else if (owner is Tilemap { IsDisposed: false } map)
            {
                (map.Atlas, map.Columns, map.Rows, map.AtlasLayout) = (Atlas, Columns, Rows, Layout);
                map.Refresh();
                EditorSceneManager.MarkDirty();
            }
        }

        internal void Restore(AssetRef<TileSet> shared)
        {
            shared.EnsureLoaded();
            Apply(shared.Res);
        }
    }

    private sealed class Review(Sheet before, Sheet after, TileAtlasRemap remap)
    {
        internal readonly Sheet Before = before, After = after;
        internal readonly TileAtlasRemap Remap = remap;
        internal int Id = Math.Max(0, remap.Missing);
        internal int Pending = remap.UnresolvedCount;
        internal void KeepRemaining()
        {
            for (int i = 0; i < Remap.Targets.Length; i++)
            {
                int old = Before.Layout?.Resolve(i) ?? i;
                if (Remap.Targets[i] != -1 || (uint)old >= Remap.Count) continue;
                Remap.Targets[i] = old;
                Pending--;
            }
            if (Pending > 0) Id = Remap.Missing;
        }
        internal bool Reset;
        internal Float2 Size;

        internal void Assign(int slot)
        {
            if (Remap.Targets[Id] == -1) Pending--;
            Remap.Targets[Id] = slot;
            if (Pending == 0) return;
            int next = Array.IndexOf(Remap.Targets, -1, Id + 1);
            Id = next < 0 ? Remap.Missing : next;
        }
    }

    private static readonly ConditionalWeakTable<EngineObject, Review> Reviews = new();

    private sealed class ImportCheck
    {
        internal Sheet Sheet;
        internal long Timestamp = -1;
        internal string? Meta;
        internal bool Unavailable;
    }

    private static readonly ConditionalWeakTable<EngineObject, ImportCheck> Checked = new();

    // Run once when opening a saved sheet and once per actual source/import-settings edit.
    // A cancelled review stays dismissed until the next source edit or explicit review.
    internal static bool CheckReimport(EngineObject owner)
    {
        if (Application.IsPlaying || owner.IsDisposed) return false;
        var sheet = Sheet.Get(owner);
        if (sheet.Atlas.IsExplicitNull || sheet.Layout is not { Fingerprints.Length: > 0 } layout ||
            EditorAssetBackend.Instance?.GetEntry(sheet.Atlas.AssetID) is not { } entry) return false;
        var state = Checked.GetValue(owner, static _ => new());
        if (state.Sheet == sheet && state.Timestamp == entry.LastModifiedTicks && state.Meta == entry.MetaFingerprint)
            return false;
        state.Sheet = sheet;
        state.Timestamp = entry.LastModifiedTicks;
        state.Meta = entry.MetaFingerprint;
        byte[] now = TileAtlasRemap.Read(sheet.Atlas, sheet.Columns, sheet.Rows);
        state.Unavailable = now.Length == 0;
        if (now.AsSpan().SequenceEqual(layout.Fingerprints)) return false;
        Propose(owner, sheet.Atlas, sheet.Columns, sheet.Rows, fingerprints: now);
        return Reviews.TryGetValue(owner, out _);
    }

    private static void Commit(EngineObject owner, Sheet before, Sheet after, bool created = false)
    {
        if (Application.IsPlaying || owner.IsDisposed || Sheet.Get(owner) != before) return;
        string label = Ui("更新图集引用", "Update atlas references");
        if (owner is TileSet set)
        {
            if (!CanEdit(set)) return;
            var shared = (AssetRef<TileSet>)set;
            Undo.RegisterAction(label, () => before.Restore(shared), () => after.Restore(shared));
        }
        else if (!created)
        {
            Guid id = ((Tilemap)owner).Identifier;
            Undo.RegisterAction(label, () => before.Apply(Undo.FindComponent(id) as Tilemap),
                () => after.Apply(Undo.FindComponent(id) as Tilemap));
        }
        Reviews.Remove(owner);
        after.Apply(owner);
    }

    internal static void ApplyMapping(EngineObject owner, AssetRef<Texture2D> atlas, int cols, int rows, TileAtlasRemap remap)
        => Commit(owner, Sheet.Get(owner), new Sheet(atlas, cols, rows, remap.Finish()));

    private static void Propose(EngineObject owner, AssetRef<Texture2D> atlas, int cols, int rows,
        bool created = false, byte[]? fingerprints = null)
    {
        if (owner.IsDisposed || Application.IsPlaying || owner is TileSet set && !CanEdit(set)) return;
        if (cols < 1 || rows < 1 || (long)cols * rows > 1048576) return;
        var before = Sheet.Get(owner);
        var next = fingerprints ?? TileAtlasRemap.Read(atlas, cols, rows);
        var after = new Sheet(atlas, cols, rows, next.Length == 0 ? null : new TileAtlasLayout { Fingerprints = next });
        if (created || owner is Tilemap { CellCount: 0 } && before.Atlas.IsExplicitNull ||
            before.Atlas.IsExplicitNull && atlas.IsExplicitNull)
        {
            Commit(owner, before, after, created);
            return;
        }
        int oldCount = before.Atlas.IsExplicitNull ? 144 : (int)Math.Clamp((long)before.Columns * before.Rows, 1, 1048576);
        byte[] previous = before.Layout?.Fingerprints ?? [];
        if (previous.Length == 0 && before.Atlas != atlas)
            previous = TileAtlasRemap.Read(before.Atlas, before.Columns, before.Rows);
        var remap = new TileAtlasRemap(oldCount, before.Layout, previous, cols * rows, next);
        Reviews.Remove(owner);
        Reviews.Add(owner, new Review(before, after, remap));
    }

    internal static void DrawSheet(Paper paper, string id, EngineObject owner)
    {
        if (DrawReview(paper, id, owner)) return;
        var sheet = Sheet.Get(owner);
        PropertyGridUtils.DrawField(paper, id + "_atlas", "Atlas", typeof(AssetRef<Texture2D>), sheet.Atlas, value =>
        {
            if (value is not AssetRef<Texture2D> texture || texture == sheet.Atlas) return;
            var (cols, rows) = texture.IsExplicitNull ? (8, 18) : TilemapInspector.MatchGrid(texture);
            Propose(owner, texture, cols, rows);
        });
        if (sheet.Atlas.IsExplicitNull) return;
        Dimensions(paper, id, owner, sheet);
        bool baseline = sheet.Layout is not { Fingerprints.Length: > 0 };
        Origami.Button(paper, id + "_match", baseline ? Ui("记录当前图块位置", "Record current layout")
            : Ui("检查重导入的图块", "Review reimported tiles"), () =>
        {
            if (baseline)
            {
                var hashes = TileAtlasRemap.Read(sheet.Atlas, sheet.Columns, sheet.Rows);
                Checked.GetValue(owner, static _ => new()).Unavailable = hashes.Length == 0;
                if (hashes.Length > 0)
                    Commit(owner, sheet, sheet with { Layout = new TileAtlasLayout
                        { Slots = sheet.Layout?.Slots ?? [], Fingerprints = hashes } });
            }
            else Propose(owner, sheet.Atlas, sheet.Columns, sheet.Rows);
        }).Disabled(Application.IsPlaying).Show();
        if (Checked.TryGetValue(owner, out var check) && check.Unavailable)
            Origami.Label(paper, id + "_unsupported", Ui("无法匹配，请检查切片尺寸和 RGBA8 导入设置",
                "Check slice dimensions and RGBA8 import settings")).Show();
    }

    private static void Dimensions(Paper paper, string id, EngineObject owner, Sheet sheet)
    {
        PropertyGridUtils.DrawField(paper, id + "_cols", "Columns", typeof(int), sheet.Columns, value =>
        {
            if (value is int columns && columns != sheet.Columns) Propose(owner, sheet.Atlas, columns, sheet.Rows);
        });
        PropertyGridUtils.DrawField(paper, id + "_rows", "Rows", typeof(int), sheet.Rows, value =>
        {
            if (value is int rows && rows != sheet.Rows) Propose(owner, sheet.Atlas, sheet.Columns, rows);
        });
    }

    private static bool DrawReview(Paper paper, string id, EngineObject owner)
    {
        if (!Reviews.TryGetValue(owner, out var review) &&
            (!CheckReimport(owner) || !Reviews.TryGetValue(owner, out review))) return false;
        if (review.Before != Sheet.Get(owner)) { Reviews.Remove(owner); return false; }
        var sheet = review.After;
        int count = review.Remap.Targets.Length;
        string scope = owner is TileSet ? Ui("共享 TileSet 的全部图层", "All TileSet layers") :
            Ui($"{((Tilemap)owner).CellCount} 格", $"{((Tilemap)owner).CellCount} cells");
        Origami.Label(paper, id + "_affected", scope + Ui($" · 待确认 {review.Pending}/{count}", $" · Unresolved {review.Pending}/{count}")).Show();
        if (!sheet.Atlas.IsExplicitNull) Dimensions(paper, id, owner, sheet);
        if (!review.Reset && !sheet.Atlas.IsExplicitNull)
        {
            PropertyGridUtils.DrawField(paper, id + "_id", Ui("原图块 ID", "Original tile ID"), typeof(int), review.Id,
                value => { if (value is int tile) review.Id = Math.Clamp(tile, 0, count - 1); });
            int target = review.Remap.Targets[review.Id];
            PropertyGridUtils.DrawField(paper, id + "_to", Ui("新位置", "New slot"), typeof(int), target,
                value => { if (value is int slot && (uint)slot < (uint)review.Remap.Count) review.Assign(slot); });
            if (review.Before.Atlas != sheet.Atlas && !review.Before.Atlas.IsExplicitNull)
            {
                int old = review.Before.Layout?.Resolve(review.Id) ?? review.Id;
                using var row = paper.Row(id + "_compare").Height(46).ColBetween(8).Enter();
                paper.Box(id + "_original").Size(42, 42).OnPostLayout((handle, _) =>
                    paper.Draw(ref handle, (canvas, rect) => Thumbnail(canvas, rect, review.Before, old)));
                Origami.Label(paper, id + "_arrow", "→").Show();
                paper.Box(id + "_replacement").Size(42, 42).OnPostLayout((handle, _) =>
                    paper.Draw(ref handle, (canvas, rect) => Thumbnail(canvas, rect, sheet, target)));
            }
            if (sheet.Layout is null)
                Origami.Label(paper, id + "_manual", Ui("无法自动匹配，请检查切片或手动指定", "Check slice sizes or assign manually")).Show();
            Origami.Label(paper, id + "_help", Ui("点击新图集选择位置，自动跳到下一处", "Pick a new tile to advance")).Show();
            paper.Box(id + "_sheet").Height(160).Clip().OnClick(e =>
            {
                int x = (int)(e.RelativePosition.X * sheet.Columns / Math.Max(1, review.Size.X));
                int y = (int)(e.RelativePosition.Y * sheet.Rows / Math.Max(1, review.Size.Y));
                if ((uint)x < sheet.Columns && (uint)y < sheet.Rows) review.Assign(y * sheet.Columns + x);
            }).OnPostLayout((handle, rect) =>
            {
                review.Size = rect.Size;
                paper.Draw(ref handle, (canvas, r) => DrawSource(canvas, r, sheet, target));
            });
            Origami.Button(paper, id + "_empty", Ui("此 ID 留空", "Leave this ID empty"), () => review.Assign(-2)).Show();
            if (review.Pending > 0)
                Origami.Button(paper, id + "_keep", Ui("未匹配的图块沿用原位置", "Keep unmatched tiles in place"), review.KeepRemaining).Show();
            Origami.Button(paper, id + "_reset", Ui("改为全部按位置替换…", "Replace all by position..."), () => review.Reset = true).Show();
        }
        else
        {
            Origami.Label(paper, id + "_warn", Ui("按新顺序显示，已绘制的图块可能改变", "Existing artwork may change")).Show();
            review.Reset = true;
        }
        Origami.Button(paper, id + "_apply", review.Reset ? Ui("确认按位置替换", "Confirm replacement")
            : Ui("应用图块映射", "Apply tile mapping"), () =>
        {
            if (Sheet.Get(owner) != review.Before) return;
            if (review.Reset) Commit(owner, review.Before, sheet);
            else ApplyMapping(owner, sheet.Atlas, sheet.Columns, sheet.Rows, review.Remap);
        })
            .Disabled(Application.IsPlaying || !review.Reset && review.Pending != 0).Show();
        Origami.Button(paper, id + "_cancel", Ui("取消", "Cancel"), () => Reviews.Remove(owner)).Show();
        return true;
    }

    private static void Thumbnail(Canvas canvas, Rect rect, Sheet sheet, int slot)
    {
        if (slot < 0 || sheet.Columns <= 0 || slot / sheet.Columns >= sheet.Rows ||
            sheet.Atlas.Res is not { IsDisposed: false } texture) return;
        canvas.SaveState();
        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(
            rect.Min.X - slot % sheet.Columns * rect.Size.X, rect.Min.Y + (sheet.Rows - slot / sheet.Columns) * rect.Size.Y)
            * Transform2D.CreateScale(rect.Size.X * sheet.Columns, -rect.Size.Y * sheet.Rows));
        canvas.RectFilled(rect.Min.X, rect.Min.Y, rect.Size.X, rect.Size.Y, White);
        canvas.RestoreState();
    }

    private static void DrawSource(Canvas canvas, Rect rect, Sheet sheet, int target)
    {
        if (sheet.Atlas.Res is not { IsDisposed: false } texture) return;
        canvas.SaveState();
        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(rect.Min.X, rect.Min.Y + rect.Size.Y)
            * Transform2D.CreateScale(rect.Size.X, -rect.Size.Y));
        canvas.RectFilled(rect.Min.X, rect.Min.Y, rect.Size.X, rect.Size.Y, White);
        canvas.ClearBrushTexture();
        if (target >= 0)
        {
            float w = rect.Size.X / sheet.Columns, h = rect.Size.Y / sheet.Rows;
            canvas.RectFilled(rect.Min.X + target % sheet.Columns * w, rect.Min.Y + target / sheet.Columns * h,
                w, h, new Color32(50, 190, 255, 128));
        }
        canvas.RestoreState();
    }
}
