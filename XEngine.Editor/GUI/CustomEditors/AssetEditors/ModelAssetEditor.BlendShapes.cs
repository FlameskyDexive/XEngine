using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _blendShapeImport;
    private bool _importBlendShapes = true;
    private bool _blendShapesSupported;
    private string _blendShapeImportNote = "";

    private void DrawBlendShapeImportSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        if (_blendShapesSupported)
            EditorGUI.SettingsToggle(paper, $"{id}_importBlendShapes", "Import BlendShapes", _importBlendShapes,
                v => SetBlendShapeImport(session, v), separator: false, tooltip: _blendShapeImportNote);
        if (!_blendShapesSupported || (_blendShapeImport != null && _blendShapeImport.TagType != EchoType.Bool))
            DrawImportNote(paper, $"{id}_blendShapeImport_note", _blendShapeImportNote);
        if (_blendShapeImport != null)
            paper.Box($"{id}_blendShapeImport_clear").Height(24).Width(UnitValue.Auto)
                .Margin(8, 8, 2, 6).Padding(8, 8, 0, 0)
                .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Text("Clear BlendShapes Override", EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleCenter)
                .OnClick(0, (_, _) => ClearBlendShapeImport(session));
    }

    private void SetBlendShapeImport(ModelImportSettingsSession session, bool enabled)
    {
        if (!Owns(session) || !_blendShapesSupported) return;
        _blendShapeImport = new EchoObject(enabled);
        RefreshBlendShapeImport(); RefreshBlendShapeNormalCaption(); SettingsChanged(session);
    }

    private void ClearBlendShapeImport(ModelImportSettingsSession session)
    {
        if (!Owns(session)) return;
        _blendShapeImport = null;
        RefreshBlendShapeImport(); RefreshBlendShapeNormalCaption(); SettingsChanged(session);
    }

    private void RefreshBlendShapeImport()
    {
        bool valid = _blendShapeImport == null || _blendShapeImport.TagType == EchoType.Bool;
        _importBlendShapes = _blendShapeImport?.TagType == EchoType.Bool ? _blendShapeImport.BoolValue : true;
        _blendShapeImportNote = !valid
            ? "Invalid importBlendShapes retained: " + _blendShapeImport!.WriteToString()
                + ". Choose a value or clear the override to repair import."
            : !_blendShapesSupported
                ? "Import BlendShapes: FBX, glTF and GLB only. This format has no morph target payload; a stored preference does not change its geometry."
                : "Imports morph targets and their weight animation. Disabling retains transform animation and skin."
                    + (_blendShapeImport == null ? " Enabled by default." : "");
    }
}
