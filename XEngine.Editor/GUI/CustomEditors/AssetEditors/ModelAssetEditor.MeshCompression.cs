using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

using static XEngine.Editor.GUI.EditorGUI;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private static readonly int[] MeshCompressionOptions = [0, 1, 2, 3];
    private EchoObject? _meshCompressionSetting;
    private int _meshCompressionValue;
    private string _meshCompressionCaption = "Off";
    private string _meshCompressionNote = "";

    private void DrawMeshCompressionSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        EditorGUI.Row(paper, $"{id}_meshCompression", "Mesh Compression", () =>
            Origami.Dropdown<int>(paper, $"{id}_meshCompression_v", _meshCompressionValue,
                value => SetMeshCompressionSetting(session, value), MeshCompressionOptions)
                .Display(static value => value switch
                {
                    0 => "Off",
                    1 => "Low",
                    2 => "Medium",
                    _ => "High",
                })
                .Placeholder(_meshCompressionCaption)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth)
                .Show(), tooltip: _meshCompressionNote);

        if (_meshCompressionSetting != null && _meshCompressionValue < 0)
            DrawImportNote(paper, $"{id}_meshCompression_note", _meshCompressionNote);
    }

    private void ReadMeshCompressionSetting(EchoObject settings)
    {
        _meshCompressionSetting = settings.TryGet("meshCompression", out var stored) ? stored.Clone() : null;
        if (_meshCompressionSetting == null)
        {
            _meshCompressionValue = 0;
            _meshCompressionCaption = "Off";
            _meshCompressionNote = "";
            return;
        }

        if (_meshCompressionSetting.TagType != EchoType.Int || _meshCompressionSetting.IntValue is < 0 or > 3)
        {
            _meshCompressionValue = -1;
            _meshCompressionCaption = "Invalid mesh compression";
            _meshCompressionNote = "Invalid meshCompression retained: " + _meshCompressionSetting.WriteToString()
                + ". Choose a supported option to repair it.";
            return;
        }

        _meshCompressionValue = _meshCompressionSetting.IntValue;
        _meshCompressionCaption = _meshCompressionValue switch
        {
            0 => "Off",
            1 => "Low",
            2 => "Medium",
            _ => "High",
        };
        _meshCompressionNote = "";
    }

    private void SetMeshCompressionSetting(ModelImportSettingsSession session, int value)
    {
        if (!Owns(session) || value is < 0 or > 3 || value == _meshCompressionValue) return;
        _meshCompressionSetting = new EchoObject(value);
        _meshCompressionValue = value;
        _meshCompressionCaption = value switch
        {
            0 => "Off",
            1 => "Low",
            2 => "Medium",
            _ => "High",
        };
        _meshCompressionNote = "";
        SettingsChanged(session);
    }
}
