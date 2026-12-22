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
    private EchoObject? _preserveHierarchySetting;
    private bool _preserveHierarchy;
    private string _preserveHierarchyNote = "";

    private void DrawPreserveHierarchySettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        EditorGUI.SettingsRow(paper, $"{id}_preserveHierarchy", "Preserve Hierarchy", () =>
            Origami.Checkbox(paper, $"{id}_preserveHierarchy_toggle", _preserveHierarchy,
                value => SetPreserveHierarchy(session, value))
                .NoLabel().Show(),
            _preserveHierarchyNote, separator: false);
        if (!string.IsNullOrEmpty(_preserveHierarchyNote))
            DrawImportNote(paper, $"{id}_preserveHierarchy_note", _preserveHierarchyNote);
    }

    private void ReadPreserveHierarchySetting(EchoObject settings)
    {
        _preserveHierarchySetting = settings.TryGet("preserveHierarchy", out var value) ? value.Clone() : null;
        RefreshPreserveHierarchySetting();
    }

    private void SetPreserveHierarchy(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session)
            || (_preserveHierarchySetting?.TagType == EchoType.Bool && value == _preserveHierarchy)) return;
        _preserveHierarchySetting = new EchoObject(value);
        RefreshPreserveHierarchySetting();
        SettingsChanged(session);
    }

    private void RefreshPreserveHierarchySetting()
    {
        bool valid = _preserveHierarchySetting == null || _preserveHierarchySetting.TagType == EchoType.Bool;
        _preserveHierarchy = _preserveHierarchySetting?.TagType == EchoType.Bool
            ? _preserveHierarchySetting.BoolValue : false;
        _preserveHierarchyNote = !valid
            ? "Invalid preserveHierarchy retained: " + _preserveHierarchySetting!.WriteToString()
            : "";
    }
}
