using System;
using System.Globalization;
using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private bool _smoothingSupported;
    private EchoObject? _normalSmoothingSource;
    private EchoObject? _normalSmoothingAngle;
    private int _normalSmoothingSourceValue = -1;
    private float _normalSmoothingAngleValue = 60;
    private string _normalSmoothingCaption = "Current smoothing policy";
    private string _normalSmoothingNote = "";
    private string _normalSmoothingAngleNote = "";
    private string _normalSmoothingDisabledNote = "";
    private string _normalSmoothingTooltip = "";
    private string _normalSmoothingInactiveAngleNote = "";
    private static readonly int[] NormalSmoothingOptions = [0, 1, 2, 3];
    private bool HasSmoothingOverride => _normalSmoothingSource != null || _normalSmoothingAngle != null;
    private bool UsesSourceNormalPolicy => HasSmoothingOverride || HasExplicitShapeNormalPolicy;
    private bool SmoothingAngleActive => _normalSmoothingSource == null || _normalSmoothingSourceValue is 0 or 2;

    private void DrawNormalSmoothingSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        if (!_smoothingSupported)
            DrawImportNote(paper, $"{id}_smoothing_support", "Smoothness Source: FBX and OBJ only. Other formats retain their existing calculation.");
        else if (_normalImportValue == 2)
            DrawImportNote(paper, $"{id}_smoothing_disabled", _normalSmoothingDisabledNote);
        else
        {
            EditorGUI.Row(paper, $"{id}_smoothing", "Smoothness Source", () =>
                Origami.Dropdown<int>(paper, $"{id}_smoothing_v", _normalSmoothingSourceValue,
                    v => SetNormalSmoothingSource(session, v), NormalSmoothingOptions)
                    .Display(static v => NormalSmoothingName(v)).Placeholder(_normalSmoothingCaption)
                    .TriggerText(_normalSmoothingCaption)
                    .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                    .PopoverWidth(240).Show(), tooltip: _normalSmoothingTooltip);
            if (SmoothingAngleActive)
            {
                EditorGUI.Row(paper, $"{id}_smoothingAngle", "Smoothing Angle", () =>
                {
                    Origami.Slider(paper, $"{id}_smoothingAngle_v", _normalSmoothingAngleValue,
                        v => SetNormalSmoothingAngle(session, v), 0, 180).Format("0.##").ValueWidth(48).Show();
                    if (paper.IsElementHovered(paper.CurrentParent.Data.ID))
                        Origami.ShowTooltip(paper.CurrentParent.Data.ID, _normalSmoothingAngleNote);
                });
            }
            else if (_normalSmoothingAngle == null || EditorModelImporter.TryReadSmoothingAngle(_normalSmoothingAngle, out _))
                DrawImportNote(paper, $"{id}_smoothingAngle_inactive", _normalSmoothingInactiveAngleNote);
        }
        if (_normalSmoothingSource != null && (_normalSmoothingSourceValue < 0 || !_smoothingSupported))
            DrawImportNote(paper, $"{id}_smoothing_note", _normalSmoothingNote);
        if (_normalSmoothingAngle != null && !EditorModelImporter.TryReadSmoothingAngle(_normalSmoothingAngle, out _))
            DrawImportNote(paper, $"{id}_smoothingAngle_note", _normalSmoothingAngleNote);
        if (HasSmoothingOverride && _normalImportValue != 2)
            paper.Box($"{id}_smoothing_clear").Height(24).Width(UnitValue.Auto)
                .Margin(8, 8, 2, 6).Padding(8, 8, 0, 0)
                .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Text("Clear Smoothing Override", EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleCenter)
                .OnClick(0, (_, _) => ClearNormalSmoothing(session));
    }

    private void SetNormalSmoothingSource(ModelImportSettingsSession session, int source)
    {
        if (!Owns(session) || !_smoothingSupported || _normalImportValue == 2 || source is < 0 or > 3) return;
        _normalSmoothingSource = new EchoObject(source);
        SmoothingSettingsChanged(session);
    }

    private void SetNormalSmoothingAngle(ModelImportSettingsSession session, float angle)
    {
        if (!Owns(session) || !_smoothingSupported || _normalImportValue == 2 || !SmoothingAngleActive
            || !float.IsFinite(angle) || angle is < 0 or > 180) return;
        _normalSmoothingAngle = new EchoObject(angle);
        SmoothingSettingsChanged(session);
    }

    private void ClearNormalSmoothing(ModelImportSettingsSession session)
    {
        if (!Owns(session) || _normalImportValue == 2) return;
        _normalSmoothingSource = null;
        _normalSmoothingAngle = null;
        SmoothingSettingsChanged(session);
    }

    private void SmoothingSettingsChanged(ModelImportSettingsSession session)
    {
        RefreshNormalSmoothingCaption();
        RefreshNormalCalculationCaption();
        SettingsChanged(session);
    }

    private static string NormalSmoothingName(int source) => source switch
    {
        0 => "Prefer Smoothing Groups", 1 => "From Smoothing Groups",
        2 => "From Angle", 3 => "None", _ => "Current smoothing policy",
    };

    private void RefreshNormalSmoothingCaption()
    {
        _normalSmoothingSourceValue = _normalSmoothingSource?.TagType == EchoType.Int
            && _normalSmoothingSource.IntValue is >= 0 and <= 3 ? _normalSmoothingSource.IntValue : -1;
        if (_normalSmoothingSource == null)
        {
            _normalSmoothingCaption = UsesSourceNormalPolicy ? "Prefer Smoothing Groups (default)" : "Current smoothing policy";
            _normalSmoothingNote = UsesSourceNormalPolicy
                ? "No source override. Source normal policy defaults to Prefer Smoothing Groups."
                : "No smoothing override. Existing calculation is retained. Choose a source or angle to enable explicit smoothing.";
        }
        else if (_normalSmoothingSourceValue < 0)
        {
            _normalSmoothingCaption = "Invalid smoothing source";
            _normalSmoothingNote = "Unsupported normalSmoothingSource: " + _normalSmoothingSource.WriteToString()
                + ". Choose a source or clear the override to repair.";
        }
        else
        {
            _normalSmoothingCaption = NormalSmoothingName(_normalSmoothingSourceValue);
            _normalSmoothingNote = _normalSmoothingSourceValue switch
            {
                0 => "Uses source smoothing groups when present, otherwise the angle. Affects generated normals only.",
                1 => "Uses source smoothing groups; absent groups leave polygons separate. Angle is retained and inactive.",
                2 => "Uses the angle across connected polygon edges. Affects generated normals only.",
                _ => "Keeps separate source polygon normals. Normals remain included; angle is inactive.",
            };
        }
        bool validAngle = _normalSmoothingAngle == null
            || EditorModelImporter.TryReadSmoothingAngle(_normalSmoothingAngle, out _);
        _normalSmoothingAngleValue = 60;
        if (validAngle && _normalSmoothingAngle != null)
            EditorModelImporter.TryReadSmoothingAngle(_normalSmoothingAngle, out _normalSmoothingAngleValue);
        _normalSmoothingAngleNote = !validAngle
            ? "Invalid normalSmoothingAngle retained: " + _normalSmoothingAngle!.WriteToString() + ". Choose an angle from 0 to 180 or clear the override."
            : "Smoothing Angle: " + _normalSmoothingAngleValue.ToString("0.##", CultureInfo.InvariantCulture)
                + (_normalSmoothingAngle == null ? " (default when explicit smoothing is enabled)." : " degrees.");
        if (!_smoothingSupported && HasSmoothingOverride)
            _normalSmoothingNote = "Stored smoothing override is unsupported for this format. Clear it to restore import. " + _normalSmoothingNote;
        _normalSmoothingDisabledNote = "Smoothness Source: " + _normalSmoothingCaption + " (Normals disabled; preferences retained).";
        _normalSmoothingTooltip = _normalSmoothingCaption + ". " + _normalSmoothingNote;
        _normalSmoothingInactiveAngleNote = "Smoothing Angle: " + _normalSmoothingAngleValue.ToString("0.##", CultureInfo.InvariantCulture) + " (inactive).";
    }
}
