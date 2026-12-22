using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _blendShapeDeformPercentSetting;
    private bool _importBlendShapeDeformPercent;
    private string _blendShapeDeformPercentNote = "";

    private void DrawBlendShapeDeformPercentSettings(
        Paper paper, string id, ModelImportSettingsSession session)
    {
        bool invalid = _blendShapeDeformPercentSetting is { TagType: not EchoType.Bool };
        if (_importVisibilitySupported)
            EditorGUI.SettingsToggle(paper, $"{id}_importBlendShapeDeformPercent",
                "Import Deform Percent", _importBlendShapeDeformPercent,
                value => SetBlendShapeDeformPercent(session, value), separator: false,
                tooltip: _blendShapeDeformPercentNote);
        if (invalid || (!_importVisibilitySupported && _blendShapeDeformPercentSetting is not null))
            DrawImportNote(paper, $"{id}_importBlendShapeDeformPercent_note", _blendShapeDeformPercentNote);
    }

    private void SetBlendShapeDeformPercent(ModelImportSettingsSession session, bool enabled)
    {
        bool invalid = _blendShapeDeformPercentSetting is { TagType: not EchoType.Bool };
        if (!Owns(session) || (!_importVisibilitySupported && !invalid)
            || (_blendShapeDeformPercentSetting?.TagType == EchoType.Bool
                && enabled == _importBlendShapeDeformPercent)) return;
        _blendShapeDeformPercentSetting = new EchoObject(enabled);
        RefreshBlendShapeDeformPercentSetting();
        SettingsChanged(session);
    }

    private void ReadBlendShapeDeformPercentSetting(EchoObject settings)
    {
        _blendShapeDeformPercentSetting = settings.TryGet("importBlendShapeDeformPercent", out var value)
            ? value.Clone()
            : null;
        RefreshBlendShapeDeformPercentSetting();
    }

    private void AppendBlendShapeDeformPercentSetting(EchoObject settings)
    {
        if (_blendShapeDeformPercentSetting is not null)
            settings["importBlendShapeDeformPercent"] = _blendShapeDeformPercentSetting.Clone();
    }

    private void RefreshBlendShapeDeformPercentSetting()
    {
        bool valid = _blendShapeDeformPercentSetting is null
            || _blendShapeDeformPercentSetting.TagType == EchoType.Bool;
        _importBlendShapeDeformPercent = _blendShapeDeformPercentSetting?.TagType == EchoType.Bool
            ? _blendShapeDeformPercentSetting.BoolValue
            : _blendShapeDeformPercentSetting is null;
        _blendShapeDeformPercentNote = !valid
            ? "Invalid importBlendShapeDeformPercent retained: "
                + _blendShapeDeformPercentSetting!.WriteToString()
                + ". Choose a value to repair import."
            : !_importVisibilitySupported
                ? "Import Deform Percent is supported for FBX files. The stored preference is retained."
                : "Imports FBX BlendShape DeformPercent as initial renderer weights. When disabled, initial weights are zero; animation curves and mesh frames remain unchanged."
                    + (_blendShapeDeformPercentSetting is null ? " This model uses the legacy default (enabled)." : "");
    }
}
