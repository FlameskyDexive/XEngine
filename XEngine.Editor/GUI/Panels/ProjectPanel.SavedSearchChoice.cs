using System;
using System.Drawing;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private void CancelSavedSearchChoice()
    {
        var choice = _savedSearchChoice;
        _savedSearchChoice = null;
        if (choice != null) Modal.Remove(choice);
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void ResolveSavedSearchChoice(SavedSearchChoice choice, int action)
    {
        if (!ReferenceEquals(_savedSearchChoice, choice)) return;
        bool live = !choice.Published || Modal.Contains(choice);
        CancelSavedSearchChoice();
        if (!live || action == 1 || !ReferenceEquals(Project.Current, choice.Project)) return;
        var store = choice.Project.SavedSearches;
        var current = store.Find(choice.Target);
        if (current == null) return;
        if (action == 2)
        {
            if (store.CanWrite && store.Searches.Count < ProjectSavedSearches.Limit)
                BeginNewSavedSearch(choice.Project, choice.Snapshot);
            return;
        }
        // A concurrent rename is safe. A concurrent payload edit needs a new explicit Save.
        bool unchanged = current with { Name = choice.Original.Name } == choice.Original;
        if (!unchanged || !store.Update(choice.Target, choice.Snapshot))
        {
            Toasts.Show(Loc.Get("project.save_search_failed"), Loc.Get(unchanged
                ? "project.save_search_failed_hint" : "project.save_search_changed"), ToastType.Warning, 4f);
            return;
        }
        _folderTreeStamp = long.MinValue;
    }

    // Unity's Windows DisplayDialogComplex uses native light chrome even in the dark editor.
    // Keep the observed action order and proportions, fitting within the owning Paper surface.
    private sealed class SavedSearchChoice : IModal
    {
        internal readonly Project Project;
        internal readonly Guid Target;
        internal readonly ProjectSavedSearches.Search Original, Snapshot;
        internal bool Published;
        private readonly Action _overwrite, _create, _cancel;
        private int _focusIndex;
        private float _bodyHeight = 64;
        private readonly string _rootId, _scrollId;
        public bool CloseOnBackdrop => false;
        // Escape is handled below with a surface-aware topmost check. Letting Modal.Draw
        // also dismiss by its old stack index after Draw removes us could dismiss a peer.
        public bool CloseOnEscape => false;
        public Action<ModalDismissReason>? OnDismissed { get; set; }

        internal SavedSearchChoice(ProjectPanel owner, Project project, Guid target, string name, ProjectSavedSearches.Search snapshot)
        {
            Project = project; Target = target;
            Original = project.SavedSearches.Find(target)!; Snapshot = snapshot;
            _rootId = "proj_save_choice_" + snapshot.Id.ToString("N");
            _scrollId = _rootId + "_scroll";
            _overwrite = () => owner.ResolveSavedSearchChoice(this, 0);
            _cancel = () => owner.ResolveSavedSearchChoice(this, 1);
            _create = () => owner.ResolveSavedSearchChoice(this, 2);
            OnDismissed = _ => _cancel();
        }

        public void Draw(Paper paper, int layer, int stackIndex)
        {
            if (!ReferenceEquals(Project.Current, Project) || Project.SavedSearches.Find(Target) == null)
            { _cancel(); return; }
            var font = EditorTheme.DefaultFont;
            if (font == null) return;
            bool topmost = Modal.IsTopmost(this, paper);
            bool canCreate = Project.SavedSearches.CanWrite && Project.SavedSearches.Searches.Count < ProjectSavedSearches.Limit;
            if (!canCreate && _focusIndex == 1) _focusIndex = 2;
            if (topmost)
            {
                paper.SkipKeyboardNavigation = true;
                if (paper.IsKeyPressed(PaperKey.Escape)) { _cancel(); return; }
                if (paper.IsKeyPressed(PaperKey.Tab))
                {
                    int step = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift) ? 2 : 1;
                    do { _focusIndex = (_focusIndex + step) % 3; } while (!canCreate && _focusIndex == 1);
                }
                if (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter) || paper.IsKeyPressed(PaperKey.Space))
                {
                    (_focusIndex == 0 ? _overwrite : _focusIndex == 1 ? _create : _cancel)();
                    return;
                }
            }
            float width = Math.Min(350, Math.Max(0, (float)paper.ScreenRect.Size.X - 16));
            float bodyHeight = Math.Min(_bodyHeight, Math.Max(42, (float)paper.ScreenRect.Size.Y - 77));
            float x = ((float)paper.ScreenRect.Size.X - width) / 2;
            float y = Math.Max(8, ((float)paper.ScreenRect.Size.Y - bodyHeight - 61) / 2);
            using (paper.Column(_rootId).PositionType(PositionType.SelfDirected).Position(x, y)
                .Width(width).Height(UnitValue.Auto).BackgroundColor(Color.FromArgb(240, 240, 240))
                .BorderColor(Color.FromArgb(150, 150, 150)).BorderWidth(1).Rounded(5).Clip()
                .Layer(layer).StopEventPropagation().Enter())
            {
                using (paper.Row("proj_save_choice_titlebar").Width(UnitValue.Stretch()).Height(28)
                    .BackgroundColor(Color.FromArgb(250, 243, 247)).Padding(9, 7, 0, 0).Enter())
                {
                    paper.Box("proj_save_choice_title").Width(UnitValue.Stretch()).Height(28)
                        .Text(Loc.Get("project.overwrite_filter"), font).FontSize(11).TextColor(Color.Black)
                        .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
                    ChoiceButton(paper, "proj_save_choice_close", "×", _cancel, 22);
                }
                Origami.ScrollView(paper, _scrollId, width - 2, bodyHeight).AutoHideScrollbars(false).Body(() =>
                {
                using (paper.Row("proj_save_choice_body").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Padding(15, 15, 10, 12).RowBetween(10).Enter())
                {
                    paper.Box("proj_save_choice_warning").Width(36).Height(42)
                        .Text("⚠", font).FontSize(32).TextColor(Color.FromArgb(190, 150, 0)).IsNotInteractable();
                    paper.Box("proj_save_choice_message").Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(42)
                        .Text(Loc.Get("project.overwrite_filter_message", new { name = Original.Name }), font)
                        .FontSize(11).TextColor(Color.Black).Wrap(Scribe.TextWrapMode.Wrap).IsNotInteractable()
                        .OnPostLayout((_, rect) => _bodyHeight = Math.Max(64, (float)rect.Size.Y + 22));
                }
                });
                using (paper.Row("proj_save_choice_buttons").Width(UnitValue.Stretch()).Height(31)
                    .Padding(8, 8, 0, 8).RowBetween(8).ChildLeft(UnitValue.Stretch()).Enter())
                {
                    float buttonWidth = Math.Min(73, (width - 32) / 3);
                    ChoiceButton(paper, "proj_save_choice_overwrite", Loc.Get("project.overwrite"), _overwrite, buttonWidth, primary: topmost && _focusIndex == 0, focusPaper: topmost && _focusIndex == 0);
                    ChoiceButton(paper, "proj_save_choice_create", Loc.Get("project.create_filter"), _create, buttonWidth,
                        enabled: canCreate, primary: topmost && _focusIndex == 1, focusPaper: topmost && _focusIndex == 1);
                    ChoiceButton(paper, "proj_save_choice_cancel", Loc.Get("common.cancel"), _cancel, buttonWidth, primary: topmost && _focusIndex == 2, focusPaper: topmost && _focusIndex == 2);
                }
            }
        }

        private static void ChoiceButton(Paper paper, string id, string label, Action callback, float width,
            bool primary = false, bool enabled = true, bool focusPaper = false)
        {
            var button = paper.Box(id).Width(width).Height(22).BackgroundColor(Color.FromArgb(253, 253, 253))
                .BorderWidth(1).BorderColor(primary ? Color.FromArgb(0, 120, 180) : Color.FromArgb(190, 190, 190))
                .Rounded(3).Text(label, EditorTheme.DefaultFont).FontSize(11)
                .TextColor(enabled ? Color.Black : Color.Gray).Alignment(TextAlignment.MiddleCenter);
            if (enabled) button.Hovered.BackgroundColor(Color.FromArgb(225, 238, 248)).End().OnClick(0, (_, _) => callback());
            else button.IsNotInteractable();
            if (focusPaper) { using (button.Enter()) paper.SetFocus(paper.CurrentParent); }
        }
    }
}
