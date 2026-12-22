using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private EchoObject? _bakeAxisConversionSetting;
    private bool _bakeAxisConversion;
    private string _bakeAxisConversionNote = "";

    private void DrawBakeAxisConversionSettings(
        Paper paper, string id, ModelImportSettingsSession session)
    {
        bool invalid = _bakeAxisConversionSetting is { TagType: not EchoType.Bool };
        if (_importVisibilitySupported)
            EditorGUI.SettingsToggle(paper, $"{id}_bakeAxisConversion",
                "Bake Axis Conversion", _bakeAxisConversion,
                value => SetBakeAxisConversion(session, value), separator: false,
                tooltip: _bakeAxisConversionNote);
        if (invalid || (!_importVisibilitySupported && _bakeAxisConversionSetting?.TagType == EchoType.Bool
                && _bakeAxisConversionSetting.BoolValue))
            DrawImportNote(paper, $"{id}_bakeAxisConversion_note", _bakeAxisConversionNote);
    }

    private void SetBakeAxisConversion(ModelImportSettingsSession session, bool enabled)
    {
        bool invalid = _bakeAxisConversionSetting is { TagType: not EchoType.Bool };
        if (!Owns(session) || (!_importVisibilitySupported && !invalid)
            || (_bakeAxisConversionSetting?.TagType == EchoType.Bool
                && enabled == _bakeAxisConversion)) return;
        _bakeAxisConversionSetting = new EchoObject(enabled);
        RefreshBakeAxisConversionSetting();
        SettingsChanged(session);
    }

    private void ReadBakeAxisConversionSetting(EchoObject settings)
    {
        _bakeAxisConversionSetting = settings.TryGet("bakeAxisConversion", out var value)
            ? value.Clone()
            : null;
        RefreshBakeAxisConversionSetting();
    }

    private void AppendBakeAxisConversionSetting(EchoObject settings)
    {
        if (_bakeAxisConversionSetting is not null)
            settings["bakeAxisConversion"] = _bakeAxisConversionSetting.Clone();
    }

    private void RefreshBakeAxisConversionSetting()
    {
        bool valid = _bakeAxisConversionSetting is null
            || _bakeAxisConversionSetting.TagType == EchoType.Bool;
        _bakeAxisConversion = _bakeAxisConversionSetting?.TagType == EchoType.Bool
            ? _bakeAxisConversionSetting.BoolValue
            : false;
        _bakeAxisConversionNote = !valid
            ? "Invalid bakeAxisConversion retained: " + _bakeAxisConversionSetting!.WriteToString()
                + ". Choose a value to repair import."
            : !_importVisibilitySupported
                ? "Bake Axis Conversion is supported for FBX files. The stored preference is retained."
                : _bakeAxisConversionSetting is null
                    ? "Legacy axis conversion is retained for this existing asset. Choose a value and Apply to use the explicit FBX axis policy. New assets default to off."
                    : "Bake declared FBX axes into geometry and animation. When disabled, keep the source-root axis correction.";
    }
}
