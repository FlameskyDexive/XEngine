// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.PaperUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _sortHierarchyByNameSetting;
    private bool _sortHierarchyByName = true;
    private string _sortHierarchyByNameNote = "";

    private void DrawSortHierarchyByNameSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        EditorGUI.SettingsRow(paper, $"{id}_sortHierarchyByName", "Sort Hierarchy By Name", () =>
            Origami.Checkbox(paper, $"{id}_sortHierarchyByName_toggle", _sortHierarchyByName,
                value => SetSortHierarchyByName(session, value))
                .NoLabel().Show(),
            _sortHierarchyByNameNote, separator: false);
        if (!string.IsNullOrEmpty(_sortHierarchyByNameNote))
            DrawImportNote(paper, $"{id}_sortHierarchyByName_note", _sortHierarchyByNameNote);
    }

    private void ReadSortHierarchyByNameSetting(EchoObject settings)
    {
        _sortHierarchyByNameSetting = settings.TryGet("sortHierarchyByName", out var value) ? value.Clone() : null;
        RefreshSortHierarchyByNameSetting();
    }

    private void SetSortHierarchyByName(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session)
            || (_sortHierarchyByNameSetting?.TagType == EchoType.Bool && value == _sortHierarchyByName)) return;
        _sortHierarchyByNameSetting = new EchoObject(value);
        RefreshSortHierarchyByNameSetting();
        SettingsChanged(session);
    }

    private void RefreshSortHierarchyByNameSetting()
    {
        bool valid = _sortHierarchyByNameSetting == null || _sortHierarchyByNameSetting.TagType == EchoType.Bool;
        _sortHierarchyByName = _sortHierarchyByNameSetting?.TagType == EchoType.Bool
            ? _sortHierarchyByNameSetting.BoolValue : true;
        _sortHierarchyByNameNote = !valid
            ? "Invalid sortHierarchyByName retained: " + _sortHierarchyByNameSetting!.WriteToString()
            : "";
    }
}
