using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _normalCalculationMode;
    private int _normalCalculationValue = -1;
    private string _normalCalculationCaption = "Current policy";
    private string _normalCalculationNote = "";
    private string _normalCalculationDisabledNote = "";
    private static readonly int[] NormalCalculationOptions = [1, 2, 3, 4];

    private void DrawNormalWeightSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        if (_normalImportValue == 2)
            DrawImportNote(paper, $"{id}_normalWeights", _normalCalculationDisabledNote);
        else
        {
            EditorGUI.Row(paper, $"{id}_normalWeights", "Normals Mode", () =>
                Origami.Dropdown<int>(paper, $"{id}_normalWeights_v", _normalCalculationValue,
                    v => SetNormalCalculationMode(session, v), NormalCalculationOptions)
                    .Display(static v => NormalWeightName(v)).Placeholder(_normalCalculationCaption)
                    .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                    .PopoverWidth(240).Show(), tooltip: _normalCalculationNote);
            if (_normalCalculationMode != null && _normalCalculationValue < 1)
                DrawImportNote(paper, $"{id}_normalWeights_note", _normalCalculationNote);
        }
    }

    private void SetNormalCalculationMode(ModelImportSettingsSession session, int mode)
    {
        if (!Owns(session) || _normalImportValue == 2 || mode is < 1 or > 4) return;
        _normalCalculationMode = new EchoObject(mode);
        RefreshNormalCalculationCaption();
        SettingsChanged(session);
    }

    private static string NormalWeightName(int mode) => mode switch
    {
        1 => "Unweighted", 2 => "Area Weighted", 3 => "Angle Weighted", 4 => "Area And Angle Weighted", _ => "Current policy",
    };

    private void RefreshNormalCalculationCaption()
    {
        _normalCalculationValue = _normalCalculationMode?.TagType == EchoType.Int
            && _normalCalculationMode.IntValue is >= 1 and <= 4 ? _normalCalculationMode.IntValue : -1;
        if (_normalCalculationMode == null)
        {
            _normalCalculationCaption = _smoothingSupported && UsesSourceNormalPolicy
                ? "Area And Angle Weighted (default)" : "Current policy";
            _normalCalculationNote = _smoothingSupported && UsesSourceNormalPolicy
                ? "No weighting override. Source normal policy defaults to Area And Angle Weighted."
                : "No weighting override. Existing normal calculation is retained.";
        }
        else if (_normalCalculationValue < 0)
        {
            _normalCalculationCaption = _normalCalculationMode.TagType == EchoType.Int && _normalCalculationMode.IntValue == 0
                ? "Legacy unavailable" : "Invalid weighting";
            _normalCalculationNote = "Unsupported normalCalculationMode: " + _normalCalculationMode.WriteToString()
                + ". Choose a supported weighting to repair. Unweighted Legacy is unavailable.";
        }
        else
        {
            _normalCalculationCaption = NormalWeightName(_normalCalculationValue);
            _normalCalculationNote = "Weighting affects generated normals. Unweighted Legacy is unavailable.";
        }
        _normalCalculationDisabledNote = "Normals Mode: " + _normalCalculationCaption + " (Normals disabled).";
    }
}
