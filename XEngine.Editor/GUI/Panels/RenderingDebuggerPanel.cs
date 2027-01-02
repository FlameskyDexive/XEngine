// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Scribe;
using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Standard pipeline debugger: passes, Features, lighting, Volume stack, 3D physics overlay. Window/Analysis/Rendering Debugger.</summary>
public sealed class RenderingDebuggerPanel : DockPanel
{
    private const float ToolbarHeight = 24f;
    private const float SplitterSize = 4f;
    private const float InitialSidebarWidth = 225f;
    private const float MinSidebarWidth = 120f;
    private const float MinContentWidth = 300f;
    private static readonly string[] CategoryTitles =
    [
        "Lighting", "Passes", "Virtual Geometry", "RTHandle", "Features", "Volume stack", "Volumes", "Physics 3D", "Ray Tracing", "Physics 2D"
    ];

    private static readonly string[] LightingViewNames2D = ["None", "First light group", "Last shadow mask"];
    private static readonly string[] RayTracingViewNames =
    [
        "None", "Ray-Traced Shadows", "Ray-Traced AO", "Ray-Traced Reflections", "Ray-Traced GI", "Path Tracing"
    ];

    private string _searchText = string.Empty;
    private float _sidebarWidth = InitialSidebarWidth;
    private int _selectedCategoryIndex;

    public override XEngine.Vector.Float2 MinimumSize => new(800f, 300f);

    [MenuItem("Window/Analysis/Rendering Debugger", priority: 21)]
    private static void Open() => EditorApplication.Instance?.OpenPanel(typeof(RenderingDebuggerPanel));

    public override string Title => "Rendering Debugger";
    public override string Icon => EditorIcons.Bug;

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        RenderingDebugSnapshot snapshot = RenderingDebugger.Capture(StandardRenderPipeline.Default);
        PhysicsDebugSnapshot physics = PhysicsDebugger.Capture();
        SectionData[] sections = BuildSections(snapshot, physics);
        int[] visibleSections = GetVisibleSectionIndices(sections, _searchText);
        if (visibleSections.Length > 0 && Array.IndexOf(visibleSections, _selectedCategoryIndex) < 0)
            _selectedCategoryIndex = visibleSections[0];

        using (paper.Column("rd_root").Size(width, height).Clip().Enter())
        {
            DrawToolbar(paper, width);
            paper.Box("rd_divider").Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
            float bodyHeight = MathF.Max(0f, height - ToolbarHeight - 1f);
            float sidebarWidth = FitSidebarWidth(_sidebarWidth, width);
            using (paper.Row("rd_body").Width(width).Height(bodyHeight).Clip().Enter())
            {
                DrawCategoryNavigation(paper, font, sections, visibleSections, sidebarWidth, bodyHeight);
                DrawVerticalSplitter(paper, bodyHeight, width, sidebarWidth);
                float contentWidth = MathF.Max(0f, width - sidebarWidth - SplitterSize);
                DrawSelectedCategory(paper, font, sections, visibleSections, contentWidth, bodyHeight);
            }
        }
    }

    private void DrawToolbar(Paper paper, float width)
    {
        using (paper.Row("rd_toolbar").Width(width).Height(ToolbarHeight).Padding(2, 2, 0, 0).RowBetween(6).Enter())
        {
            Origami.SearchField(paper, "rd_search", _searchText, v => _searchText = v ?? string.Empty)
                .Width(UnitValue.StretchOne)
                .Show();
            Origami.Button(paper, "rd_reset", "Reset", ResetDebugSettings)
                .Width(56).Height(22)
                .Tooltip("Reset rendering debug settings")
                .Show();
        }
    }

    private void DrawCategoryNavigation(
        Paper paper, FontFile font, SectionData[] sections, int[] visibleSections, float width, float height)
    {
        using (paper.Column("rd_category_navigation").Width(width).Height(height)
                   .Padding(8, 8, 6, 6).BackgroundColor(EditorTheme.Neutral200).ColBetween(1).Clip().Enter())
        {
            for (int i = 0; i < visibleSections.Length; i++)
            {
                int categoryIndex = visibleSections[i];
                string title = sections[categoryIndex].Title;
                bool selected = categoryIndex == _selectedCategoryIndex;
                paper.Box("rd_category_" + categoryIndex).Height(26).Rounded(3).Padding(8, 8, 0, 0)
                    .BackgroundColor(selected ? EditorTheme.Selected : System.Drawing.Color.Transparent)
                    .Hovered.BackgroundColor(selected ? EditorTheme.Selected : EditorTheme.Hover).End()
                    .Text(title, font).TextColor(selected ? EditorTheme.Ink500 : EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft)
                    .OnClick(categoryIndex, (index, _) => SelectCategory(index));
            }
        }
    }

    private void DrawVerticalSplitter(Paper paper, float height, float parentWidth, float currentWidth)
    {
        paper.Box("rd_vsplit").Width(SplitterSize).Height(height)
            .BackgroundColor(EditorTheme.BorderSoft)
            .Cursor(PaperCursor.ResizeHorizontal)
            .OnDragging(e => _sidebarWidth = FitSidebarWidth(currentWidth + (float)e.Delta.X, parentWidth));
    }

    private void DrawSelectedCategory(
        Paper paper, FontFile font, SectionData[] sections, int[] visibleSections, float width, float height)
    {
        if (ShouldShowNoResults(_searchText, visibleSections.Length))
        {
            using (paper.Column("rd_content_empty").Width(width).Height(height).Enter())
                paper.Box("rd_search_empty").Width(width).Height(28)
                    .Text("No results match your search.", font)
                    .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(PaperTextAlignment.MiddleCenter);
            return;
        }

        SectionData section = sections[_selectedCategoryIndex];
        if (!TryFilterSection(section.Title, section.Lines, _searchText, section.AdditionalSearchText,
                out string[] visibleLines))
            return;

        using (paper.Column("rd_content").Width(width).Height(height).Padding(12, 10, 10, 10).Clip().Enter())
        {
            paper.Box("rd_content_title").Height(28).Text(section.Title, font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSize)
                .Alignment(PaperTextAlignment.MiddleLeft);
            paper.Box("rd_content_divider").Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
            for (int i = 0; i < visibleLines.Length; i++)
                paper.Box("rd_content_line" + i).Height(22).Padding(4, 4, 0, 0).Text(visibleLines[i], font)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(PaperTextAlignment.MiddleLeft);

            if (section.Title == "Lighting")
            {
                EditorGUI.SettingsRow(paper, "rd_2d_view", "2D Debug View", () =>
                    Origami.Dropdown(paper, "rd_2d_view_v", (int)RenderingDebugger.ActiveLightingView2D, v =>
                    {
                        RenderingDebugger.ActiveLightingView2D = (LightingDebugView2D)Math.Clamp(v, 0, LightingViewNames2D.Length - 1);
                        EditorApplication.Instance?.InvalidateSurface(
                            EditorSurfaceDirtyReason.SceneCamera | EditorSurfaceDirtyReason.ExplicitRepaint);
                    }, LightingViewNames2D).Show());
            }
            else if (section.Title == "Physics 2D")
            {
                EditorGUI.SettingsToggle(paper, "rd_shapes_2d", "Draw shapes", s_shapes2D,
                    v => s_shapes2D = v, separator: false, compact: true);
                EditorGUI.SettingsToggle(paper, "rd_joints_2d", "Draw joints", s_joints2D,
                    v => s_joints2D = v, separator: false, compact: true);
                EditorGUI.SettingsToggle(paper, "rd_contacts_2d", "Draw contacts and normals", s_contacts2D,
                    v => s_contacts2D = v, separator: false, compact: true);
            }
            else if (section.Title == "Physics 3D")
                DrawPhysicsToggles(paper);
            else if (section.Title == "Ray Tracing")
                DrawRayTracingControls(paper);
        }
    }

    private void DrawRayTracingControls(Paper paper)
    {
        bool showAll = string.IsNullOrWhiteSpace(_searchText) || MatchesSearch("Ray Tracing", _searchText);
        if (showAll || MatchesSearch("Debug View", _searchText))
        {
            EditorGUI.SettingsRow(paper, "rd_rt_view", "RT Debug View", () =>
                Origami.Dropdown(paper, "rd_rt_view_v", (int)RenderingDebugger.ActiveRayTracingView, v =>
                {
                    RenderingDebugger.ActiveRayTracingView = (RayTracingDebugView)Math.Clamp(v, 0, RayTracingViewNames.Length - 1);
                    EditorApplication.Instance?.InvalidateSurface(
                        EditorSurfaceDirtyReason.SceneCamera | EditorSurfaceDirtyReason.ExplicitRepaint);
                }, RayTracingViewNames).Show());
        }
    }

    private static bool s_shapes2D, s_joints2D, s_contacts2D;

    internal static void DrawPhysics2D(Scene scene)
    {
        if (s_shapes2D || s_joints2D || s_contacts2D)
            scene.ExistingPhysics2D?.DrawDebug(s_shapes2D, s_joints2D, s_contacts2D);
    }

    private static SectionData PhysicsSection2D()
    {
        PhysicsWorld2D? w = Scene.Current?.ExistingPhysics2D;
        return new("Physics 2D", w == null ? ["No active Box2D world"] :
        [
            $"Step {w.StepCount}  bodies {w.BodyCount}  static colliders {w.StaticColliderCount}",
            $"Joints {w.JointCount}  active {w.ActiveJointCount}  broken {w.BrokenJointCount}",
            $"Contacts {w.ContactCount}  sensor overlaps {w.SensorOverlapCount}"
        ], ["Draw shapes", "Draw joints", "Draw contacts and normals"]);
    }

    private void DrawPhysicsToggles(Paper paper)
    {
        bool showAll = string.IsNullOrWhiteSpace(_searchText) || MatchesSearch("Physics 3D", _searchText);
        if (showAll || MatchesSearch("Draw colliders", _searchText))
            EditorGUI.SettingsToggle(paper, "rd_phys_col", "Draw colliders",
                PhysicsDebugger.DrawColliders, v => PhysicsDebugger.DrawColliders = v,
                separator: false, compact: true);
        if (showAll || MatchesSearch("Draw contacts", _searchText))
            EditorGUI.SettingsToggle(paper, "rd_phys_con", "Draw contacts",
                PhysicsDebugger.DrawContacts, v => PhysicsDebugger.DrawContacts = v,
                separator: false, compact: true);
        if (showAll || MatchesSearch("Draw sleeping", _searchText))
            EditorGUI.SettingsToggle(paper, "rd_phys_slp", "Draw sleeping",
                PhysicsDebugger.DrawSleeping, v => PhysicsDebugger.DrawSleeping = v,
                separator: false, compact: true);
    }

    internal void SelectCategory(int index)
    {
        if ((uint)index >= (uint)CategoryTitles.Length) return;
        _selectedCategoryIndex = index;
    }

    internal int SelectedCategoryIndex => _selectedCategoryIndex;
    internal float SidebarWidth => _sidebarWidth;

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        state["search"] = _searchText;
        state["sidebar"] = _sidebarWidth;
        state["category"] = _selectedCategoryIndex;
        state["drawColliders"] = PhysicsDebugger.DrawColliders;
        state["drawContacts"] = PhysicsDebugger.DrawContacts;
        state["drawSleeping"] = PhysicsDebugger.DrawSleeping;
        state["shapes2D"] = s_shapes2D;
        state["joints2D"] = s_joints2D;
        state["contacts2D"] = s_contacts2D;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        _searchText = state["search"]?.GetValue<string>() ?? _searchText;
        _sidebarWidth = Math.Clamp(
            state["sidebar"]?.GetValue<float>() ?? _sidebarWidth,
            MinSidebarWidth,
            560f);
        if (state["category"]?.GetValue<int>() is int category
            && (uint)category < (uint)CategoryTitles.Length)
            _selectedCategoryIndex = category;
        if (state["drawColliders"]?.GetValue<bool>() is bool colliders)
            PhysicsDebugger.DrawColliders = colliders;
        if (state["drawContacts"]?.GetValue<bool>() is bool contacts)
            PhysicsDebugger.DrawContacts = contacts;
        if (state["drawSleeping"]?.GetValue<bool>() is bool sleeping)
            PhysicsDebugger.DrawSleeping = sleeping;
        s_shapes2D = state["shapes2D"]?.GetValue<bool>() ?? false;
        s_joints2D = state["joints2D"]?.GetValue<bool>() ?? false;
        s_contacts2D = state["contacts2D"]?.GetValue<bool>() ?? false;
    }

    private static float FitSidebarWidth(float preferredWidth, float parentWidth)
    {
        float max = MathF.Max(MinSidebarWidth, parentWidth - SplitterSize - MinContentWidth);
        return Math.Clamp(preferredWidth, MinSidebarWidth, max);
    }

    private static SectionData[] BuildSections(RenderingDebugSnapshot snapshot, PhysicsDebugSnapshot physics)
        =>
        [
            new("Lighting",
            [
                $"Lights {snapshot.Lights}  dir {snapshot.DirectionalLights}  point {snapshot.PointLights}  spot {snapshot.SpotLights}",
                $"2D lights {snapshot.VisibleLights2D}  culled {snapshot.CulledLights2D}  targets {snapshot.LightTargets2D}",
                $"2D shadow quads {snapshot.ShadowQuads2D}  batches {snapshot.ShadowBatches2D}",
                $"Casters {snapshot.ShadowCasters}  cascades {snapshot.ShadowCascades}",
                $"Draws {snapshot.DrawCalls}  objects {snapshot.RenderablesDrawn}  overdraw proxy {snapshot.OverdrawProxy}"
            ]),
            new("Passes",
            [
                $"Queue {snapshot.EnqueuedPasses}  executed {snapshot.ExecutedPasses}  culled {snapshot.CulledGraphPasses}",
                $"CopyColor {snapshot.CopyColorPasses}  CopyDepth {snapshot.CopyDepthPasses}",
                JoinPassEvents(snapshot.PassEvents)
            ]),
            new("Virtual Geometry",
            [
                $"Clusters {snapshot.VgVisibleClusters}  tris {snapshot.VgTriangles}  draws {snapshot.VgDrawCalls}",
                $"Scratch upload {(snapshot.VgScratchUploadBytes / 1024)} KB  resident {(snapshot.VgResidentBytes / 1024)} KB"
            ]),
            new("RTHandle",
            [
                $"Reference {snapshot.RtWidth}x{snapshot.RtHeight}",
                $"Opaque {(snapshot.OpaqueAllocated ? "allocated" : "idle")}  Prepass {(snapshot.PrepassAllocated ? "allocated" : "idle")}"
            ]),
            new("Features", snapshot.Features.Length == 0 ? ["(none)"] : snapshot.Features),
            new("Volume stack", snapshot.VolumeStack.Length == 0 ? ["(empty)"] : snapshot.VolumeStack),
            new("Volumes", FormatVolumes(snapshot.Volumes)),
            new("Physics 3D",
            [
                $"Bodies {physics.Bodies}  active {physics.ActiveBodies}  sleeping {physics.SleepingBodies}",
                $"Shapes {physics.Shapes}  triggers {physics.Triggers}  overlaps {physics.SensorOverlaps}",
                $"Contacts {physics.Contacts}"
            ], ["Draw colliders", "Draw contacts", "Draw sleeping"]),
            new("Ray Tracing",
            [
                $"Hardware tier {snapshot.RtHardwareTier}  active backend {snapshot.RtActiveBackend}",
                $"TLAS instances {snapshot.RtInstanceCount}  unique BLAS {snapshot.RtUniqueBlasCount}  AS memory {(snapshot.RtAccelStructMemoryBytes / 1024)} KB",
                $"Sync {snapshot.RtSceneSyncMs:F2} ms  DispatchRays {snapshot.RtDispatchRaysCount}  PathTrace spp {snapshot.PathTraceAccumulatedSamples}",
                $"Active effects mask 0x{snapshot.RtActiveEffectsMask:X}  debug view {snapshot.RtDebugView}"
            ], ["Debug View", "Hardware", "BLAS", "TLAS", "Path Tracing"]),
            PhysicsSection2D()
        ];

    internal static int[] GetVisibleSectionIndices(SectionData[] sections, string? searchText)
    {
        var visible = new int[sections.Length];
        int count = 0;
        for (int i = 0; i < sections.Length; i++)
        {
            SectionData section = sections[i];
            if (TryFilterSection(section.Title, section.Lines, searchText, section.AdditionalSearchText, out _))
                visible[count++] = i;
        }

        if (count == visible.Length) return visible;
        Array.Resize(ref visible, count);
        return visible;
    }

    internal static bool ShouldShowNoResults(string? searchText, int visibleSectionCount)
        => !string.IsNullOrWhiteSpace(searchText) && visibleSectionCount == 0;

    internal sealed record SectionData(string Title, string[] Lines, string[] AdditionalSearchText)
    {
        public SectionData(string title, string[] lines) : this(title, lines, Array.Empty<string>()) { }
    }

    private void ResetDebugSettings()
    {
        s_shapes2D = s_joints2D = s_contacts2D = false;
        PhysicsDebugger.DrawColliders = false;
        PhysicsDebugger.DrawContacts = false;
        PhysicsDebugger.DrawSleeping = false;
        RenderingDebugger.ActiveLightingView2D = LightingDebugView2D.None;
        RenderingDebugger.ActiveRayTracingView = RayTracingDebugView.None;
        _searchText = string.Empty;
        _selectedCategoryIndex = 0;
        EditorApplication.Instance?.InvalidateSurface(
            EditorSurfaceDirtyReason.SceneCamera | EditorSurfaceDirtyReason.ExplicitRepaint);
    }

    private static string JoinPassEvents(string[] events)
    {
        if (events.Length == 0)
            return "(none)";
        int count = events.Length < 8 ? events.Length : 8;
        string text = events[0];
        for (int i = 1; i < count; i++)
            text = text + " → " + events[i];
        if (events.Length > 8)
            text = text + " …";
        return text;
    }

    private static string[] FormatVolumes(VolumeDebugEntry[] volumes)
    {
        if (volumes.Length == 0)
            return ["(none)"];
        int count = volumes.Length < 8 ? volumes.Length : 8;
        var lines = new string[count];
        for (int i = 0; i < count; i++)
        {
            VolumeDebugEntry volume = volumes[i];
            string scope = volume.IsGlobal ? "global" : "local";
            string on = volume.Enabled ? "on" : "off";
            lines[i] = $"{volume.Name} {scope} w={volume.Weight:0.##} p={volume.Priority} {on}";
        }

        return lines;
    }

    internal static bool TryFilterSection(
        string title, string[] lines, string? searchText, string[] additionalSearchText, out string[] visibleLines)
    {
        string query = searchText?.Trim() ?? string.Empty;
        if (query.Length == 0 || MatchesSearch(title, query))
        {
            visibleLines = lines;
            return true;
        }

        int matchCount = 0;
        for (int i = 0; i < lines.Length; i++)
            if (MatchesSearch(lines[i], query))
                matchCount++;

        if (matchCount > 0)
        {
            visibleLines = new string[matchCount];
            int writeIndex = 0;
            for (int i = 0; i < lines.Length; i++)
                if (MatchesSearch(lines[i], query))
                    visibleLines[writeIndex++] = lines[i];
            return true;
        }

        for (int i = 0; i < additionalSearchText.Length; i++)
        {
            if (!MatchesSearch(additionalSearchText[i], query))
                continue;
            visibleLines = Array.Empty<string>();
            return true;
        }

        visibleLines = Array.Empty<string>();
        return false;
    }

    internal static bool MatchesSearch(string text, string? searchText)
    {
        string query = searchText?.Trim() ?? string.Empty;
        return query.Length == 0 || text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
