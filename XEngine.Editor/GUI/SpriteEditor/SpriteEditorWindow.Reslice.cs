// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;
using Canvas = XEngine.Quill.Canvas;

namespace XEngine.Editor.Inspector;

public partial class SpriteEditorWindow
{
    private void DuplicateSelected()
    {
        if (IsSingle || !Valid(_selected)) return;
        var source = _settings.Slices[_selected];
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slice in _settings.Slices) names.Add(slice.Name);
        int index = 1;
        string name;
        do name = $"{source.Name}_{index++}"; while (names.Contains(name));
        Mutate("Duplicate Sprite", () =>
        {
            _settings.Slices.Add(source.Duplicate(name));
            _selected = _settings.Slices.Count - 1;
        });
    }

    private void SetSlices(List<SpriteSliceData> slices)
    {
        Mutate("Slice Sprites", () =>
        {
            if (_settings.Mode == SpriteMode.None && slices.Count != 0) _settings.Mode = SpriteMode.Multiple;
            _settings.Slices = slices;
            _selected = slices.Count > 0 ? 0 : -1;
        });
    }

    private void ShowReview(DialogModal dialog)
        => Modal.Push(dialog, EditorApplication.Instance?.Workspace.FindOwner(this)?.Paper);

    private void ConfirmRemoval(string name, string[] references, Action remove)
    {
        string selected = references.Length == 0 ? "" : references[0];
        Action<string> selectPath = path => selected = path;
        string summary = $"{name}   •   Recorded references in {references.Length} assets";
        var dialog = new DialogModal
        {
            Title = "Remove sprite references?",
            Width = 530,
            DrawContent = paper =>
            {
                Origami.Label(paper, "se_remove_info", summary).Show();
                if (references.Length > 0)
                    Origami.Dropdown(paper, "se_remove_paths", selected, selectPath, references).Width(474).Show();
                Origami.Label(paper, "se_remove_warn", "These references will be missing after Apply. Unsaved edits may also use these sprites.").Show();
                Origami.Label(paper, "se_remove_undo", "Undo restores the previous draft. Apply again to restore saved references.").Show();
            }
        };
        dialog.Button("Cancel", () => Modal.Remove(dialog));
        dialog.Button("Remove from draft", () => { Modal.Remove(dialog); remove(); }, OrigamiVariant.Danger);
        ShowReview(dialog);
    }

    private void ReviewSlices(List<SpriteSliceData> generated, bool forceReview)
    {
        var current = _settings.Slices;
        var plan = new SpriteReslicePlan(current, generated);
        if (!forceReview && plan.AutomaticMatches == plan.OriginalCount)
        {
            SetSlices(plan.Resolve());
            return;
        }

        var review = new SliceReview(this, plan);
        var dialog = new DialogModal { Title = "Review sprite replacements", Width = 614, DrawContent = review.Draw };
        dialog.Button("Cancel", () => Modal.Remove(dialog));
        dialog.Button("Use preview", () =>
        {
            void Commit()
            {
                if (!ReferenceEquals(_settings.Slices, current))
                {
                    _applyError = "The sprite draft changed. Slice again to review the new rectangles.";
                    return;
                }
                Modal.Remove(dialog);
                SetSlices(plan.Resolve());
            }
            if (plan.RemovedCount == 0) { Commit(); return; }
            var references = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < plan.OriginalCount; ++i)
                if (plan.Replacement(i) == SpriteReslicePlan.Remove)
                    references.UnionWith(plan.References(_textureGuid, i));
            string[] paths = new string[references.Count];
            references.CopyTo(paths);
            ConfirmRemoval($"{plan.RemovedCount} sprites", paths, Commit);
        }, OrigamiVariant.Primary);
        ShowReview(dialog);
    }

    /// <summary>Only query dependencies on a selection change. Both thumbnails sample the current PNG.</summary>
    private sealed class SliceReview
    {
        private readonly SpriteEditorWindow _window;
        private readonly SpriteReslicePlan _plan;
        private readonly string[] _sourceNames, _choices;
        private readonly string _summary;
        private readonly Action<Canvas, Rect> _drawOld, _drawNew;
        private readonly Action<string> _select, _map, _selectPath;
        private readonly Action _next, _removeUnmapped;
        private int _index;
        private string _path = "";
        private string[] _paths = [];
        private string _message = "", _references = "", _action = "";

        public SliceReview(SpriteEditorWindow window, SpriteReslicePlan plan)
        {
            _window = window;
            _plan = plan;
            _summary = $"{plan.OriginalCount} previous sprites   •   {plan.GeneratedCount} new rectangles   •   {plan.AutomaticMatches} exact matches";
            _sourceNames = new string[plan.OriginalCount];
            _choices = new string[plan.GeneratedCount + 2];
            _choices[0] = "Remove original and retire its ID";
            _choices[1] = "Keep original rectangle";
            for (int i = 0; i < plan.OriginalCount; i++)
                _sourceNames[i] = $"{i + 1}. {plan.Original(i).Name}  {plan.Original(i).Rect}";
            for (int i = 0; i < plan.GeneratedCount; i++)
                _choices[i + 2] = $"{i + 1}. {plan.Generated(i).Name}  {plan.Generated(i).Rect}";
            _drawOld = (canvas, rect) => Preview(canvas, rect, plan.Original(_index).Rect);
            _drawNew = (canvas, rect) =>
            {
                int replacement = _plan.Replacement(_index);
                if (replacement == SpriteReslicePlan.Remove) return;
                Preview(canvas, rect, replacement < 0 ? plan.Original(_index).Rect : plan.Generated(replacement).Rect);
            };
            _select = label => Select(Array.IndexOf(_sourceNames, label));
            _map = label =>
            {
                int i = Array.IndexOf(_choices, label);
                if (!plan.TryReplace(_index, i - 2))
                {
                    _message = "This rectangle already belongs to another sprite. Release that mapping first.";
                    return;
                }
                UpdateMessage();
            };
            _selectPath = path => _path = path;
            _next = NextUnmapped;
            _removeUnmapped = () =>
            {
                for (int i = 0; i < plan.OriginalCount; i++)
                    if (plan.Replacement(i) == SpriteReslicePlan.Keep) plan.TryReplace(i, SpriteReslicePlan.Remove);
                UpdateMessage();
            };
            _index = -1;
            if (plan.AutomaticMatches == plan.OriginalCount) Select(0);
            else NextUnmapped();
        }

        private void NextUnmapped()
        {
            for (int k = 1; k <= _plan.OriginalCount; k++)
            {
                int index = (_index + k) % _plan.OriginalCount;
                if (_plan.Replacement(index) == SpriteReslicePlan.Keep) { Select(index); return; }
            }
            _message = "All original sprites have a replacement or are marked for removal.";
        }

        private void Select(int index)
        {
            _index = index;
            _paths = _plan.References(_window._textureGuid, index);
            _path = _paths.Length == 0 ? "" : _paths[0];
            _references = $"Direct references in {_paths.Length} saved assets. Unsaved scene changes are not indexed.";
            UpdateMessage();
        }

        private void UpdateMessage()
        {
            _message = _plan.Replacement(_index) switch
            {
                SpriteReslicePlan.Keep => "Keep this sprite alongside the generated rectangles.",
                SpriteReslicePlan.Remove => "This ID will be retired. Its references will be missing after Apply.",
                _ => "Keep the original ID, name, pivot and border at the new rectangle.",
            };
            _action = $"Marked for removal   {_plan.RemovedCount}";
        }

        public void Draw(Paper paper)
        {
            Origami.Label(paper, "se_plan_counts", _summary).Show();
            using (paper.Row("se_plan_fields").Height(132).RowBetween(12).Enter())
            {
                using (paper.Column("se_plan_left").Width(270).Enter())
                {
                    Origami.Label(paper, "se_plan_old", "Original sprite").Show();
                    Origami.Dropdown(paper, "se_plan_source", _sourceNames[_index], _select, _sourceNames).Width(270).Show();
                    using (paper.Box("se_plan_old_thumb").Size(270, 78).Clip().BackgroundColor(EditorTheme.Toolbar).Enter())
                        paper.Draw(_drawOld);
                }
                using (paper.Column("se_plan_right").Width(270).Enter())
                {
                    Origami.Label(paper, "se_plan_new", "Replacement").Show();
                    Origami.Dropdown(paper, "se_plan_dest", _choices[_plan.Replacement(_index) + 2], _map, _choices).Width(270).Show();
                    using (paper.Box("se_plan_new_thumb").Size(270, 78).Clip().BackgroundColor(EditorTheme.Toolbar).Enter())
                        paper.Draw(_drawNew);
                }
            }
            Origami.Label(paper, "se_plan_message", _message).Show();
            Origami.Label(paper, "se_plan_refs", _references).Show();
            if (_paths.Length != 0) Origami.Dropdown(paper, "se_plan_paths", _path, _selectPath, _paths).Width(552).Show();
            using (paper.Row("se_plan_tools").Height(28).RowBetween(8).Enter())
            {
                Origami.Button(paper, "se_plan_next", "Next unmatched", _next).Width(132).Show();
                Origami.Button(paper, "se_plan_remove", "Remove unmatched", _removeUnmapped).Width(155).Show();
                Origami.Label(paper, "se_plan_action", _action).Show();
            }
        }

        private void Preview(Canvas canvas, Rect rect, SpriteRect slice)
        {
            if (_window._texture.Res is not Texture2D tex || slice.Width < 1 || slice.Height < 1) return;
            float scale = Math.Min(rect.Size.X / slice.Width, rect.Size.Y / slice.Height);
            float w = slice.Width * scale, h = slice.Height * scale;
            float x = rect.Min.X + (rect.Size.X - w) * .5f, y = rect.Min.Y + (rect.Size.Y - h) * .5f;
            canvas.SetBrushTexture(tex);
            canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(x - slice.X * scale, y + slice.MaxY * scale) *
                Transform2D.CreateScale(tex.Width * scale, -tex.Height * scale));
            canvas.RectFilled(x, y, w, h, new Color32(255, 255, 255, 255));
            canvas.ClearBrushTexture();
        }
    }
}
