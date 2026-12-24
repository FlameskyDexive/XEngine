using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>One settings surface's layer fields and live text transaction.</summary>
internal sealed class LayerListEditor
{
    private readonly TagsAndLayersSettings settings;
    private readonly ProjectSettingsPanel? host;
    internal LayerListEditor(TagsAndLayersSettings settings, ProjectSettingsPanel? host)
    { this.settings = settings; this.host = host; }
    private Paper? _paper;
    private Project? _project;
    private string[]? _source;
    private long _epoch;
    private bool _editable, _wasRegistered;
    private Edit? _active;

    internal static bool IsUserSlot(int slot) => slot == 3 || slot is >= 6 and < 32;

    private bool IsRegistered()
    {
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Instance, settings)) return true;
        return false;
    }

    private bool IsDataCurrent(string[] source, Project? project, long epoch)
        => ReferenceEquals(source, settings.Layers) && ReferenceEquals(project, Project.Current)
            && epoch == settings.DataEpoch && (!_wasRegistered || IsRegistered());

    private bool IsOwner(Paper paper, string[] source, int slot, int control)
    {
        var field = paper.FindElementByID(control);
        return ReferenceEquals(_paper, paper) && ReferenceEquals(_source, source)
            && IsDataCurrent(source, _project, _epoch) && _editable && settings.LayersExpanded
            && IsUserSlot(slot) && (uint)slot < (uint)source.Length
            && (host == null || host.IsTagPage(settings)) && field.IsValid
            && ReferenceEquals(paper.GetElementStorage<LayerListEditor?>(field, "layers.owner", null), this);
    }

    internal void Bind(Paper paper)
    {
        if (!ReferenceEquals(_paper, paper) || !ReferenceEquals(_project, Project.Current)
            || !ReferenceEquals(_source, settings.Layers) || _epoch != settings.DataEpoch
            || Origami.IsReadOnly || !settings.LayersExpanded)
            _active?.Complete(false);
        _paper = paper; _project = Project.Current; _source = settings.Layers; _epoch = settings.DataEpoch;
        _editable = !Origami.IsReadOnly; _wasRegistered |= IsRegistered();
    }

    internal void Release()
    {
        _active?.Complete(false);
        _paper = null; _project = null; _source = null; _editable = false;
    }

    internal void FinishEdit() => _active?.Complete(false);

    private void Apply(string[] source, int slot, string value)
        => Apply(settings, source, slot, value);

    internal bool TrySetValue(Paper paper, string[] source, int slot, int control, string value)
    {
        if (!IsOwner(paper, source, slot, control) || source[slot] == value) return false;
        Apply(source, slot, value ?? ""); return true;
    }

    private static void Apply(TagsAndLayersSettings settings, string[] source, int slot, string value)
    {
        source[slot] = value; settings.EditVersion++; settings.Apply();
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Instance, settings)) { EditorRegistries.SaveSettings(entries[i]); break; }
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private Edit Begin(Paper paper, string[] source, int slot, int control)
    {
        settings.CompleteLayerEdits(this);
        _active?.Complete(false);
        var edit = _active = new Edit(this, paper, source, slot, control, _project, _epoch);
        Undo.TrackAssetEdit(edit);
        return edit;
    }

    private sealed class Edit(LayerListEditor owner, Paper paper, string[] source, int slot, int control,
        Project? project, long epoch) : ITextInputEditSession
    {
        private readonly string _before = source[slot];
        private bool _complete;
        public void Apply(Action mutation)
        {
            if (!_complete && owner.IsOwner(paper, source, slot, control)) mutation();
        }
        public void Complete(bool cancel)
        {
            if (_complete) return;
            _complete = true;
            Undo.UntrackAssetEdit(this);
            if (ReferenceEquals(owner._active, this)) owner._active = null;
            if (paper.IsElementFocused(control)) paper.ClearFocus();
            if (!owner.IsDataCurrent(source, project, epoch)) return;
            string after = source[slot];
            if (after == _before) return;
            if (cancel) { owner.Apply(source, slot, _before); return; }
            var history = new History(owner, source, project, epoch, slot);
            string before = _before;
            Undo.RegisterAssetAction("Modify Layer " + slot, () => history.Restore(before), () => history.Restore(after));
        }
    }

    private sealed class History
    {
        private readonly WeakReference<TagsAndLayersSettings> _settings;
        private readonly WeakReference<string[]> _source;
        private readonly WeakReference<Project>? _project;
        private readonly long _epoch;
        private readonly int _slot;
        private readonly bool _registered;
        internal History(LayerListEditor owner, string[] source, Project? project, long epoch, int slot)
        {
            _settings = new(owner.settings); _source = new(source);
            _project = project == null ? null : new(project); _epoch = epoch; _slot = slot; _registered = owner._wasRegistered;
        }
        internal void Restore(string value)
        {
            if (!_settings.TryGetTarget(out var settings) || !_source.TryGetTarget(out var source)
                || !ReferenceEquals(settings.Layers, source) || settings.DataEpoch != _epoch) return;
            if (_project == null) { if (Project.Current != null) return; }
            else if (!_project.TryGetTarget(out var project) || !ReferenceEquals(Project.Current, project)) return;
            if (_registered)
            {
                bool found = false; var entries = EditorRegistries.SettingsEntries;
                for (int i = 0; i < entries.Count; i++) if (ReferenceEquals(entries[i].Instance, settings)) { found = true; break; }
                if (!found) return;
            }
            Apply(settings, source, _slot, value);
        }
    }

    internal void Draw(Paper paper, float width)
    {
        var source = settings.Layers;
        using (paper.Column("tl_layer_list").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .Padding(1, 1, 1, 1).Rounded(2).BackgroundColor(Color.FromArgb(57, 57, 57))
            .BorderColor(Color.FromArgb(34, 34, 34)).BorderWidth(1).Enter())
        for (int i = 0; i < Math.Min(32, source.Length); i++)
        {
            int slot = i; bool enabled = _editable && IsUserSlot(slot);
            using (paper.Row("tl_layer_" + slot).Width(UnitValue.Stretch()).Height(20).Padding(3, 3, 1, 1).RowBetween(3).Enter())
            {
                var label = paper.Box("label").Width(Math.Min(Math.Min(140, Math.Max(100, width * .25f)), Math.Max(0, width * .5f)))
                    .Height(18).Text((IsUserSlot(slot) ? "User Layer " : "Builtin Layer ") + slot, Editor.Theming.EditorTheme.DefaultFont)
                    .FontSize(EditorTheme.FontSize).TextColor(Color.FromArgb(enabled ? 187 : 126, enabled ? 187 : 126, enabled ? 187 : 126))
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
                var field = paper.Box("value").Width(UnitValue.Stretch()).Height(18).Padding(3, 3, 1, 1).Rounded(2)
                    .FontSize(EditorTheme.FontSize).BackgroundColor(Color.FromArgb(enabled ? 42 : 47, enabled ? 42 : 47, enabled ? 42 : 47))
                    .BorderColor(Color.FromArgb(34, 34, 34)).BorderWidth(1);
                int id = field._handle.Data.ID;
                if (enabled && paper.IsElementFocused(id)) label.TextColor(Color.FromArgb(137, 174, 216));
                paper.SetElementStorage(field._handle, "layers.owner", this);
                if (enabled) field.TabIndex(0).Hovered.BorderColor(Color.FromArgb(101, 101, 101)).End()
                    .Focused.BorderColor(Color.FromArgb(58, 121, 187)).End();
                else field.IsNotInteractable().IsNotFocusable();
                var input = ElementBuilder.TextInputSettings.Default;
                input.Font = Editor.Theming.EditorTheme.DefaultFont; input.ReadOnly = !enabled; input.SelectAllOnFocus = true;
                input.TextColor = enabled ? Color.FromArgb(228, 228, 228) : Color.FromArgb(126, 126, 126);
                if (enabled) input.EditSessionFactory = () => Begin(paper, source, slot, id);
                field.TextField(source[slot], input, value =>
                {
                    TrySetValue(paper, source, slot, id, value);
                });
            }
        }
    }
}
