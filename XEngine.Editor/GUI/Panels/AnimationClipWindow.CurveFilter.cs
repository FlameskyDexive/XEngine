using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    internal readonly record struct CurveBinding(string Path, AnimationClipEditorModel.Channel Channel,
        int Component, AnimationCurve Curve, string TypeName = "", string Property = "", object? Track = null, bool Boolean = false);

    private readonly List<CurveBinding> _eligibleCurves = new();
    private readonly List<CurveBinding> _displayedCurves = new();
    private AnimationClip? _curveClip;
    private GameObject? _curveRoot;
    private string? _curveSearch, _curveRootName, _curveSelectedPath;
    private int _curveContent = -1, _curveBoneCount = -1;
    private int _curveScalarRevision = -1, _curveGenericCount = -1, _curveShapeCount = -1;
    private string? _curveSelectedType, _curveSelectedProperty;
    private long _curveSelection = -1, _curveScene = -1;
    private bool _curveFilter, _curveAll, _curveActiveDirty = true;
    private AnimationClipEditorModel.Channel _curveSelectedChannel;
    private int _curveSelectedComponent;
    private float _curveSelectedTime = float.NaN;
    private readonly List<AnimationClipEditorModel.KeyRef> _curveSelectedKeys = new();
    internal int CurveFilterBuilds { get; private set; }
    internal int CurveContextRevision { get; private set; }
    internal IReadOnlyList<CurveBinding> DisplayedCurves { get { EnsureCurveBindings(); return _displayedCurves; } }

    private string QueryObjectName(string path)
        => path.Length == 0 ? _model.Root?.Name ?? "" : path[(path.LastIndexOf('/') < 0 ? 0 : path.LastIndexOf('/'))..];

    private bool TransformSearchMatches(string path, AnimationClipEditorModel.Channel channel, int component)
    {
        if (!_searchQuery.IsActive) return true;
        string group = AnimationClipEditorModel.ChannelLabel(channel);
        string raw = channel switch { AnimationClipEditorModel.Channel.Position => "m_LocalPosition", AnimationClipEditorModel.Channel.Scale => "m_LocalScale", _ => "m_LocalRotation" };
        string suffix = "." + "xyzw"[component];
        return _searchQuery.Matches(QueryObjectName(path), "Transform", "Transform." + group + suffix,
            "Transform." + group, group + suffix, "Transform." + raw + suffix, "Transform." + raw);
    }

    private void EnsureCurveBindings()
    {
        ReconcileReadOnlyVisibility();
        var clip = _model.Clip is { IsDisposed: false } live ? live : null;
        bool rebuild = !ReferenceEquals(_curveClip, clip) || !ReferenceEquals(_curveRoot, _model.Root)
            || _curveContent != _model.ContentStamp || _curveSearch != _hierarchySearch
            || _curveFilter != _filterBySelection || _curveRootName != _model.Root?.Name
            || _curveSelection != Selection.ChangeVersion || _curveScene != EditorSceneManager.ChangeVersion
            || _curveBoneCount != (clip?.Bones.Count ?? 0) || _curveScalarRevision != _model.ScalarStructureRevision
            || _curveGenericCount != (clip?.GenericCurves.Count ?? 0) || _curveShapeCount != (clip?.BlendShapes.Count ?? 0);
        if (rebuild)
        {
            _queryRows.Clear();
            _curveClip = clip; _curveRoot = _model.Root; _curveContent = _model.ContentStamp;
            _curveSearch = _hierarchySearch; _curveFilter = _filterBySelection; _curveRootName = _model.Root?.Name;
            _curveSelection = Selection.ChangeVersion; _curveScene = EditorSceneManager.ChangeVersion;
            _curveBoneCount = clip?.Bones.Count ?? 0; _eligibleCurves.Clear(); CurveFilterBuilds++;
            _curveScalarRevision = _model.ScalarStructureRevision;
            _curveGenericCount = clip?.GenericCurves.Count ?? 0; _curveShapeCount = clip?.BlendShapes.Count ?? 0;
            if (clip != null && !clip.IsDisposed && !ReadOnlyPropertiesHidden)
            {
                for (int b = 0; b < clip.Bones.Count; b++)
                {
                    var bone = clip.Bones[b]; string path = bone.BoneName;
                    if (_filterBySelection && !Selection.IsSelected(_model.ResolveTarget(path)!)) continue;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        var channel = (AnimationClipEditorModel.Channel)ch;
                        int n = AnimationClipEditorModel.FillCurves(bone, channel, _curveBuf);
                        for (int c = 0; c < n; c++)
                            if (_curveBuf[c] is { } curve && TransformSearchMatches(path, channel, c))
                                _eligibleCurves.Add(new(path, channel, c, curve, Track: bone));
                    }
                }
                for (int i = 0; i < clip.GenericCurves.Count; i++)
                {
                    var track = clip.GenericCurves[i];
                    if (track.Curve != null && ScalarMatches(track.Path, AnimationClipEditorModel.Channel.Generic, track.TypeName, track.Property))
                        _eligibleCurves.Add(new(track.Path, AnimationClipEditorModel.Channel.Generic, 0, track.Curve,
                            track.TypeName, track.Property, track, _model.IsBooleanBinding(track.Path, track.TypeName, track.Property)));
                }
                for (int i = 0; i < clip.BlendShapes.Count; i++)
                {
                    var track = clip.BlendShapes[i];
                    if (track.Weight != null && ScalarMatches(track.Path, AnimationClipEditorModel.Channel.BlendShape, "SkinnedMeshRenderer", track.ShapeName))
                        _eligibleCurves.Add(new(track.Path, AnimationClipEditorModel.Channel.BlendShape, 0, track.Weight,
                            "SkinnedMeshRenderer", track.ShapeName, track));
                }
            }
        }
        if (rebuild)
            for (int i = 0; i < _eligibleCurves.Count; i++) IndexQueryBinding(_eligibleCurves[i]);
        bool keysChanged = !_curveSelectedTime.Equals(_model.SelectedKeyframeTime) || _curveSelectedKeys.Count != _model.SelectedKeys.Count;
        for (int i = 0; i < _curveSelectedKeys.Count && !keysChanged; i++)
        {
            var a = _curveSelectedKeys[i]; var b = _model.SelectedKeys[i];
            keysChanged = a.BonePath != b.BonePath || a.Channel != b.Channel || a.Time != b.Time || a.TypeName != b.TypeName || a.Property != b.Property;
        }
        if (!rebuild && !keysChanged && !_curveActiveDirty && _curveSelectedPath == _model.SelectedBonePath
            && _curveSelectedChannel == _model.SelectedChannel && _curveSelectedComponent == _model.SelectedComponentIndex
            && _curveSelectedType == _model.SelectedTypeName && _curveSelectedProperty == _model.SelectedProperty
            && _curveAll == _curveOverlayAll) return;
        _curveActiveDirty = false; _curveSelectedPath = _model.SelectedBonePath;
        _curveSelectedTime = _model.SelectedKeyframeTime; _curveSelectedKeys.Clear(); _curveSelectedKeys.AddRange(_model.SelectedKeys);
        _curveSelectedChannel = _model.SelectedChannel; _curveSelectedComponent = _model.SelectedComponentIndex;
        _curveSelectedType = _model.SelectedTypeName; _curveSelectedProperty = _model.SelectedProperty;
        _curveAll = _curveOverlayAll; _displayedCurves.Clear();
        if (_curveSelectedChannel is AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape
            && (_curveSelectedPath == null || _model.ResolveScalar(_curveSelectedPath, _curveSelectedChannel, _curveSelectedType ?? "", _curveSelectedProperty ?? "") == null))
        { CurveContextRevision++; return; }
        {
            for (int i = 0; i < _eligibleCurves.Count; i++)
            {
                var binding = _eligibleCurves[i];
                if (_curveSelectedPath == binding.Path && (_curveAll || (binding.Channel == _curveSelectedChannel
                    && (_curveSelectedComponent < 0 || binding.Component == _curveSelectedComponent)
                    && (binding.Channel is not (AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape)
                        || (binding.TypeName == _curveSelectedType && binding.Property == _curveSelectedProperty)))))
                    _displayedCurves.Add(binding);
            }
            // Installed Unity uses active wrappers first, then filtered wrappers when no active subset remains.
            if (_displayedCurves.Count == 0 && _curveSelectedChannel is not (AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape))
                _displayedCurves.AddRange(_eligibleCurves);
        }
        CurveContextRevision++;
    }

    private bool ScalarMatches(string path, AnimationClipEditorModel.Channel channel, string type, string property)
    {
        if (_filterBySelection && !Selection.IsSelected(_model.ResolveTarget(path)!)) return false;
        if (!_searchQuery.IsActive) return true;
        string shortType = AnimationSearchQuery.ShortType(type);
        string raw = channel == AnimationClipEditorModel.Channel.BlendShape ? "blendShape." + property : property;
        string group = AnimationSearchQuery.Group(raw);
        return _searchQuery.Matches(QueryObjectName(path), shortType, shortType + "." + raw,
            shortType + "." + group, AnimationSearchQuery.Nicify(shortType) + "." + AnimationSearchQuery.Nicify(raw));
    }

    private bool BindingStillExists(AnimationClip clip, CurveBinding binding) => BindingStillExists(clip, binding, _curveBuf);

    private static bool BindingStillExists(AnimationClip clip, CurveBinding binding, AnimationCurve?[] scratch)
    {
        if (clip.IsDisposed) return false;
        if (binding.Channel == AnimationClipEditorModel.Channel.Generic)
        {
            var track = clip.FindGenericCurve(binding.Path, binding.TypeName, binding.Property);
            return ReferenceEquals(track, binding.Track) && ReferenceEquals(track?.Curve, binding.Curve);
        }
        if (binding.Channel == AnimationClipEditorModel.Channel.BlendShape)
        {
            var track = clip.FindBlendShapeTrack(binding.Path, binding.Property);
            return ReferenceEquals(track, binding.Track) && ReferenceEquals(track?.Weight, binding.Curve);
        }
        var bone = clip.GetBone(binding.Path); if (bone == null) return false;
        int n = AnimationClipEditorModel.FillCurves(bone, binding.Channel, scratch);
        return (binding.Track == null || ReferenceEquals(binding.Track, bone)) && binding.Component >= 0 && binding.Component < n && ReferenceEquals(scratch[binding.Component], binding.Curve);
    }

    private bool IsDisplayed(CurveBinding binding)
    {
        EnsureCurveBindings();
        for (int i = 0; i < _displayedCurves.Count; i++) if (_displayedCurves[i] == binding) return true;
        return false;
    }

    private bool CanEditCurve => _model.Clip is { IsDisposed: false } clip && !_model.ClipIsReadOnly
        && _model.Root is not { IsDisposed: true } && !AnimationWindowBinding.IsReadOnlyClip(clip) && !Application.IsPlaying;

    private bool TrySelectedDisplayedCurve(out CurveBinding binding, out int keyIndex)
    {
        EnsureCurveBindings(); binding = default; keyIndex = -1;
        if (!_model.HasKeyframeSelection) return false;
        for (int i = 0; i < _displayedCurves.Count; i++)
        {
            var item = _displayedCurves[i];
            if (item.Path != _model.SelectedBonePath || item.Channel != _model.SelectedChannel
                || (item.Channel is AnimationClipEditorModel.Channel.Generic or AnimationClipEditorModel.Channel.BlendShape
                    && (item.TypeName != _model.SelectedTypeName || item.Property != _model.SelectedProperty))
                || (_model.SelectedComponentIndex >= 0 && item.Component != _model.SelectedComponentIndex)) continue;
            int index = AnimationClipEditorModel.IndexOfKeyNear(item.Curve, _model.SelectedKeyframeTime);
            if (index < 0) continue;
            binding = item; keyIndex = index; return true;
        }
        return false;
    }

    private void ClearCurveBindings()
    {
        RetireQueryContext();
        RetireSheetQueryInteraction(); _queryRows.Clear();
        CancelScrollView(); _manualValueView = false; _valueViewBindings.Clear();
        if (_curveMenuToken != null) XEngine.OrigamiUI.ContextMenu.CloseOwned(_curveMenuToken);
        _curveMenuToken = null;
        CompleteCurveDrag(); _curveClip = null; _curveRoot = null; _curveContent = -1;
        _eligibleCurves.Clear(); _displayedCurves.Clear(); _curveActiveDirty = true;
        _curveSelectedKeys.Clear();
        _curveFieldIds.Clear();
        _curveClipboard.Clear(); _curveContextEpoch++;
    }

    private int _curveContextEpoch;
    private sealed record CurveTarget(AnimationClip Clip, GameObject? Root, CurveBinding Binding, KeyFrame Key,
        int Epoch, string Search, bool Filter, long Selection, bool Overlay, string? SelectedPath,
        AnimationClipEditorModel.Channel SelectedChannel, int SelectedComponent, string SelectedType, string SelectedProperty);

    private CurveTarget CaptureCurveTarget(CurveBinding binding, int index) => new(_model.Clip!, _model.Root, binding,
        binding.Curve.Keys[index], _curveContextEpoch, _hierarchySearch, _filterBySelection, Selection.ChangeVersion,
        _curveOverlayAll, _model.SelectedBonePath, _model.SelectedChannel, _model.SelectedComponentIndex, _model.SelectedTypeName, _model.SelectedProperty);

    private bool ValidateCurveTarget(CurveTarget target, out int index)
    {
        ReconcileReadOnlyVisibility();
        index = -1;
        if (!CanEditCurve || !ReferenceEquals(target.Clip, _model.Clip) || !ReferenceEquals(target.Root, _model.Root)
            || target.Epoch != _curveContextEpoch || target.Search != _hierarchySearch || target.Filter != _filterBySelection
            || target.Selection != Selection.ChangeVersion || target.Overlay != _curveOverlayAll
            || target.SelectedPath != _model.SelectedBonePath || target.SelectedChannel != _model.SelectedChannel
            || target.SelectedComponent != _model.SelectedComponentIndex || !IsDisplayed(target.Binding)
            || target.SelectedType != _model.SelectedTypeName || target.SelectedProperty != _model.SelectedProperty
            || !AnimationClipEditorModel.Near(_model.SelectedKeyframeTime, target.Key.Position)
            || !BindingStillExists(target.Clip, target.Binding)) return false;
        var keys = target.Binding.Curve.Keys;
        for (int i = 0; i < keys.Count; i++) if (ReferenceEquals(keys[i], target.Key)) { index = i; return true; }
        return false;
    }
}
