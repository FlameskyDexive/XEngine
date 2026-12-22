using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private bool _blendShapeNormalsSupported;
    private EchoObject? _blendShapeNormalImportMode;
    private EchoObject? _blendShapeNormalOrigin;
    private int _blendShapeNormalValue = -1;
    private string _blendShapeNormalCaption = "Current shape normal policy";
    private string _blendShapeNormalNote = "";
    private string _blendShapeNormalOriginNote = "";
    private static readonly int[] ShapeNormalOptions = [0, 1, 2];
    private static readonly int[] CalculatedShapeNormalOptions = [1, 2];
    private bool HasExplicitShapeNormalPolicy => _blendShapeNormalsSupported
        && _blendShapeNormalImportMode?.TagType == EchoType.Int && _blendShapeNormalImportMode.IntValue is >= 0 and <= 2;
    private bool ShapeNormalEditable => _blendShapeNormalsSupported && _importBlendShapes && _normalImportValue != 2;
    private bool ShapeNormalCalculates => HasExplicitShapeNormalPolicy && _blendShapeNormalValue != 2
        && (_blendShapeNormalValue == 1 || NormalPolicyRecalculates);

    private void DrawBlendShapeNormalSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        if (ShapeNormalEditable)
            EditorGUI.Row(paper, $"{id}_shapeNormals", "Blend Shape Normals", () =>
                Origami.Dropdown<int>(paper, $"{id}_shapeNormals_v", _blendShapeNormalValue,
                    v => SetBlendShapeNormalMode(session, v), NormalPolicyRecalculates ? CalculatedShapeNormalOptions : ShapeNormalOptions)
                    .Display(static v => ShapeNormalName(v)).Placeholder(_blendShapeNormalCaption)
                    .TriggerText(_blendShapeNormalCaption)
                    .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                    .PopoverWidth(240).Show(), tooltip: _blendShapeNormalNote);
        if (!_blendShapeNormalsSupported || !_importBlendShapes || _normalImportValue == 2
            || (_blendShapeNormalImportMode != null && _blendShapeNormalValue < 0))
            DrawImportNote(paper, $"{id}_shapeNormals_note", _blendShapeNormalNote);
        if (ShapeNormalEditable && ShapeNormalCalculates)
            EditorGUI.SettingsToggle(paper, $"{id}_shapeNormalOrigin", "Delta from Imported Normals",
                _blendShapeNormalOrigin?.TagType == EchoType.Bool && _blendShapeNormalOrigin.BoolValue,
                v => SetBlendShapeNormalOrigin(session, v), separator: false, tooltip: _blendShapeNormalOriginNote);
        if (_blendShapeNormalOrigin != null && _blendShapeNormalOrigin.TagType != EchoType.Bool)
            DrawImportNote(paper, $"{id}_shapeNormalOrigin_note", _blendShapeNormalOriginNote);
        if (_blendShapeNormalImportMode != null || _blendShapeNormalOrigin != null)
            paper.Box($"{id}_shapeNormals_clear").Height(24).Width(UnitValue.Auto)
                .Margin(8, 8, 2, 6).Padding(8, 8, 0, 0)
                .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Text("Clear Shape Normal Overrides", EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleCenter)
                .OnClick(0, (_, _) => ClearBlendShapeNormalOverrides(session));
    }

    private void SetBlendShapeNormalMode(ModelImportSettingsSession session, int mode)
    {
        if (!Owns(session) || !ShapeNormalEditable || mode is < 0 or > 2 || (mode == 0 && NormalPolicyRecalculates)) return;
        _blendShapeNormalImportMode = new(mode);
        ShapeNormalSettingsChanged(session);
    }

    private void SetBlendShapeNormalOrigin(ModelImportSettingsSession session, bool imported)
    {
        if (!Owns(session) || !ShapeNormalEditable || !ShapeNormalCalculates) return;
        _blendShapeNormalOrigin = new(imported);
        ShapeNormalSettingsChanged(session);
    }

    private void ClearBlendShapeNormalOverrides(ModelImportSettingsSession session)
    {
        if (!Owns(session)) return;
        _blendShapeNormalImportMode = null; _blendShapeNormalOrigin = null;
        ShapeNormalSettingsChanged(session);
    }

    private void ShapeNormalSettingsChanged(ModelImportSettingsSession session)
    {
        RefreshBlendShapeNormalCaption(); RefreshNormalSmoothingCaption(); RefreshNormalCalculationCaption();
        SettingsChanged(session);
    }

    private static string ShapeNormalName(int mode) => mode switch
    { 0 => "Import", 1 => "Calculate", 2 => "None", _ => "Current shape normal policy" };

    private void RefreshBlendShapeNormalCaption()
    {
        _blendShapeNormalValue = _blendShapeNormalImportMode?.TagType == EchoType.Int
            && _blendShapeNormalImportMode.IntValue is >= 0 and <= 2 ? _blendShapeNormalImportMode.IntValue : -1;
        _blendShapeNormalCaption = _blendShapeNormalImportMode == null ? "Current shape normal policy"
            : _blendShapeNormalValue < 0 ? "Invalid shape normal setting"
            : _blendShapeNormalValue == 0 && NormalPolicyRecalculates ? "Import (calculates)" : ShapeNormalName(_blendShapeNormalValue);
        _blendShapeNormalNote = _blendShapeNormalImportMode == null
            ? "No shape normal override. Existing source delta streams are retained."
            : _blendShapeNormalValue < 0
                ? "Invalid blendShapeNormalImportMode retained: " + _blendShapeNormalImportMode.WriteToString() + ". Choose a mode or clear overrides to repair."
                : _blendShapeNormalValue == 2 ? "Shape normals are excluded; position frames and weights are retained."
                : ShapeNormalCalculates ? "Calculates shape normals from deformed source geometry."
                : "Imports authored shape normals with source polygon fallback for missing entries.";
        if (!_blendShapeNormalsSupported)
            _blendShapeNormalNote = _blendShapeNormalImportMode != null
                ? "Blend Shape Normals: FBX only. Stored policy is unsupported; clear overrides to restore import. " + _blendShapeNormalNote
                : "Blend Shape Normals: FBX only. Delta origin preference retained and inactive for this format.";
        else if (!_importBlendShapes)
            _blendShapeNormalNote = "Blend Shape Normals inactive: Import BlendShapes disabled. Retained: " + _blendShapeNormalCaption + ". " + _blendShapeNormalNote;
        else if (_normalImportValue == 2)
            _blendShapeNormalNote = "Blend Shape Normals: None (Normals disabled). Retained: " + _blendShapeNormalCaption + ". " + _blendShapeNormalNote;
        else if (_blendShapeNormalValue == 0 && NormalPolicyRecalculates)
            _blendShapeNormalNote = "Import preference retained; calculated base normals also calculate shape normals. " + _blendShapeNormalNote;
        _blendShapeNormalOriginNote = _blendShapeNormalOrigin == null
            ? "Delta origin: calculated base normals (default)."
            : _blendShapeNormalOrigin.TagType != EchoType.Bool
            ? "Invalid calculateBlendShapeNormalsDeltaFromImportedNormals retained: " + (_blendShapeNormalOrigin?.WriteToString() ?? "absent") + ". Choose a value or clear overrides to repair."
            : "Delta origin: " + (_blendShapeNormalOrigin.BoolValue ? "imported base normals" : "calculated base normals")
                + (ShapeNormalEditable && ShapeNormalCalculates ? "." : " (inactive preference retained).");
    }
}
