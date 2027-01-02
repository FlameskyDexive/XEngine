// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json.Nodes;

using XEngine.Editor.Build;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.PlatformCache;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.GUI;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Scribe;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;

using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

public class BuildSettingsPanel : DockPanel, IScriptReloadCleanup
{
    private UiPaperSubtreeRegion? _bodyPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(4 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(8 * 1024 * 1024);

    public void OnScriptReloadCleanup()
    {
        _bodyPaintRegion?.Dispose();
        _bodyPaintRegion = null;
        _paintRegionPaper = null;
        _buildPlatforms = null;
    }

    public override void OnClosed()
    {
        if (ReferenceEquals(Instance, this)) Instance = null;
        OnScriptReloadCleanup();
    }

    private void AttachPaintRegion(Paper paper)
    {
        if (!Program.SettingsPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _bodyPaintRegion?.Dispose();
            _bodyPaintRegion = null;
            _paintRegionPaper = paper;
        }
        if (_bodyPaintRegion == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            _bodyPaintRegion = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        _bodyPaintRegion.Attach(paper.CurrentParent);
    }

    public static BuildSettingsPanel Instance { get; set; }

    public override XEngine.Vector.Float2 MinimumSize => new(725f, 400f);

    public class BuildStatusReport
    {
        public enum BuildStatusReportType
        {
            Info,
            Progress,
        }

        public LogSeverity Severity;
        public BuildStatusReportType Type;
        public string Message;
        public float Progress; // Only used for Progress type
    }

    public struct BuildPipelineInfo
    {
        public string Name;
        public string Icon;
        public Type BuildPipelineType;
    }

    public static string BuildState = "";

    public static float BuildProgress = 0f;

    public static bool IsBuildRunning => _activeProgress != null && !_activeProgress.IsComplete;

    public override string Title => Loc.Get("panel.build");

    public override string Icon => EditorIconBindings.BuildProfile;

    private BuildSettings _buildSettings;

    private static BuildProgress? _activeProgress;
    private static string? _buildProject;
    private static (bool Success, bool Canceled, TimeSpan Duration, string? LogPath)? _lastBuild;

    private List<BuildPipelineInfo> _buildPlatforms;
    private Guid _restoredActiveProfile;

    private const float HeaderH = 44f;
    private const float FooterH = 56f;
    private const float PlatformW = 400f;

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        _buildSettings ??= EditorRegistries.GetSettings<BuildSettings>();
        _buildPlatforms ??= GetBuildPlatforms();
        Instance ??= this;
        // A layout is only a fallback. Reapplying it every frame undoes profile switches.
        if (_restoredActiveProfile != Guid.Empty)
        {
            if (_buildSettings.ActiveProfileGuid == Guid.Empty && BuildProfileRegistry.Load(_restoredActiveProfile) != null)
                BuildProfileRegistry.SetActive(_buildSettings, _restoredActiveProfile, requestRecompile: false);
            _restoredActiveProfile = Guid.Empty;
        }

        if (_activeProgress?.Result is { } result)
        {
            // Keep only the summary when the build ends, even if the panel was closed during it.
            _lastBuild = (result.Success, result.Canceled, result.Duration, result.LogPath);
            _activeProgress = null;
        }

        if (_activeProgress != null)
        {
            BuildProgress = _activeProgress.ProgressValue;
            var state = _activeProgress.GetState();
            string message = state?.Message ?? string.Empty;
            int newline = message.IndexOf('\n');
            BuildState = _activeProgress.CancellationToken.IsCancellationRequested
                ? Loc.Get("build.canceling")
                : (newline < 0 ? message : message[..newline]).Trim();
        }
        else if (_lastBuild is { } last && _buildProject == Project.Current?.RootPath)
        {
            BuildProgress = last.Success ? 1f : 0f;
            string status = last.Canceled ? "build.canceled" : last.Success ? "build.succeeded" : "build.failed";
            BuildState = Loc.Get(status) + $"  ·  {last.Duration.TotalSeconds:F1}s";
        }
        else
        {
            _lastBuild = null;
            BuildProgress = 0f;
            BuildState = Loc.Get("editor.status_ready");
        }

        float bodyH = Math.Max(120f, height - FooterH);
        bool compact = width < PlatformW + 300f;
        float scenesW = Math.Max(width - PlatformW - 1, 200);

        using (paper.Column("bp_root").Size(width, height).Clip().Enter())
        {
            AttachPaintRegion(paper);
            if (compact)
            {
                float scenesH = Math.Clamp(bodyH * 0.46f, 170f, Math.Max(170f, bodyH - 180f));
                using (paper.Column("bp_body_compact").Width(width).Height(bodyH).Clip().Enter())
                {
                    DrawScenesColumn(paper, font, width, scenesH);
                    paper.Box("bp_hdiv_compact").Width(width).Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
                    DrawPlatformColumn(paper, font, width, Math.Max(160f, bodyH - scenesH - 1));
                }
            }
            else
            {
                using (paper.Row("bp_body").Width(width).Height(bodyH).Clip().Enter())
                {
                    DrawScenesColumn(paper, font, scenesW, bodyH);
                    paper.Box("bp_vdiv").Width(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
                    DrawPlatformColumn(paper, font, PlatformW, bodyH);
                }
            }

            DrawFooter(paper, font, width);
        }
    }

    public override bool SerializeState(JsonObject state)
    {
        state["activeProfileGuid"] = _buildSettings?.ActiveProfileGuid.ToString("D") ?? Guid.Empty.ToString("D");
        state["compactThreshold"] = PlatformW + 300f;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["activeProfileGuid"] is JsonValue value
            && value.TryGetValue<string>(out string? text)
            && Guid.TryParse(text, out Guid guid))
            _restoredActiveProfile = guid;
    }

    // ---------------------------------------------------------------------
    //  LEFT COLUMN Scenes in Build
    // ---------------------------------------------------------------------

    private void DrawScenesColumn(Paper paper, FontFile font, float colW, float bodyH)
    {
        var active = BuildProfileRegistry.GetActive(_buildSettings);
        var list = new BuildSceneList(_buildSettings, active);
        using (paper.Column($"bp_scenes_{active?.Guid:N}").Width(colW).Height(bodyH).Enter())
        {
            HandleSceneDrop(paper, list);
            HeaderStrip(paper, "bp_scenes_h", Loc.Get("build.scenes_header"), font, () =>
            {
                EditorGUI.Chip(paper, "bp_scenes_add", Loc.Get("build.add_open"), () =>
                {
                    var openScenes = EditorSceneManager.OpenScenes;
                    bool addedAny = false;
                    for (int idx = 0; idx < openScenes.Count; idx++)
                    {
                        if (!string.IsNullOrEmpty(openScenes[idx].Path))
                        {
                            AddScene(openScenes[idx].Path);
                            addedAny = true;
                        }
                    }
                    if (!addedAny)
                        AddScene(EditorSceneManager.CurrentScenePath);
                });
                EditorGUI.Chip(paper, "bp_scenes_pick", $"{EditorIcons.Plus}  {Loc.Get("build.add_scene")}", () =>
                {
                    Guid profileGuid = _buildSettings.ActiveProfileGuid;
                    SceneFileCommands.ChooseScenePath(path =>
                    {
                        if (_buildSettings.ActiveProfileGuid == profileGuid) AddScene(path);
                    });
                }, leftGap: 6);
            });

            Origami.ScrollView(paper, "bp_scenes_list", colW, bodyH - HeaderH - 1)
                .Padding(8, 8, 8, 8)
                .Body(() =>
                {
                    var scenes = list.Entries;
                    if (scenes.Count == 0)
                    {
                        paper.Box("bp_scenes_empty").Height(40).Margin(6, 6, 6, 0).IsNotInteractable()
                            .Text(Loc.Get("build.no_scenes"), font)
                            .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.MiddleCenter);
                        return;
                    }

                    // Container element that holds the drag state + per-row layout positions.
                    var listEl = paper.CurrentParent;

                    int buildIndex = 0;
                    for (int i = 0; i < scenes.Count; i++)
                        DrawSceneRow(paper, font, list, i, scenes[i].Enabled ? buildIndex++ : -1, listEl);
                });
        }
    }

    private void DrawSceneRow(Paper paper, FontFile font, BuildSceneList list, int i, int buildIndex, ElementHandle listEl)
    {
        int idx = i;
        var scene = list.Entries[i];
        bool on = scene.Enabled;
        var mono = EditorTheme.FontMono ?? font;

        // The scene GUID is a stable per-row key so Paper element identity survives reorders.
        string sk = scene.SceneGuid.ToString();
        bool beingDragged = paper.GetElementStorage<string>(listEl, "dragSk", null!) == sk;

        string displayName = !string.IsNullOrEmpty(scene.Path)
            ? System.IO.Path.GetFileNameWithoutExtension(scene.Path)
            : sk[..8];

        const float rowH = 28f;

        var rowB = paper.Row($"bp_sc_{sk}").Height(rowH).Rounded(7).Margin(0, 0, 0, 3)
            .Padding(8, 4, 0, 0).RowBetween(8)
            .BackgroundColor(beingDragged || on ? EditorTheme.Selected : Color.Transparent)
            .Hovered.BackgroundColor(on ? EditorTheme.Selected : EditorTheme.Hover).End();

        // Record this row's centre-Y each frame so the drag can pick the nearest drop target.
        rowB.OnPostLayout(idx, (rowIndex, _, r) =>
        {
            var cys = paper.GetElementStorage<List<float>>(listEl, "rowCys", null!);
            if (cys == null) { cys = new List<float>(); paper.SetElementStorage(listEl, "rowCys", cys); }
            while (cys.Count <= rowIndex) cys.Add(0f);
            cys[rowIndex] = (float)(r.Min.Y + r.Size.Y * 0.5f);
        });

        using (rowB.Enter())
        {
            var grip = paper.Box($"bp_sc_{sk}_grip").Width(12)                .Text(EditorIcons.Grip, font).TextColor(beingDragged ? EditorTheme.Ink500 : EditorTheme.Ink300)
                .Hovered.TextColor(EditorTheme.Ink500).End()
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

            grip.OnDragStart(sk, (k, _) => paper.SetElementStorage(listEl, "dragSk", k))
                .OnDragging(sk, (k, _) =>
                {
                    var scenes = list.Entries;
                    int cur = scenes.FindIndex(s => s.SceneGuid.ToString() == k);
                    var cys = paper.GetElementStorage<List<float>>(listEl, "rowCys", null!);
                    if (cur < 0 || cys == null) return;

                    float py = (float)paper.PointerPos.Y;
                    int target = cur; float best = float.MaxValue;
                    for (int t = 0; t < cys.Count && t < scenes.Count; t++)
                    {
                        float d = MathF.Abs(cys[t] - py);
                        if (d < best) { best = d; target = t; }
                    }
                    list.Move(cur, target);
                })
                .OnDragEnd(_ =>
                {
                    paper.SetElementStorage(listEl, "dragSk", (string?)null);
                    list.Save();
                });

            paper.Box($"bp_sc_{sk}_idx").Width(20).IsNotInteractable()
                .Text(buildIndex >= 0 ? buildIndex.ToString() : "-", mono)
                .TextColor(on ? EditorTheme.Ink400 : EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

            using (paper.Row($"bp_sc_{sk}_sww").Width(UnitValue.Auto).Height(UnitValue.Auto).Margin(4, 4, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                Origami.Switch(paper, $"bp_sc_{sk}_sw", scene.Enabled, v =>
                {
                    bool prev = scene.Enabled;
                    list.SetEnabled(idx, v);
                    list.Save();
                    var capturedList = list;
                    Undo.RegisterAssetAction("Toggle Build Scene Enabled",
                        undo: () => { if (idx < capturedList.Entries.Count) { capturedList.SetEnabled(idx, prev); capturedList.Save(); } },
                        redo: () => { if (idx < capturedList.Entries.Count) { capturedList.SetEnabled(idx, v); capturedList.Save(); } },
                        affectsScene: false);
                }).NoLabel().Show();

            paper.Box($"bp_sc_{sk}_nm").IsNotInteractable()
                .Text(displayName, font).TextColor(on ? EditorTheme.Ink500 : EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();

            paper.Box($"bp_sc_{sk}_rm").Width(rowH).Rounded(6)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Text(EditorIcons.Xmark, font).TextColor(EditorTheme.Ink300)
                .Hovered.TextColor(EditorTheme.Red400).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .OnClick(idx, (ci, _) =>
                {
                    if (ci < 0 || ci >= list.Entries.Count) return;
                    var removed = list.Entries[ci];
                    list.RemoveAt(ci);
                    list.Save();
                    var capturedList = list;
                    Undo.RegisterAssetAction("Remove Build Scene",
                        undo: () =>
                        {
                            int insertAt = Math.Clamp(ci, 0, capturedList.Entries.Count);
                            capturedList.Entries.Insert(insertAt, removed);
                            capturedList.Save();
                        },
                        redo: () =>
                        {
                            if (ci < capturedList.Entries.Count && capturedList.Entries[ci].SceneGuid == removed.SceneGuid)
                            {
                                capturedList.RemoveAt(ci);
                                capturedList.Save();
                            }
                        },
                        affectsScene: false);
                });
        }
    }

    private static void HandleSceneDrop(Paper paper, BuildSceneList list)
    {
        if (!paper.IsParentHovered || DragDrop.Payload is not AssetDragPayload payload ||
            EditorAssetBackend.Instance is not { } db) return;

        if (DragDrop.IsDragging)
            DragDrop.SetVisualMode(paper, Array.Exists(payload.AssetGuids, id => BuildSceneList.IsScene(db.GetEntry(id)))
                ? DragVisualMode.Copy : DragVisualMode.Rejected);
        if (!DragDrop.IsDropFrameFor(paper)) return;

        bool added = false;
        foreach (Guid id in payload.AssetGuids)
            if (db.GetEntry(id) is { } entry) added |= list.TryAdd(entry);
        DragDrop.EndDrag();
        if (added) list.Save();
    }

    private void AddScene(string? path)
    {
        var entry = path == null ? null : EditorAssetBackend.Instance?.GetEntry(path);
        if (entry == null || !BuildSceneList.IsScene(entry))
        {
            Toasts.Warning(Loc.Get("build.toast_not_saved"), Loc.Get("build.toast_not_saved_msg"));
            return;
        }

        var list = new BuildSceneList(_buildSettings, BuildProfileRegistry.GetActive(_buildSettings));
        if (!list.TryAdd(entry))
        {
            Toasts.Warning(Loc.Get("build.toast_already"), Loc.Get("build.toast_already_msg"));
            return;
        }

        list.Save();
    }

    private void TryStartBuild(Paper paper, bool andRun, BuildProfileHandle? profile = null)
    {
        if (IsBuildRunning || PlayerBuildLifecycle.IsPlayerBuildInProgress)
        {
            Toasts.Warning(Loc.Get("build.toast_build_running"), Loc.Get("build.toast_build_running_msg"));
            return;
        }

        if (Project.Current is not { } project) return;
        var context = profile is { } handle
            ? BuildInvocationContext.FromProfile(project, _buildSettings, handle)
            : BuildInvocationContext.FromActive(project, _buildSettings);
        if (BuildSceneList.CountEnabled(context.Options.Scenes) == 0)
        {
            Toasts.Warning(Loc.Get("build.toast_no_scenes"), Loc.Get("build.toast_no_scenes_msg"));
            return;
        }

        if (string.Equals(context.PipelineId, "xengine.desktop", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var output = DesktopBuildOutput.Resolve(context);
                if (output.RequiresOverwrite())
                {
                    ConfirmOverwrite(paper, output.PlayerPath, () =>
                    {
                        if (!ReferenceEquals(Project.Current, project) || IsBuildRunning ||
                            PlayerBuildLifecycle.IsPlayerBuildInProgress) return;
                        TrackBuild(ProjectBuilder.StartBuildAsync(context, andRun, output));
                    });
                    return;
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Toasts.Warning(Loc.Get("build.output_dir"), ex.Message);
                return;
            }
        }

        TrackBuild(ProjectBuilder.StartBuildAsync(context, andRun));
    }

    private static void ConfirmOverwrite(Paper paper, string playerPath, Action onOverwrite)
    {
        var dialog = new DialogModal
        {
            Title = Loc.Get("build.overwrite_title"),
            Width = 480,
            DrawContent = p =>
            {
                p.Box("bp_existing_player").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Text(playerPath, EditorTheme.DefaultFont).FontSize(EditorTheme.FontSize)
                    .TextColor(EditorTheme.Ink500).Wrap(TextWrapMode.Wrap);
                p.Box("bp_overwrite_message").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Text(Loc.Get("build.overwrite_message"), EditorTheme.DefaultFont)
                    .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink400).Wrap(TextWrapMode.Wrap);
            }
        };
        dialog.Button(Loc.Get("common.cancel"), () => Modal.Remove(dialog));
        dialog.Button(Loc.Get("project.overwrite"), () =>
        {
            if (!Modal.IsTopmost(dialog, paper)) return;
            Modal.Remove(dialog);
            onOverwrite();
        }, OrigamiVariant.Warning);
        Modal.Push(dialog, paper);
    }

    private static void TrackBuild(BuildProgress? progress)
    {
        if (progress == null) return;
        _buildProject = Project.Current?.RootPath;
        _lastBuild = null;
        _activeProgress = progress;
    }

    // ---------------------------------------------------------------------
    //  RIGHT COLUMN Platform + build configuration
    // ---------------------------------------------------------------------

    private void DrawPlatformColumn(Paper paper, FontFile font, float colW, float bodyH)
    {
        using (paper.Column("bp_plat").Width(colW).Height(bodyH).Enter())
        {
            HeaderStrip(paper, "bp_plat_h", Loc.Get("buildprofile.header"), font, () =>
                EditorGUI.Chip(paper, "bp_prof_add", $"{EditorIcons.Plus}  {Loc.Get("buildprofile.add")}",
                    () => BuildProfileCreateDialog.Open(created =>
                        BuildProfileRegistry.SetActive(_buildSettings, created.Guid))));

            Origami.ScrollView(paper, "bp_plat_scroll", colW, bodyH - HeaderH - 1).Body(() =>
            {
                DrawProfileList(paper, font);
                DrawActiveProfileSettings(paper, font);

                EditorGUI.SectionHeader(paper, "bp_cfg_h", Loc.Get("build.configuration"));

                EditorGUI.SettingsRow(paper, "bp_cfg_config", Loc.Get("build.configuration"), () =>
                    Origami.EnumDropdown(paper, "bp_cfg_config_v", _buildSettings.Config,
                        v => { _buildSettings.Config = v; EditorRegistries.SaveSettings(); }).Show(), separator: false);

                EditorGUI.SettingsRow(paper, "bp_cfg_out", Loc.Get("build.output_dir"), () =>
                    Origami.TextField(paper, "bp_cfg_out_v", _buildSettings.OutputDirectory,
                        v => { _buildSettings.OutputDirectory = v; EditorRegistries.SaveSettings(); }).Show(), separator: false);

                EditorGUI.SettingsRow(paper, "bp_cfg_pkg", Loc.Get("build.asset_packaging"), () =>
                    Origami.EnumDropdown(paper, "bp_cfg_pkg_v", _buildSettings.PackagingMode,
                        v => { _buildSettings.PackagingMode = v; EditorRegistries.SaveSettings(); }).Show(), separator: false);

                EditorGUI.SettingsRow(paper, "bp_cfg_asset", Loc.Get("build.asset_export"), () =>
                    Origami.EnumDropdown(paper, "bp_cfg_asset_v", _buildSettings.AssetMode,
                        v => { _buildSettings.AssetMode = v; EditorRegistries.SaveSettings(); }).Show(), separator: false);

                if (_buildSettings.PackagingMode == AssetPackagingMode.XEnginePak)
                    EditorGUI.SettingsRow(paper, "bp_cfg_pak", Loc.Get("build.max_pak_size"), () =>
                        Origami.IntSlider(paper, "bp_cfg_pak_v", _buildSettings.MaxPakSizeMB,
                            v => { _buildSettings.MaxPakSizeMB = v; EditorRegistries.SaveSettings(); },
                            256, 4096).Show(), separator: false);

                DrawPlatformCacheSection(paper, font);

                paper.Box("bp_plat_pad").Height(12);
            });
        }
    }

    // ---------------------------------------------------------------------
    //  Build profiles
    // ---------------------------------------------------------------------

    private void DrawProfileList(Paper paper, FontFile font)
    {
        List<BuildProfileHandle> profiles = BuildProfileRegistry.LoadAll();

        using (paper.Column("bp_proflist").Height(UnitValue.Auto).Padding(10, 10, 10, 6).ColBetween(4).Enter())
        {
            if (profiles.Count == 0)
            {
                paper.Box("bp_prof_empty").Height(52).IsNotInteractable()
                    .Text(Loc.Get("buildprofile.empty"), font)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter);
                return;
            }

            for (int i = 0; i < profiles.Count; i++)
                DrawProfileRow(paper, font, profiles[i]);
        }
    }

    private void DrawProfileRow(Paper paper, FontFile font, BuildProfileHandle handle)
    {
        bool active = _buildSettings.ActiveProfileGuid == handle.Guid;
        bool cacheChecked = _buildSettings.PlatformCache.IsProfileCached(handle.Guid);
        string key = handle.Guid.ToString("N");
        string platform = BuildProfileRegistry.ResolvePipelineDisplayName(handle.Profile.PipelineId);
        PlatformCacheTargetStatus? cacheStatus = cacheChecked
            ? ResolveCacheStatusForProfile(handle)
            : null;

        using (paper.Row($"bp_prof_{key}").Height(38).Rounded(8).Padding(8, 8, 0, 0).RowBetween(6)
            .BackgroundColor(active ? EditorTheme.Selected : EditorTheme.Glass)
            .BorderColor(active ? EditorTheme.Accent : EditorTheme.BorderSoft).BorderWidth(1)
            .Hovered.BorderColor(active ? EditorTheme.Accent : EditorTheme.BorderStrong).End()
            .OnClick(handle.Guid, (g, _) => BuildProfileRegistry.SetActive(_buildSettings, g))
            .Enter())
        {
            paper.Box($"bp_prof_{key}_chk").Width(16).Height(16).Rounded(4)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .BackgroundColor(cacheChecked ? EditorTheme.Accent : Color.Transparent)
                .BorderColor(cacheChecked ? EditorTheme.Accent : EditorTheme.BorderStrong).BorderWidth(1)
                .Tooltip(Loc.Get("buildcache.profile_toggle_tip"))
                .Text(cacheChecked ? EditorIcons.Check : string.Empty, font)
                .TextColor(EditorTheme.AccentText)
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .OnClick(handle.Guid, (g, _) =>
                {
                    bool next = !_buildSettings.PlatformCache.IsProfileCached(g);
                    if (_buildSettings.PlatformCache.SetProfileCached(g, next))
                        EditorRegistries.SaveSettings();
                });

            paper.Box($"bp_prof_{key}_ic").Width(16).IsNotInteractable()
                .Text(ResolveProfileIcon(handle.Profile.PipelineId), font)
                .TextColor(active ? EditorTheme.Ink500 : EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            using (paper.Column($"bp_prof_{key}_c").Height(30)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).ColBetween(1).Enter())
            {
                paper.Box($"bp_prof_{key}_nm").Height(15).IsNotInteractable()
                    .Text(handle.DisplayName, font)
                    .TextColor(active ? EditorTheme.Ink500 : EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();

                paper.Box($"bp_prof_{key}_pl").Height(14).IsNotInteractable()
                    .Text(platform, font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            }

            if (cacheStatus != null)
            {
                (string badgeText, Color badgeBg, Color badgeFg) = FormatCacheBadge(cacheStatus);
                paper.Box($"bp_prof_{key}_cbadge").Width(UnitValue.Auto).Height(18).Rounded(9)
                    .Padding(6, 6, 0, 0)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(badgeBg).IsNotInteractable()
                    .Tooltip(string.IsNullOrEmpty(cacheStatus.Message) ? badgeText : cacheStatus.Message)
                    .Text(badgeText, font).TextColor(badgeFg)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            }

            if (active)
                paper.Box($"bp_prof_{key}_badge").Width(50).Height(18).Rounded(9)
                    .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                    .BackgroundColor(EditorTheme.Accent).IsNotInteractable()
                    .Text(Loc.Get("buildprofile.active"), font).TextColor(EditorTheme.AccentText)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

            paper.Box($"bp_prof_{key}_bld").Width(24).Height(24).Rounded(6)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Tooltip(Loc.Get("buildcache.direct_build_tip"))
                .Text(EditorIcons.Hammer, font).TextColor(EditorTheme.Ink400)
                .Hovered.TextColor(EditorTheme.Accent).End()
                .FontSize(10f).Alignment(TextAlignment.MiddleCenter)
                .OnClick(handle, (h, _) => TryStartBuild(paper, andRun: false, profile: h));

            paper.Box($"bp_prof_{key}_rm").Width(22).Height(24).Rounded(6)
                .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Text(EditorIcons.Xmark, font).TextColor(EditorTheme.Ink300)
                .Hovered.TextColor(EditorTheme.Red400).End()
                .FontSize(9f).Alignment(TextAlignment.MiddleCenter)
                .OnClick(handle, (h, _) => DeleteProfile(h));
        }
    }

    private void DrawPlatformCacheSection(Paper paper, FontFile font)
    {
        PlatformCacheSettings cacheSettings = _buildSettings.PlatformCache;
        PlatformCacheManager? manager = PlatformCacheManager.Current;
        bool caching = manager?.IsRunning == true;
        int checkedCount = cacheSettings.CachedProfileGuids.Count + cacheSettings.CachedTargets.Count;
        long totalBytes = manager?.Store.GetTotalDiskUsageBytes() ?? 0;

        EditorGUI.SectionHeader(paper, "bp_cache_h", Loc.Get("buildcache.header"));

        EditorGUI.SettingsToggle(paper, "bp_cache_auto", Loc.Get("buildcache.auto_update"),
            cacheSettings.AutoUpdateOnImport,
            v => { cacheSettings.AutoUpdateOnImport = v; EditorRegistries.SaveSettings(); }, separator: false);

        EditorGUI.SettingsToggle(paper, "bp_cache_shd", Loc.Get("buildcache.precache_shaders"),
            cacheSettings.PrecacheShaders,
            v => { cacheSettings.PrecacheShaders = v; EditorRegistries.SaveSettings(); }, separator: false);

        using (paper.Row("bp_cache_sum").Height(22).Padding(12, 12, 0, 0).RowBetween(8).Enter())
        {
            string summary = Loc.Get("buildcache.summary", new
            {
                count = checkedCount,
                size = FormatByteSize(totalBytes),
            });
            paper.Box("bp_cache_sum_t").IsNotInteractable()
                .Text(summary, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

            EditorGUI.Chip(paper, "bp_cache_all", Loc.Get("buildcache.select_all"), () =>
            {
                List<BuildProfileHandle> all = BuildProfileRegistry.LoadAll();
                bool changed = false;
                for (int i = 0; i < all.Count; i++)
                    changed |= cacheSettings.SetProfileCached(all[i].Guid, true);
                if (changed) EditorRegistries.SaveSettings();
            });

            EditorGUI.Chip(paper, "bp_cache_none", Loc.Get("buildcache.select_none"), () =>
            {
                if (cacheSettings.CachedProfileGuids.Count == 0 && cacheSettings.CachedTargets.Count == 0) return;
                cacheSettings.CachedProfileGuids.Clear();
                cacheSettings.CachedTargets.Clear();
                EditorRegistries.SaveSettings();
            });
        }

        if (caching && manager != null)
        {
            using (paper.Row("bp_cache_progw").Height(20).Padding(12, 12, 2, 2).Enter())
                Origami.ProgressBar(paper, "bp_cache_bar", manager.OverallProgress).Thickness(6).ShowPercent("F0").Show();
        }

        using (paper.Row("bp_cache_act").Height(32).Padding(12, 12, 4, 2).RowBetween(8).Enter())
        {
            if (caching)
            {
                EditorGUI.Chip(paper, "bp_cache_cancel", $"{EditorIcons.Xmark}  {Loc.Get("buildcache.cancel")}",
                    () => PlatformCacheManager.Current?.CancelAll());
            }
            else
            {
                EditorGUI.Chip(paper, "bp_cache_run", $"{EditorIcons.Download}  {Loc.Get("buildcache.precache_selected")}", () =>
                {
                    PlatformCacheManager mgr = PlatformCacheManager.EnsureForCurrentProject();
                    _ = mgr.PrecacheEnabledAsync(_buildSettings);
                });
            }

            EditorGUI.Chip(paper, "bp_cache_clean", $"{EditorIcons.Trash}  {Loc.Get("buildcache.clean_unused")}", () =>
            {
                PlatformCacheManager mgr = PlatformCacheManager.EnsureForCurrentProject();
                PlatformCacheGcReport report = mgr.CleanUnused(_buildSettings);
                Toasts.Info(
                    Loc.Get("buildcache.clean_done_title"),
                    Loc.Get("buildcache.clean_done_msg", new
                    {
                        blobs = report.RemovedBlobs,
                        size = FormatByteSize(report.FreedBytes),
                    }));
            });
        }
    }

    private PlatformCacheTargetStatus? ResolveCacheStatusForProfile(BuildProfileHandle handle)
    {
        PlatformCacheManager? manager = PlatformCacheManager.Current;
        if (manager == null) return null;
        PlatformCacheTargetSpec spec = PlatformCacheTargetSpec.FromProfile(handle, _buildSettings);
        return manager.GetStatus(spec.TargetKey);
    }

    private static (string Text, Color Bg, Color Fg) FormatCacheBadge(PlatformCacheTargetStatus status)
        => status.State switch
        {
            PlatformCacheState.Cached => (Loc.Get("buildcache.status_cached"), EditorTheme.Selected, EditorTheme.Ink500),
            PlatformCacheState.Running or PlatformCacheState.Queued => (
                Loc.Get("buildcache.status_caching", new { pct = (int)(status.Progress * 100f) }),
                EditorTheme.Selected, EditorTheme.Accent),
            PlatformCacheState.Stale => (Loc.Get("buildcache.status_stale"), EditorTheme.Glass, EditorTheme.Ink400),
            PlatformCacheState.Partial => (Loc.Get("buildcache.status_partial"), EditorTheme.Glass, EditorTheme.Ink400),
            PlatformCacheState.MissingTool => (Loc.Get("buildcache.status_missing_tool"), EditorTheme.Glass, EditorTheme.Red400),
            PlatformCacheState.Error => (Loc.Get("buildcache.status_error"), EditorTheme.Glass, EditorTheme.Red400),
            _ => (Loc.Get("buildcache.status_none"), EditorTheme.Glass, EditorTheme.Ink300),
        };

    private static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private static string ResolveProfileIcon(string pipelineId)
    {
        // These are UI symbols only. Custom pipelines keep their registered icons.
        switch (pipelineId)
        {
            case "xengine.android": return EditorIconBindings.PlatformAndroid;
            case "xengine.ios": return EditorIconBindings.PlatformIos;
            case "xengine.web": return EditorIconBindings.PlatformWeb;
            case "xengine.desktop": return EditorIconBindings.PlatformDesktop;
        }
        foreach (BuildPipeline pipeline in BuildProfileRegistry.EnumeratePipelines())
            if (string.Equals(pipeline.Id, pipelineId, StringComparison.OrdinalIgnoreCase))
                return pipeline.Icon;

        return EditorIcons.Hammer;
    }

    private void DeleteProfile(BuildProfileHandle handle)
    {
        EditorAssetBackend.Instance?.DeleteAsset(handle.RelativePath);

        // Deleting the active profile leaves the project with no selection rather than silently
        // promoting another platform, which would change what the Build button does.
        if (_buildSettings.ActiveProfileGuid == handle.Guid)
            BuildProfileRegistry.SetActive(_buildSettings, Guid.Empty);
    }

    private void DrawActiveProfileSettings(Paper paper, FontFile font)
    {
        BuildProfileHandle? active = BuildProfileRegistry.GetActive(_buildSettings);
        if (active == null)
        {
            // Just displaying the default name must not create a legacy profile on disk.
            if (string.IsNullOrWhiteSpace(_buildSettings.ActivePipelineId) || _buildSettings.ActivePipelineId == "xengine.desktop")
            {
                var desktop = _buildSettings.PlatformProfiles.Find(p => p is DesktopBuildProfile) as DesktopBuildProfile;
                PlayerOutputName.Draw(paper, desktop?.OutputName, name =>
                {
                    _buildSettings.GetProfileFallback<DesktopBuildProfile>(typeof(DesktopBuildPipeline)).OutputName = name;
                    EditorRegistries.SaveSettings();
                });
            }
            else if (_buildSettings.ActivePipelineId == "xengine.android" &&
                _buildSettings.PlatformProfiles.Find(p => p is AndroidBuildProfile) is AndroidBuildProfile android &&
                android.OutputMode != AndroidOutputMode.ExportProject)
            {
                PlayerOutputName.Draw(paper, android.OutputName, name =>
                {
                    android.OutputName = name;
                    EditorRegistries.SaveSettings();
                });
            }
            return;
        }

        BuildProfile profile = active.Value.Profile;
        void SaveActiveProfile() => BuildProfileRegistry.Save(active.Value);

        if (profile.PlatformSettings != null)
        {
            EditorGUI.SectionHeader(paper, "bp_prof_h",
                BuildProfileRegistry.ResolvePipelineDisplayName(profile.PipelineId), first: true);
            using (paper.Column($"bp_settings_{active.Value.Guid:N}").Height(UnitValue.Auto).Enter())
                profile.PlatformSettings.OnGUI(paper, SaveActiveProfile);
        }

        EditorGUI.SectionHeader(paper, "bp_prof_ovr_h", Loc.Get("buildprofile.overrides"));

        EditorGUI.SettingsToggle(paper, "bp_prof_ovr_out", Loc.Get("buildprofile.override_output"),
            profile.OverrideOutputDirectory,
            v => { profile.OverrideOutputDirectory = v; SaveActiveProfile(); }, separator: false);

        if (profile.OverrideOutputDirectory)
            EditorGUI.SettingsRow(paper, "bp_prof_ovr_out_v", Loc.Get("build.output_dir"), () =>
                Origami.TextField(paper, "bp_prof_ovr_out_vv", profile.OutputDirectory,
                    v => { profile.OutputDirectory = v; SaveActiveProfile(); }).Show(), separator: false);

        EditorGUI.SettingsToggle(paper, "bp_prof_ovr_cfg", Loc.Get("buildprofile.override_config"),
            profile.OverrideConfiguration,
            v => { profile.OverrideConfiguration = v; SaveActiveProfile(); }, separator: false);

        if (profile.OverrideConfiguration)
            EditorGUI.SettingsRow(paper, "bp_prof_ovr_cfg_v", Loc.Get("build.configuration"), () =>
                Origami.EnumDropdown(paper, "bp_prof_ovr_cfg_vv", profile.Configuration,
                    v => { profile.Configuration = v; SaveActiveProfile(); }).Show(), separator: false);

        EditorGUI.SectionHeader(paper, "bp_prof_imp_h", Loc.Get("buildprofile.import_overrides"));

        EditorGUI.SettingsToggle(paper, "bp_prof_imp_on", Loc.Get("buildprofile.import_enabled"),
            profile.AssetImportOverrides.Enabled,
            v => { profile.AssetImportOverrides.Enabled = v; SaveActiveProfile(); }, separator: false);

        if (profile.AssetImportOverrides.Enabled)
        {
            EditorGUI.SettingsToggle(paper, "bp_prof_mesh_compress", Loc.Get("buildprofile.mesh_vertex_compression"),
                profile.AssetImportOverrides.CompressMeshVertexData,
                v => { profile.AssetImportOverrides.CompressMeshVertexData = v; SaveActiveProfile(); }, separator: false);
            EditorGUI.SettingsRow(paper, "bp_prof_imp_max", Loc.Get("buildprofile.import_max_texture"), () =>
                Origami.NumericField<int>(paper, "bp_prof_imp_max_v", profile.AssetImportOverrides.MaxTextureSize,
                    v => { profile.AssetImportOverrides.MaxTextureSize = Math.Max(0, v); SaveActiveProfile(); })
                    .Min(0).Show(), separator: false);

            EditorGUI.SettingsRow(paper, "bp_prof_imp_bytes", Loc.Get("buildprofile.binary_variant"), () =>
                Origami.TextField(paper, "bp_prof_imp_bytes_v", profile.AssetImportOverrides.BinaryVariant,
                    v => { profile.AssetImportOverrides.BinaryVariant = v; SaveActiveProfile(); }).Show(), separator: false);
            EditorGUI.SettingsToggle(paper, "bp_prof_imp_unc", Loc.Get("buildprofile.import_uncompressed"),
                profile.AssetImportOverrides.ForceUncompressed,
                v => { profile.AssetImportOverrides.ForceUncompressed = v; SaveActiveProfile(); }, separator: false);
        }
    }

    // ---------------------------------------------------------------------
    //  FOOTER summary + build actions / progress
    // ---------------------------------------------------------------------

    private void DrawFooter(Paper paper, FontFile font, float width)
    {
        paper.Box("bp_ftr_top").Width(width).Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

        var mono = EditorTheme.FontMono ?? font;
        bool running = _activeProgress != null;
        string leftText = BuildState;
        Color statusColor = EditorTheme.Ink400;
        if (_lastBuild is { } last)
            statusColor = last.Canceled ? EditorTheme.Ink400 : last.Success ? EditorTheme.Green400 : EditorTheme.Red400;
        else if (!running)
        {
            BuildProfileHandle? active = BuildProfileRegistry.GetActive(_buildSettings);
            int enabled = BuildSceneList.CountEnabled(new BuildSceneList(_buildSettings, active).Entries);
            var config = active?.Profile.ResolveConfiguration(_buildSettings) ?? _buildSettings.Config;
            string profileName = active?.DisplayName ?? Loc.Get("buildprofile.none");
            leftText = Loc.Get("build.scene_count", new { count = enabled }) + $"  ·  {profileName}  ·  {config}";
        }

        using (paper.Row("bp_footer").Width(width).Height(FooterH - 1).Padding(16, 16, 0, 0).Enter())
        {
            paper.Box("bp_ftr_ic").Width(20).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                .Text(EditorIcons.Hammer, font)
                .TextColor(running ? EditorTheme.Accent : EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            paper.Box("bp_ftr_sum").Width(running ? UnitValue.Pixels(180) : UnitValue.StretchOne)
                .Margin(10, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                .Text(leftText, mono).TextColor(statusColor)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).TextTruncate();

            if (running)
            {
                using (paper.Row("bp_ftr_progw").Height(UnitValue.Auto).Margin(14, 14, UnitValue.StretchOne, UnitValue.StretchOne).Enter())
                    Origami.ProgressBar(paper, "bp_ftr_bar", BuildProgress).Thickness(8).ShowPercent("F0").Show();
            }
            if (running || _lastBuild != null)
            {
                if (_lastBuild?.LogPath is { } logPath)
                    EditorGUI.Chip(paper, "bp_log", Loc.Get("build.show_log"), () => Utils.EditorUtils.OpenFileSystemPath(logPath));
                EditorGUI.Chip(paper, "bp_console", Loc.Get("panel.console"),
                    () => EditorApplication.Instance?.OpenPanel(typeof(ConsolePanel)), leftGap: 8);
                paper.Box("bp_log_gap").Width(8).Height(1).IsNotInteractable();
            }

            EditorGUI.Chip(paper, "bp_report", $"{EditorIcons.ChartBar}  Build Report", () =>
            {
                EditorApplication.Instance?.OpenPanel(typeof(BuildReportPanel));
            });
            paper.Box("bp_rep_gap").Width(8).Height(1).IsNotInteractable();

            if (_activeProgress is { } build)
            {
                if (build.CanCancel)
                    EditorGUI.Chip(paper, "bp_ftr_cancel", $"{EditorIcons.Xmark}  {Loc.Get("build.cancel")}", build.Cancel);
                return;
            }

            EditorGUI.Chip(paper, "bp_ftr_build", $"{EditorIcons.Hammer}  {Loc.Get("build.build")}", () => TryStartBuild(paper, false));

            paper.Box("bp_ftr_bgap").Width(8).Height(1).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable();

            EditorGUI.CtaButton(paper, "bp_ftr_buildrun", $"{EditorIcons.Play}  {Loc.Get("build.build_run")}", EditorTheme.Accent, () => TryStartBuild(paper, true));
        }
    }

    // ---------------------------------------------------------------------
    //  Shared chrome helpers
    // ---------------------------------------------------------------------

    private static void HeaderStrip(Paper paper, string id, string title, FontFile font, Action drawAction)
    {
        var semi = EditorTheme.FontSemiBold ?? font;

        using (paper.Row(id).Height(HeaderH).Padding(14, 14, 0, 0).RowBetween(8).Enter())
        {
            paper.Box($"{id}_t").Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                .Text(title.ToUpperInvariant(), semi).TextColor(EditorTheme.AccentText)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

            drawAction?.Invoke();
        }
        paper.Box($"{id}_d").Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
    }

    public List<BuildPipelineInfo> GetBuildPlatforms()
    {
        List<BuildPipelineInfo> pipelines = new List<BuildPipelineInfo>();

        foreach (var type in ScriptAssemblyManager.GetAllTypes())
        {
            if (!type.IsSubclassOf(typeof(BuildPipeline)) || type.IsAbstract)
                continue;

            string name = type.Name;
            string icon = EditorIcons.Desktop;
            try
            {
                if (Activator.CreateInstance(type) is BuildPipeline bp)
                {
                    name = bp.DisplayName;
                    icon = bp.Icon;
                }
            }
            catch { }

            pipelines.Add(new BuildPipelineInfo { BuildPipelineType = type, Name = name, Icon = icon });
        }

        return pipelines;
    }

}
