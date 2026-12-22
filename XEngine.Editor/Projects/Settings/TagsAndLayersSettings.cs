using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Editor.Inspector;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Editor.Theming;

using XEngine.Editor.GUI;
namespace XEngine.Editor.Projects.Settings;

internal enum TagLayerSection { Tags, Layers }

[ProjectSettings("Tags & Layers", EditorIcons.Tags, order: 10)]
public class TagsAndLayersSettings : ProjectSettingsBase
{
    public List<string> Tags = new(TagLayerManager.tags);
    public string[] Layers = (string[])TagLayerManager.layers.Clone();
    public List<SortingLayerEntry> SortingLayers = new(SortingLayer.Layers);

    // Presentation state belongs to this settings session, not the serialized project data.
    private bool _tagsExpanded = true;
    private bool _layersExpanded;
    internal bool TagsExpanded => _tagsExpanded;
    internal bool LayersExpanded => _layersExpanded;
    internal long EditVersion { get; set; }
    internal long DataEpoch { get; private set; }
    private readonly ConditionalWeakTable<object, TagListEditor> _tagEditors = new();
    private ConditionalWeakTable<object, TagListEditor>.CreateValueCallback? _createTagEditor;
    private readonly ConditionalWeakTable<object, LayerListEditor> _layerEditors = new();
    private ConditionalWeakTable<object, LayerListEditor>.CreateValueCallback? _createLayerEditor;

    internal TagListEditor GetTagEditor(Paper paper, GUI.Panels.ProjectSettingsPanel? host = null)
        => _tagEditors.GetValue((object?)host ?? paper,
            _createTagEditor ??= key => new TagListEditor(this, key as GUI.Panels.ProjectSettingsPanel));

    internal LayerListEditor GetLayerEditor(Paper paper, GUI.Panels.ProjectSettingsPanel? host = null)
        => _layerEditors.GetValue((object?)host ?? paper,
            _createLayerEditor ??= key => new LayerListEditor(this, key as GUI.Panels.ProjectSettingsPanel));

    internal void CompleteLayerEdits(LayerListEditor except)
    {
        foreach (var entry in _layerEditors)
            if (!ReferenceEquals(entry.Value, except)) entry.Value.FinishEdit();
    }

    internal void ReleaseTagEditor()
    {
        foreach (var entry in _tagEditors) entry.Value.ReleaseTagEditor();
        foreach (var entry in _layerEditors) entry.Value.Release();
    }

    private void CloseTagPopups()
    {
        foreach (var entry in _tagEditors) entry.Value.CloseTagPopup();
    }

    internal void ExpandSection(TagLayerSection section)
    {
        CloseTagPopups();
        foreach (var entry in _layerEditors) entry.Value.Release();
        _tagsExpanded = section == TagLayerSection.Tags;
        _layersExpanded = section == TagLayerSection.Layers;
    }

    public override void Apply()
    {
        TagLayerManager.tags = new List<string>(Tags);
        Array.Copy(Layers, TagLayerManager.layers, Math.Min(Layers.Length, TagLayerManager.layers.Length));
        if (SortingLayers is { Count: > 0 })
            SortingLayer.SetLayers(SortingLayers);
        else
            SortingLayer.ResetDefault();
    }

    public override void ResetToDefaults()
    {
        DataEpoch++;
        ReleaseTagEditor();
        _tagsExpanded = true;
        _layersExpanded = false;
        TagLayerManager.ResetDefault();
        Tags = new List<string>(TagLayerManager.tags);
        Layers = (string[])TagLayerManager.layers.Clone();
        SortingLayers = new List<SortingLayerEntry>(SortingLayer.Layers);
    }

    public override void OnGUI(Paper paper, float width)
        => DrawTagPage(paper, width, GetTagEditor(paper));

    internal void DrawTagPage(Paper paper, float width, TagListEditor tagEditor, LayerListEditor? layerEditor = null)
    {
        if (EditorTheme.DefaultFont == null) return;
        tagEditor.BindTagSurface(paper);
        layerEditor ??= GetLayerEditor(paper);
        layerEditor.Bind(paper);

        using var style = Origami.PushFoldoutStyle(OrigamiFoldoutStyle.UnityInspector);
        Origami.Foldout(paper, "tl_tags", XEngine.Rosetta.Loc.Get("settings.tags_layers.tags"))
            .AnimateExpansion(false)
            .Expanded(_tagsExpanded, value => { _tagsExpanded = value; if (!value) CloseTagPopups(); })
            .Body(() => tagEditor.DrawTags(paper));
        Origami.Foldout(paper, "tl_layers", XEngine.Rosetta.Loc.Get("settings.tags_layers.layers"))
            .AnimateExpansion(false)
            .Expanded(_layersExpanded, value => _layersExpanded = value)
            .Body(() => layerEditor.Draw(paper, width));
    }
}
