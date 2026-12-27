// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.PropertyEditors;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Rosetta;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(AnimatorController))]
public class AnimatorControllerAssetEditor : AssetImporterEditor
{
    private readonly AssetRefPropertyEditor _mask = new();
    private Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Animation,
        ThumbnailKind: AssetPreviewKind.Animation);

    // Read legacy controllers directly. EffectiveRoot would allocate a synthetic machine on
    // each repaint. Only writing a layer-specific setting should promote the flat graph.
    internal readonly record struct LayerTarget(AnimatorController Controller, int Index, AnimatorController.Layer? Layer)
    {
        internal bool Current => !Controller.IsDisposed && (Layer == null
            ? Index == 0 && Controller.Layers.Count == 0
            : (uint)Index < (uint)Controller.Layers.Count && ReferenceEquals(Controller.Layers[Index], Layer));

        internal string DefaultState => Layer?.Root?.DefaultStateName ?? Layer?.DefaultStateName ?? Controller.DefaultStateName;
        internal int StateCount => Layer?.Root?.States.Count ?? Layer?.States.Count ?? Controller.States.Count;
        internal int TransitionCount => Layer?.Root is { } root
            ? root.Transitions.Count + root.AnyStateTransitions.Count + root.EntryTransitions.Count + root.StateMachineTransitions.Count
            : Layer != null ? Layer.Transitions.Count + Layer.AnyStateTransitions.Count
            : Controller.Transitions.Count + Controller.AnyStateTransitions.Count;

        internal bool Edit(Action<AnimatorController.Layer> change)
        {
            if (!Current || Application.IsPlaying) return false;
            Undo.Snapshot(Controller);
            change(AnimatorControllerEditGraph.MutableLayer(Controller, Index));
            return true;
        }

        internal bool SetDefault(string name)
        {
            if (!Current || Application.IsPlaying || name == DefaultState) return false;
            Undo.Snapshot(Controller);
            AnimatorControllerEditGraph.SetDefaultStateName(Controller, Index, name);
            return true;
        }

        internal bool SetSync(int source)
        {
            if (!Current || Layer == null || source == Layer.SyncedLayerIndex) return false;
            if (source != -1 && ((uint)source >= (uint)Controller.Layers.Count
                || Controller.Layers[source] is not { } candidate
                || !AnimatorLayerEditing.IsSyncSource(Controller, Index, source, candidate))) return false;
            return Edit(layer => layer.SyncedLayerIndex = source);
        }
    }

    internal readonly record struct ParameterTarget(AnimatorController Controller, int Index, AnimatorController.Parameter Parameter)
    {
        internal bool Current => !Controller.IsDisposed
            && (uint)Index < (uint)Controller.Parameters.Count
            && ReferenceEquals(Controller.Parameters[Index], Parameter);

        internal bool SetFloat(float value)
        {
            if (!Current || Application.IsPlaying || Parameter.Type != AnimatorParameterType.Float) return false;
            if (!float.IsFinite(value) || Parameter.DefaultFloat == value) return false;
            Undo.Snapshot(Controller);
            Parameter.DefaultFloat = value;
            return true;
        }

        internal bool SetInt(int value)
        {
            if (!Current || Application.IsPlaying || Parameter.Type != AnimatorParameterType.Int) return false;
            if (Parameter.DefaultInt == value) return false;
            Undo.Snapshot(Controller);
            Parameter.DefaultInt = value;
            return true;
        }

        internal bool SetBool(bool value)
        {
            if (!Current || Application.IsPlaying
                || (Parameter.Type != AnimatorParameterType.Bool && Parameter.Type != AnimatorParameterType.Trigger))
                return false;
            if (Parameter.DefaultBool == value) return false;
            Undo.Snapshot(Controller);
            Parameter.DefaultBool = value;
            return true;
        }
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid)
        {
            _currentGuid = entry.Guid;
            _dirty = false;
        }
        id = $"{id}_{entry.Guid:N}";
        if (asset is not AnimatorController controller || controller.IsDisposed)
        {
            Origami.Label(paper, $"{id}_none", Loc.Get("controller.unavailable")).Show();
            return;
        }

        bool readOnly = Application.IsPlaying || ProjectPanel.IsReadOnlyPackageAsset(entry.Path);
        Origami.Button(paper, $"{id}_open", Loc.Get("controller.open"),
            () => AnimationAssetEditorUtil.OpenAnimatorWindow(controller)).Show();

        using (Origami.BeginReadOnlyScope(readOnly))
        {
            int count = AnimatorControllerEditGraph.EffectiveLayerCount(controller);
            EditorGUI.SectionHeader(paper, $"{id}_lh", $"{Loc.Get("controller.layers")} ({count})");
            for (int i = 0; i < count; i++)
            {
                var layer = controller.Layers.Count == 0 ? null : controller.Layers[i];
                var target = new LayerTarget(controller, i, layer);
                if (!target.Current)
                {
                    Origami.Label(paper, $"{id}_missing_{i}", Loc.Get("controller.missing_layer")).Show();
                    continue;
                }
                string layerId = $"{id}_layer_{i}";
                string label = AnimatorControllerEditGraph.LayerName(controller, i);
                Origami.Foldout(paper, layerId, label).DefaultExpanded(i == 0).AnimateExpansion(false)
                    .Body(() => DrawLayer(paper, layerId, target, entry.Guid));
            }

            EditorGUI.SectionHeader(paper, $"{id}_ph", $"{Loc.Get("controller.parameters")} ({controller.Parameters.Count})");
            for (int i = 0; i < controller.Parameters.Count; i++)
            {
                AnimatorController.Parameter p = controller.Parameters[i];
                var target = new ParameterTarget(controller, i, p);
                string paramId = $"{id}_p_{i}";
                string label = $"{p.Name} ({p.Type})";
                switch (p.Type)
                {
                    case AnimatorParameterType.Float:
                        EditorGUI.Row(paper, paramId, label, () =>
                            Origami.NumericField<float>(paper, $"{paramId}_v", p.DefaultFloat, value =>
                            {
                                if (_currentGuid == entry.Guid && target.SetFloat(value)) _dirty = true;
                            }).Show());
                        break;
                    case AnimatorParameterType.Int:
                        EditorGUI.Row(paper, paramId, label, () =>
                            Origami.NumericField<int>(paper, $"{paramId}_v", p.DefaultInt, value =>
                            {
                                if (_currentGuid == entry.Guid && target.SetInt(value)) _dirty = true;
                            }).Show());
                        break;
                    case AnimatorParameterType.Bool:
                    case AnimatorParameterType.Trigger:
                        EditorGUI.Row(paper, paramId, label, () =>
                            Origami.Toggle(paper, $"{paramId}_v", p.DefaultBool, value =>
                            {
                                if (_currentGuid == entry.Guid && target.SetBool(value)) _dirty = true;
                            }).Show());
                        break;
                    default:
                        Origami.Label(paper, paramId, $"{p.Type}  {p.Name}").Show();
                        break;
                }
            }
        }

        if (_dirty && !readOnly)
            Origami.Button(paper, $"{id}_save", Loc.Get("controller.save"), () =>
            {
                if (_currentGuid == entry.Guid && !controller.IsDisposed && AnimationAssetEditorUtil.Save(controller, entry))
                    _dirty = false;
            }).Show();
    }

    private void DrawLayer(Paper paper, string id, LayerTarget target, Guid guid)
    {
        var layer = target.Layer;
        var controller = target.Controller;
        bool Valid() => _currentGuid == guid && target.Current && !Application.IsPlaying;
        void Edit(Action<AnimatorController.Layer> change)
        {
            if (Valid() && target.Edit(change)) _dirty = true;
        }

        Origami.Label(paper, $"{id}_counts", Loc.Get("controller.root_counts",
            new { states = target.StateCount, transitions = target.TransitionCount })).Show();
        EditorGUI.Row(paper, $"{id}_name", Loc.Get("inspector.name"), () =>
            Origami.TextField(paper, $"{id}_name_v", AnimatorControllerEditGraph.LayerName(controller, target.Index), value =>
            {
                if (!Valid() || string.IsNullOrWhiteSpace(value) || value == AnimatorControllerEditGraph.LayerName(controller, target.Index)) return;
                Undo.Snapshot(controller);
                AnimatorLayerEditing.Rename(controller, target.Index, value);
                _dirty = true;
            }).Show());
        EditorGUI.Row(paper, $"{id}_default", Loc.Get("controller.default"), () =>
            Origami.TextField(paper, $"{id}_default_v", target.DefaultState, value =>
            {
                if (Valid() && target.SetDefault(value ?? "")) _dirty = true;
            }).Show());
        EditorGUI.Row(paper, $"{id}_weight", Loc.Get("controller.weight"), () =>
            Origami.Slider(paper, $"{id}_weight_v", AnimatorLayerEditing.DisplayWeight(layer?.Weight ?? 1f),
                value => Edit(l => l.Weight = AnimatorLayerEditing.DisplayWeight(value)), 0, 1).Small().ValueWidth(38).Show());
        EditorGUI.Row(paper, $"{id}_blend", Loc.Get("controller.blending"), () =>
            Origami.EnumDropdown(paper, $"{id}_blend_v", layer?.Blending ?? AnimatorLayerBlendingMode.Override,
                value => Edit(l => l.Blending = value)).Show());
        _mask.Draw(paper, $"{id}_mask", Loc.Get("controller.mask"), layer?.Mask ?? default(AssetRef<AvatarMask>),
            value => Edit(l => l.Mask = value is AssetRef<AvatarMask> mask ? mask : default), canAssign: Valid);

        if (controller.Layers.Count > 1 || layer?.SyncedLayerIndex >= 0)
        {
            EditorGUI.Row(paper, $"{id}_sync", Loc.Get("controller.sync"), () =>
                Origami.NumericField<int>(paper, $"{id}_sync_v", layer?.SyncedLayerIndex ?? -1, value =>
                {
                    if (Valid() && target.SetSync(value)) _dirty = true;
                }).Show());
            if (layer is { SyncedLayerIndex: >= 0, Blending: AnimatorLayerBlendingMode.Override })
                EditorGUI.Row(paper, $"{id}_timing", Loc.Get("controller.timing"), () =>
                    Origami.Toggle(paper, $"{id}_timing_v", layer.SyncedLayerAffectsTiming,
                        value => Edit(l => l.SyncedLayerAffectsTiming = value)).Show());
        }
        EditorGUI.Row(paper, $"{id}_ik", Loc.Get("controller.ik"), () =>
            Origami.Toggle(paper, $"{id}_ik_v", layer?.IKPass ?? false, value => Edit(l => l.IKPass = value)).Show(),
            Loc.Get("controller.ik_hint"));
    }
}
