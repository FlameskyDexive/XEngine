// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(AnimationClip))]
public class AnimationClipAssetEditor : AssetImporterEditor
{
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

    internal static bool TrySelectSourceModelAnimationTab(Guid clipGuid)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null || clipGuid == Guid.Empty || !db.TryGetParentGuid(clipGuid, out Guid parentGuid))
            return false;

        AssetEntry? parentEntry = db.GetEntry(parentGuid);
        if (parentEntry == null)
            return false;

        if (!IsAseprite(parentEntry.Path))
            ModelAssetEditor.StartupTab = ModelImportTab.Animation;
        Selection.Select(new ContentItem
        {
            Name = Path.GetFileName(parentEntry.Path),
            RelativePath = parentEntry.Path,
            Guid = parentEntry.Guid,
            TypeLabel = parentEntry.MainAssetType?.Name ?? "PrefabAsset",
        });
        Selection.Ping(parentEntry.Guid);
        return true;
    }

    private static bool IsAseprite(string path)
        => path.EndsWith(".ase", StringComparison.OrdinalIgnoreCase) ||
           path.EndsWith(".aseprite", StringComparison.OrdinalIgnoreCase);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid)
        {
            _currentGuid = entry.Guid;
            _dirty = false;
        }

        id = $"{id}_{entry.Guid:N}";
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.Film}  Animation Clip").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();

        var clip = asset as AnimationClip;
        if (clip == null)
        {
            Origami.Label(paper, $"{id}_none", "AnimationClip failed to load.").Show();
            return;
        }

        Guid clipGuid = clip.AssetID != Guid.Empty ? clip.AssetID : entry.Guid;
        bool isImportedSubAsset = EditorAssetBackend.Instance?.TryGetParentGuid(clipGuid, out _) == true;
        bool isReadOnly = isImportedSubAsset || Application.IsPlaying || ProjectPanel.IsReadOnlyPackageAsset(entry.Path);

        if (isImportedSubAsset)
        {
            var db = EditorAssetBackend.Instance!;
            bool spriteSource = db.TryGetParentGuid(clipGuid, out Guid parent) &&
                                db.GetEntry(parent) is { } source && IsAseprite(source.Path);
            paper.Box($"{id}_readonly_banner").Height(UnitValue.Auto).Margin(8, 8, 4, 4).Padding(6, 4)
                .BackgroundColor(EditorTheme.Field).Rounded(3)
                .Text(spriteSource
                    ? "Imported clip. Edit the source in Aseprite or save a copy in Window → 2D → Sprite Animation."
                    : "Imported animation clips are read-only. Edit clip settings in the source model's Animation tab.", EditorTheme.DefaultFont!)
                .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink400)
                .Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();
            Origami.Button(paper, $"{id}_select_source_model", spriteSource ? "Select Aseprite Source" : "Select Source Model (Animation Tab)",
                () => TrySelectSourceModelAnimationTab(clipGuid)).Show();
        }

        using (Origami.BeginReadOnlyScope(isReadOnly))
        {
            EditorGUI.Row(paper, $"{id}_len", "Length", () =>
                Origami.NumericField(paper, $"{id}_len_v", clip.Duration, v =>
                {
                    if (isReadOnly) return;
                    clip.Duration = v;
                    _dirty = true;
                }).Show());

            EditorGUI.Row(paper, $"{id}_fps", "Frame Rate", () =>
                Origami.NumericField(paper, $"{id}_fps_v", clip.FrameRate, v =>
                {
                    if (isReadOnly) return;
                    clip.FrameRate = v;
                    _dirty = true;
                }).Show());
            if (clip.FrameRate == 0f)
                Origami.Label(paper, $"{id}_fps_unknown", "Frame rate unknown.").Show();

            EditorGUI.Row(paper, $"{id}_wrap", "Wrap Mode", () =>
                Origami.EnumDropdown(paper, $"{id}_wrap_v", clip.Wrap, v =>
                {
                    if (isReadOnly) return;
                    clip.Wrap = v;
                    _dirty = true;
                }).Show());

            EditorGUI.Row(paper, $"{id}_loop", "Loop Time", () =>
                Origami.Toggle(paper, $"{id}_loop_v", clip.LoopTime, v =>
                {
                    if (isReadOnly) return;
                    clip.LoopTime = v;
                    _dirty = true;
                }).Show());

            if (clip.LoopTime)
            {
                using (paper.Column($"{id}_loop_sub").Height(UnitValue.Auto).Padding(14, 0, 0, 0).Enter())
                {
                    EditorGUI.Row(paper, $"{id}_loop_pose", "Loop Pose", () =>
                        Origami.Toggle(paper, $"{id}_loop_pose_v", clip.LoopPose, v =>
                        {
                            if (isReadOnly) return;
                            clip.LoopPose = v;
                            _dirty = true;
                        }).Show());

                    EditorGUI.Row(paper, $"{id}_cycle_offset", "Cycle Offset", () =>
                        Origami.NumericField(paper, $"{id}_cycle_offset_v", clip.CycleOffset, v =>
                        {
                            if (isReadOnly) return;
                            clip.CycleOffset = v;
                            _dirty = true;
                        }).Show());
                }
            }

            string rootPolicy = clip.RootMotionPolicy switch
            {
                ClipRootMotionPolicy.LegacyAutomatic => "Legacy Automatic (path, then automatic fallback)",
                ClipRootMotionPolicy.ExplicitBone when clip.RootBonePath == "."
                    => "Explicit Model Root (movement and rotation; no fallback)",
                ClipRootMotionPolicy.ExplicitBone => "Explicit Bone (exact path; no fallback)",
                ClipRootMotionPolicy.Disabled => "Disabled (path curves: no extraction or in-place root pin)",
                _ => $"Unknown ({(int)clip.RootMotionPolicy}); extraction and root pin disabled",
            };
            if (clip.IsHumanoid)
                rootPolicy += ". Humanoid muscle playback uses Avatar/TDoF root handling.";
            paper.Box($"{id}_rootPolicy").Height(UnitValue.Auto).Margin(8, 8, 2, 6)
                .Text("Root Motion: " + rootPolicy, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();

            EditorGUI.Row(paper, $"{id}_root", "Root Bone Path", () =>
                Origami.TextField(paper, $"{id}_root_v", clip.RootBonePath ?? "", v =>
                {
                    if (isReadOnly) return;
                    clip.RootBonePath = string.IsNullOrEmpty(v) ? null : v;
                    _dirty = true;
                }).Show());

            // Authored events are persisted by AnimationClip.Serialize. Keep the Inspector honest about
            // the current clip rather than showing the old pre-v1.2 limitation string. Unity exposes the
            // event list in the clip Inspector; these fields edit the same serialized structures consumed
            // by AnimationClipPlayable.
            Origami.Header(paper, $"{id}_events_header", $"Events ({clip.Events.Count})").Show();
            for (int i = 0; i < clip.Events.Count; i++)
            {
                int index = i;
                AnimationClipEvent authored = clip.Events[index];
                string eventId = $"{id}_event_{index}";
                EditorGUI.Row(paper, $"{eventId}_time", $"{index}: Time", () =>
                    Origami.NumericField<float>(paper, $"{eventId}_time_v", authored.Time, value =>
                    {
                        if (isReadOnly || index >= clip.Events.Count) return;
                        authored.Time = Math.Clamp(value, 0f, Math.Max(0f, clip.Duration));
                        clip.Events[index] = authored;
                        _dirty = true;
                    }).Show());
                EditorGUI.Row(paper, $"{eventId}_function", "Function", () =>
                    Origami.TextField(paper, $"{eventId}_function_v", authored.FunctionName ?? "", value =>
                    {
                        if (isReadOnly || index >= clip.Events.Count) return;
                        authored.FunctionName = value ?? "";
                        clip.Events[index] = authored;
                        _dirty = true;
                    }).Show());
                EditorGUI.Row(paper, $"{eventId}_float", "Float Param", () =>
                    Origami.NumericField<float>(paper, $"{eventId}_float_v", authored.FloatParam, value =>
                    {
                        if (isReadOnly || index >= clip.Events.Count) return;
                        authored.FloatParam = value;
                        clip.Events[index] = authored;
                        _dirty = true;
                    }).Show());
                EditorGUI.Row(paper, $"{eventId}_int", "Int Param", () =>
                    Origami.NumericField<int>(paper, $"{eventId}_int_v", authored.IntParam, value =>
                    {
                        if (isReadOnly || index >= clip.Events.Count) return;
                        authored.IntParam = value;
                        clip.Events[index] = authored;
                        _dirty = true;
                    }).Show());
                EditorGUI.Row(paper, $"{eventId}_string", "String Param", () =>
                    Origami.TextField(paper, $"{eventId}_string_v", authored.StringParam ?? "", value =>
                    {
                        if (isReadOnly || index >= clip.Events.Count) return;
                        authored.StringParam = value ?? "";
                        clip.Events[index] = authored;
                        _dirty = true;
                    }).Show());
                if (!isReadOnly)
                {
                    Origami.Button(paper, $"{eventId}_remove", $"{EditorIcons.Trash}  Remove Event", () =>
                    {
                        if (index >= 0 && index < clip.Events.Count)
                        {
                            clip.Events.RemoveAt(index);
                            _dirty = true;
                        }
                    }).Show();
                }
            }
            if (!isReadOnly)
            {
                Origami.Button(paper, $"{id}_add_event", $"{EditorIcons.Plus}  Add Event", () =>
                {
                    clip.Events.Add(new AnimationClipEvent { Time = 0f, FunctionName = "" });
                    _dirty = true;
                }).Show();
            }
        }

        Origami.Button(paper, $"{id}_open", "Open Animation Window",
            () => AnimationAssetEditorUtil.OpenAnimationWindow(clip)).Show();

        if (!_dirty || isReadOnly)
            return;

        Origami.Separator(paper, $"{id}_sep_save").Show();
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save Asset",
            () =>
            {
                if (AnimationAssetEditorUtil.Save(clip, entry))
                    _dirty = false;
            }).Show();
    }
}
