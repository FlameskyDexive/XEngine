using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _tangentImportMode;
    private int _tangentImportValue = -1;
    private string _tangentImportCaption = "Current tangent policy";
    private string _tangentImportNote = "";
    private static readonly int[] TangentImportOptions = [0, 3, 2];
    private static readonly int[] CalculatedNormalTangentOptions = [3, 2];

    private bool NormalPolicyRecalculates => _normalImportValue == 1
        || (_normalImportMode == null && _recalculateNormals);

    private void DrawTangentImportSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        if (_normalImportValue == 2)
        {
            DrawImportNote(paper, $"{id}_tangents", "Tangents: None (Normals disabled).");
            DrawImportNote(paper, $"{id}_tangentRetained", _tangentImportNote);
            return;
        }
        EditorGUI.Row(paper, $"{id}_tangents", "Tangents", () =>
            Origami.Dropdown<int>(paper, $"{id}_tangents_v", _tangentImportValue,
                v => SetTangentImportMode(session, v), NormalPolicyRecalculates ? CalculatedNormalTangentOptions : TangentImportOptions)
                .Display(static v => TangentImportName(v)).Placeholder(_tangentImportCaption)
                .TriggerText(_tangentImportCaption)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(240).Show(), tooltip: _tangentImportNote);
        if (_tangentImportMode != null && _tangentImportValue < 0)
            DrawImportNote(paper, $"{id}_tangentNote", _tangentImportNote);
    }

    private void SetTangentImportMode(ModelImportSettingsSession session, int mode)
    {
        if (!Owns(session) || _normalImportValue == 2 || mode is not (0 or 2 or 3)
            || (mode == 0 && NormalPolicyRecalculates)) return;
        _tangentImportMode = new EchoObject(mode);
        RefreshTangentImportCaption();
        SettingsChanged(session);
    }

    private static string TangentImportName(int mode) => mode switch
    {
        0 => "Import", 2 => "None", 3 => "Calculate MikkTSpace", _ => "Current policy",
    };

    private void RefreshTangentImportCaption()
    {
        _tangentImportValue = _tangentImportMode?.TagType == EchoType.Int
            && _tangentImportMode.IntValue is 0 or 2 or 3 ? _tangentImportMode.IntValue : -1;
        if (_tangentImportMode == null)
        {
            _tangentImportCaption = "Current tangent policy";
            _tangentImportNote = _calculateTangents
                ? "Legacy tangent setting retained: Calculate On. Calculates Mikk when normals and UV0 exist; otherwise retains source tangents. Choose a mode to replace this policy."
                : "Legacy tangent setting retained: Calculate Off. Retains source tangents. Choose a mode to replace this policy.";
        }
        else if (_tangentImportValue < 0)
        {
            _tangentImportCaption = _tangentImportMode.TagType == EchoType.Int && _tangentImportMode.IntValue is 1 or 4
                ? "Legacy tangents unavailable" : "Invalid tangent setting";
            _tangentImportNote = "Unsupported tangentImportMode: " + _tangentImportMode.WriteToString()
                + ". Choose Import, Calculate MikkTSpace or None to repair. Legacy tangent algorithms are unavailable.";
        }
        else if (_tangentImportValue == 0 && NormalPolicyRecalculates)
        {
            _tangentImportCaption = "Import (calculates Mikk)";
            _tangentImportNote = "Import preference retained. Calculated normals require Mikk tangents instead. Normals and UV0 are required.";
        }
        else
        {
            _tangentImportCaption = TangentImportName(_tangentImportValue);
            _tangentImportNote = _tangentImportValue switch
            {
                0 => "Imports source tangents without generating missing tangents. Unavailable while normals are recalculated.",
                2 => "Tangents are excluded from this model.",
                _ => "Replaces source tangents using MikkTSpace when normals and UV0 exist. Legacy tangent algorithms are unavailable.",
            };
        }
        if (_normalImportValue == 2)
            _tangentImportNote = "Retained Tangents: " + _tangentImportCaption + ". Normals disabled; no tangent stream.";
    }
}
