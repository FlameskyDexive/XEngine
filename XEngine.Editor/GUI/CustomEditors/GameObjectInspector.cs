using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using XEngine.Editor.Utils;

using XEngine.Editor.Prefabs;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

using Color = System.Drawing.Color;

using PropertyGridUtils = XEngine.Editor.GUI.PropertyGridUtils;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.GUI;
using XEngine.Vector;
namespace XEngine.Editor.Inspector;

/// <summary>
/// Draws the inspector for a selected GameObject: header, transform, components, add component button.
/// </summary>
public static class GameObjectInspector
{
    // Removed tags retain empty slots because scenes and prefabs persist numeric TagIndex.
    internal static string[] GetTagChoices(out int[] slots)
    {
        var tags = TagLayerManager.tags;
        int count = 0;
        for (int i = 0; i < tags.Count; i++) if (!string.IsNullOrEmpty(tags[i])) count++;
        var result = new string[count];
        slots = new int[count];
        for (int i = 0, j = 0; i < tags.Count; i++)
            if (!string.IsNullOrEmpty(tags[i])) { slots[j] = i; result[j++] = tags[i]; }
        return result;
    }

    public static void Draw(Paper paper, XEngine.Scribe.FontFile font, GameObject go, bool debug = false)
    {
        s_detectPrefabOverridesThisDraw = BeginPrefabOverrideDetect();

        // Unity shows prefab controls for the instance root, not every child in that instance.
        if (go.IsPrefabInstance && PrefabUtility.IsInstanceRoot(go))
            DrawPrefabHeader(paper, font, go);

        DrawHeader(paper, font, go);
        EditorGUI.Divider(paper, "gi_sep_header", 6f);
        if (go.RectTransform != null)
        {
            DrawRectTransform(paper, font, go);
        }
        else
        {
            DrawTransform(paper, font, go);
        }

        EditorGUI.Divider(paper, "gi_sep_transform", 6f);
        DrawComponents(paper, font, go, debug);

        // Only show Add Component if not a prefab instance (structure is fixed)
        if (!go.IsPrefabInstance || Application.IsPlaying)
            DrawAddComponentButton(paper, font, go);

        DrawEmbeddedMaterials(paper, font, go);

        // Detect GO-level overrides (Name, Tag, Transform, etc.)
        if (go.IsPrefabInstance && s_detectPrefabOverridesThisDraw)
            PrefabUtility.DetectGOOverrides(go);

        paper.Box("gi_bottom_pad").Height(20);
    }

    /// <summary>
    /// Draws a Prefab Asset's root Transform and Components in-place inside <see cref="PrefabAssetEditor"/>
    /// without treating the temporary root as a scene prefab instance or triggering override detection.
    /// </summary>
    internal static void DrawPrefabAssetRoot(Paper paper, XEngine.Scribe.FontFile font, GameObject root, bool readOnly, bool debug = false)
    {
        s_detectPrefabOverridesThisDraw = false;
        using (Origami.BeginReadOnlyScope(readOnly))
        {
            if (root.RectTransform != null)
                DrawRectTransform(paper, font, root);
            else
                DrawTransform(paper, font, root);

            EditorGUI.Divider(paper, "gi_prefab_sep_transform", 6f);
            DrawComponents(paper, font, root, debug);

            if (!readOnly && !Application.IsPlaying)
                DrawAddComponentButton(paper, font, root);
        }
    }

    /// <summary>
    /// Unity URP inspector-open behavior: cameras and lights pick up additional data the first
    /// time they are inspected in edit mode.
    /// </summary>
    private static void EnsureStandardAdditionalData(GameObject go)
    {
        Camera? camera = go.GetComponent<Camera>();
        if (camera != null && StandardAdditionalCameraData.Find(camera) == null)
        {
            StandardAdditionalCameraData.GetOrAdd(camera);
            EditorSceneManager.MarkDirty("Standard additional camera data", "editor");
        }

        Light? light = go.GetComponent<Light>();
        if (light != null && StandardAdditionalLightData.Find(light) == null)
        {
            StandardAdditionalLightData.GetOrAdd(light);
            EditorSceneManager.MarkDirty("Standard additional light data", "editor");
        }
    }

    // Sections (Transform + each component) remember their collapsed state here; absent = expanded.
    private static readonly HashSet<string> _collapsedSections = new();
    private static readonly List<MonoBehaviour> s_drawComponents = new();
    private static readonly HashSet<string> s_overriddenFields = new();
    private static long s_lastPrefabOverrideStamp = long.MinValue;
    private static bool s_detectPrefabOverridesThisDraw;

    /// <summary>
    /// Echo-serialize prefab fields only when selection or scene version changed. Idle inspector
    /// frames keep highlighting from the stored override list.
    /// </summary>
    internal static bool BeginPrefabOverrideDetect()
    {
        long stamp = EditorSceneManager.ChangeVersion ^ (Selection.ChangeVersion << 20);
        if (stamp == s_lastPrefabOverrideStamp)
            return false;
        s_lastPrefabOverrideStamp = stamp;
        return true;
    }

    private static bool IsExpanded(string id) => !_collapsedSections.Contains(id);
    private static void ToggleSection(string id) { if (!_collapsedSections.Add(id)) _collapsedSections.Remove(id); }
    private sealed record ComponentTitle(string Text);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, ComponentTitle> s_componentTitles = new();
    private static string GetComponentTitle(Type type) => s_componentTitles.GetValue(type,
        static t => new ComponentTitle(InspectorMetadataBridge.ResolveTypeLabel(t) ?? PropertyGridUtils.NicifyName(t.Name))).Text;

    private static bool SectionHeader(Paper paper, XEngine.Scribe.FontFile font, string id,
        string glyph, string title, Color titleColor, Action? trailing = null, Action? onDragStart = null,
        Action? enabledControl = null, Type? iconType = null, Texture2D? thumbnail = null,
        GameObject? reorderGo = null, int reorderVisibleIdx = -1, MonoBehaviour? reorderSelf = null)
    {
        bool expanded = IsExpanded(id);
        bool unityInspector = EditorGUI.UsesCompactInspectorStyle;
        // Component headers sit a couple of pixels deeper than property labels so the
        // disclosure, type icon and enable toggle form a clear nested hierarchy.
        float leftPadding = 4f + (unityInspector ? EditorGUI.CompactInspectorLeftGutterExtra + 2f : 0f);
        float rightPadding = 2f + (unityInspector ? EditorGUI.CompactInspectorRightGutterExtra : 0f);
        var semi = (unityInspector ? EditorTheme.FontBold : EditorTheme.FontSemiBold) ?? font;
        var headRow = paper.Row(UiId.Underscore(id, "head")).Height(22)
            .Padding(leftPadding, rightPadding, 0, 0).RowBetween(2);
        using (headRow.Enter())
        {
            // INSP-08: Allow dropping a dragged sibling component directly onto another component's
            // header (upper half inserts before, lower half inserts after), matching Unity 7 UX.
            if (reorderGo != null && reorderVisibleIdx >= 0
                && (DragDrop.IsDragging || DragDrop.IsDropFrame)
                && DragDrop.GetPayload<ComponentDragPayload>() is { } dp
                && dp.GameObject == reorderGo && dp.Component != reorderSelf)
            {
                bool headHovered = paper.IsParentHovered;
                if (headHovered)
                {
                    var headRect = headRow._handle.Data.LayoutRect;
                    bool insertBefore = headRect.Size.Y <= 0 || paper.PointerPos.Y < headRect.Min.Y + headRect.Size.Y * 0.5f;
                    DragDrop.SetVisualMode(paper, DragVisualMode.Move);
                    paper.Box(UiId.Underscore(id, "reord_hl"))
                        .PositionType(PositionType.SelfDirected)
                        .Position(0, insertBefore ? 0 : Math.Max(0f, (float)headRect.Size.Y - 2f))
                        .Size(UnitValue.Stretch(), 2)
                        .BackgroundColor(EditorTheme.Purple400)
                        .IsNotInteractable();
                    var dropped = DragDrop.AcceptDrop<ComponentDragPayload>(true);
                    if (dropped != null && dropped.GameObject == reorderGo)
                        MoveComponentTo(reorderGo, dropped.Component, insertBefore ? reorderVisibleIdx : reorderVisibleIdx + 1);
                }
            }
            var clickRow = paper.Row(UiId.Underscore(id, "hclick")).Width(UnitValue.Stretch()).Height(22).RowBetween(2)
                .OnClick(id, (i, _) => ToggleSection(i));
            if (!unityInspector)
                clickRow.Hovered.BackgroundColor(Color.FromArgb(13, EditorTheme.Purple400)).End();
            if (onDragStart != null)
                clickRow.OnDragStart(0, (_, _) => onDragStart());

            using (clickRow.Enter())
            {
                int headerId = clickRow._handle.Data.ID;
                bool focused = paper.IsElementFocused(headerId);
                var arrow = paper.Box(UiId.Underscore(id, "chev")).Width(11).Height(22).IsNotInteractable();
                if (unityInspector)
                    arrow.Icon(paper, EditorFoldoutIcons.Instance.GetIcon(expanded,
                        paper.IsElementHovered(headerId) && paper.IsPointerDown(PaperMouseBtn.Left), focused,
                        paper.DisplayFramebufferScale.X), EditorTheme.IsLight ? EditorTheme.Ink500 : Color.White, size: 13);
                else arrow.Text(expanded ? EditorIcons.ChevronDown : EditorIcons.ChevronRight, font)
                    .TextColor(EditorTheme.Ink300).FontSize(10f).Alignment(TextAlignment.MiddleCenter);

                var typeIcon = paper.Box(UiId.Underscore(id, "ico")).Width(16).Height(22).IsNotInteractable();
                if (unityInspector && thumbnail is { IsDisposed: false })
                    typeIcon.OnPostLayout((handle, _) => DrawMaterialTitleThumbnail(paper, ref handle, thumbnail));
                else if (unityInspector && ComponentTitleIcon(iconType) is { } image)
                    typeIcon.Icon(paper, image, Color.White, size: 16);
                else typeIcon.Text(glyph, font).TextColor(EditorTheme.AccentText).FontSize(14f).Alignment(TextAlignment.MiddleCenter);

                if (enabledControl != null)
                    using (paper.Box(UiId.Underscore(id, "en_wrap")).Width(UnitValue.Auto).Height(UnitValue.Auto)
                        .Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne).StopEventPropagation().Enter())
                        enabledControl();

                paper.Box(UiId.Underscore(id, "title")).Width(UnitValue.Stretch()).Height(22).Clip().IsNotInteractable()
                    .Text(title, semi).TextColor(unityInspector
                        ? focused
                            ? (EditorTheme.IsLight ? Color.FromArgb(18, 92, 178) : Color.FromArgb(129, 180, 255))
                            : (EditorTheme.IsLight ? EditorTheme.Ink500 : Color.FromArgb(210, 210, 210))
                        : titleColor)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
            }
            if (trailing != null)
            {
                using (paper.Row(UiId.Underscore(id, "actions")).Width(UnitValue.Auto).Height(22)
                    .Enter())
                    trailing();
            }
        }
        return expanded;
    }

    internal static void DrawMaterialTitleThumbnail(Paper paper, ref ElementHandle handle, Texture2D texture, float size = 16f)
    {
        // Borrow the database thumbnail. Exact identity invalidates retained paint after regeneration.
        paper.DrawVersioned(ref handle, "inspector.materialTitle", (ulong)size, 0, texture, null, (canvas, rect) =>
        {
            if (texture.IsDisposed) return;
            float x = (float)rect.Min.X, y = (float)rect.Min.Y + ((float)rect.Size.Y - size) * .5f;
            canvas.DrawImage(texture, x, y, size, size, Color32.FromArgb(255, 255, 255, 255));
        });
    }

    internal static IOrigamiIcon? ComponentTitleIcon(Type? type)
        => HierarchyGlyphIcons.ComponentTitleIcon(type);

    private static void ComponentHeaderButton(Paper paper, string id, string icon, Action onClick,
        float leftSpacing = 0, string? unityIcon = null)
    {
        var font = EditorTheme.DefaultFont;
        var button = paper.Box(id).Size(16, 16).Margin(leftSpacing, UnitValue.Auto,
            UnitValue.StretchOne, UnitValue.StretchOne)
            .Hovered.BackgroundColor(EditorTheme.Hover).End();
        IOrigamiIcon? bitmap = null;
        if (EditorGUI.UsesCompactInspectorStyle && unityIcon != null)
            bitmap = EditorComponentHeaderIcons.For(unityIcon);
        if (bitmap != null)
            button.Icon(paper, bitmap, EditorTheme.Ink300, size: 16);
        else if (font != null)
            button.Text(icon, font).TextColor(EditorTheme.Ink300).FontSize(11f)
                .Alignment(TextAlignment.MiddleCenter);
        button.OnClick(_ => onClick());
    }


    private static void SelDropdown(Paper paper, XEngine.Scribe.FontFile font, string id,
        string? label, string value, string[] options, int current, Action<int> onSelect, bool chevron, UnitValue width,
        string owner, IReadOnlyList<int>? optionValues = null, bool tagSlots = false)
    {
        if (EditorGUI.UsesCompactInspectorStyle)
        {
            InspectorHeaderDropdown.Draw(paper, font, id, owner, label, value, options, current, onSelect, width, optionValues,
                optionValues == null || tagSlots ? "Add Tag..." : "Add Layer...",
                optionValues == null || tagSlots ? ProjectSettingsPanel.OpenTagsAndLayers : ProjectSettingsPanel.OpenLayers,
                numberOptions: !tagSlots);
            return;
        }
        using (paper.Row(id).Width(width).Height(20).Rounded(2).Padding(3, 3, 0, 0).RowBetween(2)
            .BackgroundColor(EditorTheme.Glass)
            .BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
            .Hovered.BorderColor(EditorTheme.BorderStrong).End()
            .OnClick(0, (_, _) => Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
            {
                for (int i = 0; i < options.Length; i++)
                {
                    int idx = i;
                    b.Item(options[idx], () => onSelect(idx), on: idx == current);
                }
            }))
            .Enter())
        {
            if (!string.IsNullOrEmpty(label))
                paper.Box(UiId.Underscore(id, "lbl")).Width(UnitValue.Auto).Height(20).IsNotInteractable()
                    .Text(label, font).TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

            paper.Box(UiId.Underscore(id, "val")).Width(UnitValue.Stretch()).Height(20).Clip().IsNotInteractable()
                .Text(value, font).TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(string.IsNullOrEmpty(label) ? TextAlignment.MiddleLeft : TextAlignment.MiddleRight);

            if (chevron)
                paper.Box(UiId.Underscore(id, "chev")).Width(10).Height(20).IsNotInteractable()
                    .Text(EditorIcons.ChevronDown, font).TextColor(EditorTheme.Ink300).FontSize(9f).Alignment(TextAlignment.MiddleCenter);
        }
    }

    // ================================================================
    //  Multi-object inspector
    // ================================================================

    /// <summary>
    /// Draws the inspector for several GameObjects at once. Shows the transform and the components whose
    /// type is present on every selected object; fields that differ across the selection are flagged as
    /// mixed, and edits apply to all.
    /// </summary>
    public static void DrawMulti(Paper paper, XEngine.Scribe.FontFile font, IReadOnlyList<GameObject> gos, bool debug = false)
    {
        if (gos.Count == 0) return;
        if (gos.Count == 1) { Draw(paper, font, gos[0], debug); return; }

        DrawMultiHeader(paper, font, gos);
        Origami.Separator(paper, "gim_sep_header").Show();
        DrawMultiTransform(paper, font, gos);
        Origami.Separator(paper, "gim_sep_transform").Show();
        DrawMultiComponents(paper, font, gos, debug);

        paper.Box("gim_bottom_pad").Height(20);
    }

    private static void DrawMultiHeader(Paper paper, XEngine.Scribe.FontFile font, IReadOnlyList<GameObject> gos)
    {
        // InspectorPanel reuses its selection lists. Deferred text/menu callbacks must
        // own the displayed set, and a draft must have the identity of that whole set.
        var targets = new GameObject[gos.Count];
        var identity = new System.Text.StringBuilder("gim_name_");
        bool allEnabled = true, anyEnabled = false, allStatic = true, anyStatic = false;
        bool nameMixed = false, tagMixed = false, layerMixed = false;
        for (int i = 0; i < gos.Count; i++)
        {
            var go = targets[i] = gos[i];
            identity.Append(go.InstanceID).Append('_');
            allEnabled &= go.Enabled; anyEnabled |= go.Enabled;
            allStatic &= go.IsStatic; anyStatic |= go.IsStatic;
            nameMixed |= go.Name != gos[0].Name;
            tagMixed |= go.TagIndex != gos[0].TagIndex;
            layerMixed |= go.LayerIndex != gos[0].LayerIndex;
        }
        using (paper.Row("gim_header").Height(42).Margin(0, 0, 4, 2)
            .Padding(6, 6, 0, 0).RowBetween(4).Enter())
        {
            paper.Box("gim_icon").Size(24, 24).IsNotInteractable()
                .Text(EditorIcons.Cubes, font).TextColor(EditorTheme.Ink300)
                .FontSize(16).Alignment(TextAlignment.MiddleCenter);
            using (paper.Column("gim_header_fields").Width(UnitValue.Stretch()).Height(42).Enter())
            {
                using (paper.Row("gim_name_row").Height(20).RowBetween(4).Enter())
                {
                    Origami.Checkbox(paper, "gim_enabled", allEnabled,
                        v => ApplyMultiHeaderChange(targets, "Toggle Enabled", static g => g.Enabled, static (g, x) => g.Enabled = x, v))
                        .Indeterminate(anyEnabled != allEnabled).NoLabel().Show();
                    Origami.TextField(paper, identity.ToString(), nameMixed ? "" : targets[0].Name, v =>
                    {
                        if (!string.IsNullOrWhiteSpace(v))
                            ApplyMultiHeaderChange(targets, "Change Name", static g => g.Name, static (g, x) => g.Name = x, v);
                    }).Width(UnitValue.Stretch()).Height(20).Placeholder(nameMixed ? "—" : "")
                        .Delayed().SelectAllOnFocus().Show();
                    paper.Box("gim_count").Width(UnitValue.Auto).Height(20).IsNotInteractable()
                        .Text($"({targets.Length})", font).TextColor(EditorTheme.Ink300)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                    Origami.Checkbox(paper, "gim_static", allStatic,
                        v => ApplyMultiHeaderChange(targets, "Toggle Static", static g => g.IsStatic, static (g, x) => g.IsStatic = x, v))
                        .Indeterminate(anyStatic != allStatic).LabelRight(Loc.Get("inspector.static")).Show();
                }
                using (paper.Row("gim_tag_layer").Height(20).Margin(0, 0, 2, 0).RowBetween(4).Enter())
                {
                    var tagNames = GetTagChoices(out var tagSlots);
                    int tagIndex = tagMixed ? -1 : Array.IndexOf(tagSlots, targets[0].TagIndex);
                    SelDropdown(paper, font, "gim_tag", Loc.Get("inspector.tag"), tagMixed ? "—" : targets[0].Tag,
                        tagNames, tagIndex, v =>
                        {
                            if ((uint)v < (uint)tagNames.Length)
                                ApplyMultiHeaderChange(targets, "Change Tag", static g => g.TagIndex, static (g, x) => g.TagIndex = x, tagSlots[v]);
                        }, chevron: false, width: UnitValue.Stretch(), owner: identity.ToString(), optionValues: tagSlots, tagSlots: true);

                    var allLayers = TagLayerManager.layers;
                    var layerNames = new List<string>();
                    var layerIndices = new List<int>();
                    for (int i = 0; i < allLayers.Length; i++)
                        if (!string.IsNullOrEmpty(allLayers[i])) { layerNames.Add(allLayers[i]); layerIndices.Add(i); }
                    int layerIndex = layerMixed ? -1 : layerIndices.IndexOf(targets[0].LayerIndex);
                    string layerValue = layerMixed ? "—" : layerIndex >= 0 ? layerNames[layerIndex] : "";
                    SelDropdown(paper, font, "gim_layer", Loc.Get("inspector.layer"), layerValue,
                        layerNames.ToArray(), layerIndex, v =>
                        {
                            if ((uint)v < (uint)layerIndices.Count)
                                ApplyMultiHeaderChange(targets, "Change Layer", static g => g.LayerIndex, static (g, x) => g.LayerIndex = x, layerIndices[v]);
                        }, chevron: false, width: UnitValue.Stretch(), owner: identity.ToString(), optionValues: layerIndices);
                }
            }
        }
    }

    private static void ApplyMultiHeaderChange<T>(GameObject[] targets, string description,
        Func<GameObject, T> get, Action<GameObject, T> set, T value)
    {
        // Reject an obsolete scene/menu callback as a whole. Equal values must not
        // dirty the scene or replace a valid Redo chain with an empty edit.
        for (int i = 0; i < targets.Length; i++)
            if (targets[i].IsDisposed || !ReferenceEquals(targets[i].Scene, Scene.Current)
                || !ReferenceEquals(Undo.FindGO(targets[i].Identifier), targets[i])) return;
        var changed = new List<GameObject>(targets.Length);
        for (int i = 0; i < targets.Length; i++)
            if (!EqualityComparer<T>.Default.Equals(get(targets[i]), value)) changed.Add(targets[i]);
        if (changed.Count > 0) Undo.ApplyGameObjectChanges(changed, description, get, set, value);
    }

    private static void DrawMultiTransform(Paper paper, XEngine.Scribe.FontFile font, IReadOnlyList<GameObject> gos)
    {
        using var numeric = Undo.BeginNumericFields(gos, paper);
        var targets = numeric.Targets!;
        paper.Box("gim_transform_header").Height(22).ChildLeft(8)
            .Text($"{EditorIcons.ArrowsUpDownLeftRight}  {Loc.Get("inspector.transform")}", font)
            .TextColor(EditorTheme.Ink500)
            .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

        DrawMultiTransformRow(paper, "gim_pos", Loc.Get("inspector.position"), targets, numeric.Identity, 0);
        DrawMultiTransformRow(paper, "gim_rot", Loc.Get("inspector.rotation"), targets, numeric.Identity, 1);
        DrawMultiTransformRow(paper, "gim_scale", Loc.Get("inspector.scale"), targets, numeric.Identity, 2);
    }

    private static Float3 MultiTransformValue(GameObject go, int property) => property switch
    {
        0 => go.Transform.LocalPosition,
        1 => go.Transform.LocalEulerAngles,
        _ => go.Transform.LocalScale,
    };

    private static float MultiTransformAxis(GameObject go, int property, int axis)
    {
        var value = MultiTransformValue(go, property);
        return axis == 0 ? value.X : axis == 1 ? value.Y : value.Z;
    }

    private static void SetMultiTransformAxis(GameObject go, int property, int axis, float value)
    {
        var vector = MultiTransformValue(go, property);
        if (axis == 0) vector.X = value; else if (axis == 1) vector.Y = value; else vector.Z = value;
        if (property == 0) go.Transform.LocalPosition = vector;
        else if (property == 1) go.Transform.LocalEulerAngles = vector;
        else go.Transform.LocalScale = vector;
    }

    private static void DrawMultiTransformRow(Paper paper, string id, string label,
        IReadOnlyList<GameObject> targets, string identity, int property)
    {
        EditorGUI.Row(paper, id, label, () =>
        {
            using (paper.Row(UiId.Underscore(id, identity)).Height(UnitValue.Auto).RowBetween(6).Enter())
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    int capturedAxis = axis;
                    float value = MultiTransformAxis(targets[0], property, axis);
                    bool mixed = false;
                    for (int i = 1; i < targets.Count; i++)
                        mixed |= !value.Equals(MultiTransformAxis(targets[i], property, axis));
                    string axisLabel = axis == 0 ? "X" : axis == 1 ? "Y" : "Z";
                    var color = TransformAxisLabelColor(axis);
                    Origami.NumericField(paper, $"{id}_{identity}_{axis}", value,
                        v => ApplyMultiTransformAxis(targets, property, capturedAxis, v))
                        .MixedValue(mixed).DraggableLabel(axisLabel, color, compact: true)
                        .Width(UnitValue.Stretch()).Show();
                }
            }
        });
    }

    internal static Color TransformAxisLabelColor(int axis)
    {
        if (EditorGUI.UsesCompactInspectorStyle) return EditorTheme.Ink400;
        return axis switch
        {
            0 => Color.FromArgb(255, 251, 113, 133),
            1 => Color.FromArgb(255, 74, 222, 128),
            2 => Color.FromArgb(255, 96, 165, 250),
            _ => throw new ArgumentOutOfRangeException(nameof(axis)),
        };
    }

    private static void DrawTransformVectorField(Paper paper, string id, Float3 value, Action<Float3> onChange)
    {
        var field = Origami.Float3Field(paper, id, value, onChange);
        if (EditorGUI.UsesCompactInspectorStyle)
            field.AxisLabelColor(TransformAxisLabelColor(0));
        field.Show();
    }

    private static void ApplyMultiTransformAxis(IReadOnlyList<GameObject> targets, int property, int axis, float value)
    {
        for (int i = 0; i < targets.Count; i++)
            if (targets[i].IsDisposed || !ReferenceEquals(targets[i].Scene, Scene.Current)
                || !ReferenceEquals(Undo.FindGO(targets[i].Identifier), targets[i])) return;
        for (int i = 0; i < targets.Count; i++)
        {
            var go = targets[i];
            float before = MultiTransformAxis(go, property, axis);
            if (before.Equals(value)) continue;
            Undo.RecordGameObjectChange(go, $"Change Transform {property}:{axis}", before, value,
                (g, v) => SetMultiTransformAxis(g, property, axis, v),
                get: g => MultiTransformAxis(g, property, axis));
            SetMultiTransformAxis(go, property, axis, value);
        }
    }

    private static void DrawMultiComponents(Paper paper, XEngine.Scribe.FontFile font, IReadOnlyList<GameObject> gos, bool debug = false)
    {
        // Component types in the first object's order, kept only if present on every selected object.
        var orderedTypes = new List<Type>();
        foreach (var c in gos[0].GetComponents<MonoBehaviour>())
        {
            if (c.HideFlags.HasFlag(HideFlags.Hide)) continue;
            if (c is RectTransform) continue; // handled by the transform row at the top
            var ct = c.GetType();
            if (!orderedTypes.Contains(ct)) orderedTypes.Add(ct);
        }

        foreach (var type in orderedTypes)
        {
            var instances = new List<object>(gos.Count);
            bool onAll = true;
            foreach (var go in gos)
            {
                MonoBehaviour? match = null;
                foreach (var c in go.GetComponents<MonoBehaviour>())
                {
                    if (c.HideFlags.HasFlag(HideFlags.Hide)) continue;
                    if (c.GetType() == type) { match = c; break; }
                }
                if (match == null) { onAll = false; break; }
                instances.Add(match);
            }
            if (!onAll) continue;

            string compId = UiId.Cat("gim_comp_", type.Name);
            string icon = GetComponentIcon((MonoBehaviour)instances[0]);

            bool allEn = true, anyEn = false;
            for (int i = 0; i < instances.Count; i++)
            {
                bool enabled = ((MonoBehaviour)instances[i]).Enabled;
                allEn &= enabled; anyEn |= enabled;
            }
            bool expanded = SectionHeader(paper, font, compId, icon, GetComponentTitle(type),
                anyEn ? EditorTheme.Ink500 : EditorTheme.Ink300,
                enabledControl: () => Origami.Checkbox(paper, UiId.Underscore(compId, "en"), allEn,
                    v =>
                    {
                        var actions = new List<(Action, Action)>(instances.Count);
                        foreach (var o in instances)
                        {
                            var c = (MonoBehaviour)o;
                            var cid = c.Identifier;
                            bool old = c.Enabled;
                            actions.Add((() => { var x = Undo.FindComponent(cid); if (x != null) { x.Enabled = old; x.OnValidate(); } },
                                        () => { var x = Undo.FindComponent(cid); if (x != null) { x.Enabled = v; x.OnValidate(); } }));
                            c.Enabled = v; c.OnValidate();
                        }
                        Undo.RegisterActionGroup("Toggle Component", actions);
                    })
                    .Small().Indeterminate(anyEn != allEn).NoLabel().Show(), iconType: type);

            // Reflection-based multi grid (custom single-target editors are bypassed in multi mode).
            if (expanded)
            {
                using var numeric = Undo.BeginComponentNumericFields(compId, instances, paper);
                string gridId = UiId.Underscore(compId, numeric.Identity);
                if (debug)
                    Origami.PropertyGrid(paper, gridId, numeric.ComponentTargets!, EditorApplication.DebugGridConfig).Show();
                else if (type == typeof(SkinnedMeshRenderer))
                    SkinnedMeshRendererEditor.DrawMulti(paper, gridId, numeric.ComponentTargets!);
                else
                    PropertyGridUtils.DrawMulti(paper, gridId, numeric.ComponentTargets!);
            }

            Origami.Separator(paper, UiId.Underscore(compId, "sep")).Show();
        }
    }

    // ================================================================
    //  Header: Name, Enabled, Tag, Layer
    // ================================================================

    private static void DrawHeader(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        var goId = go.Identifier;

        using (paper.Row("gi_header")
            .Height(46)
            .Margin(0, 0, 4, 2)
            .Padding(6, 6, 0, 0)
            .RowBetween(4)
            .Enter())
        {
            // Icon selector (Unity's top-left "Select icon").
            using (paper.Box("gi_icon_btn")
                .Width(24).Height(24).Rounded(2)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Cursor(PaperCursor.Pointer)
                .OnClick(go, (g, _) => DrawIconMenu(paper, g))
                .Enter())
            {
                if (GameObjectIcons.HasIcon(go))
                    GameObjectIcons.Draw(paper, "gi_icon", go, size: 16f, slot: 24);
                else
                    paper.Box("gi_icon_none").Width(24).Height(24).IsNotInteractable()
                        .Text(EditorIcons.Cube, font).TextColor(EditorTheme.Ink300)
                        .FontSize(14f).Alignment(TextAlignment.MiddleCenter);
            }

            using (paper.Column("gi_header_fields").Width(UnitValue.Stretch()).Height(46).Enter())
            {
                using (paper.Row("gi_name_row").Height(22).RowBetween(4).Enter())
                {
                    Origami.Checkbox(paper, "gi_enabled", go.Enabled,
                        v => { Undo.RecordGameObjectChange(go, "Toggle Enabled", go.Enabled, v, (g, x) => g.Enabled = x); go.Enabled = v; EditorSceneManager.MarkDirty(); })
                        .NoLabel().Show();

                    Origami.TextField(paper, UiId.Cat("gi_name_", goId), go.Name, v =>
                        {
                            if (!go.IsDisposed && ReferenceEquals(Undo.FindGO(goId), go)
                                && !string.IsNullOrWhiteSpace(v) && v != go.Name)
                            {
                                Undo.RecordGameObjectChange(go, "Change Name", go.Name, v, (g, x) => g.Name = x);
                                go.Name = v;
                                EditorSceneManager.MarkDirty("Change Name");
                            }
                        })
                        .Width(UnitValue.Stretch()).Height(22).Delayed().SelectAllOnFocus()
                        .Show();

                    Origami.Checkbox(paper, "gi_static", go.IsStatic,
                        v =>
                        {
                            Undo.RecordGameObjectChange(go, "Toggle Static", go.IsStatic, v, (g, x) => g.IsStatic = x);
                            go.IsStatic = v;
                            EditorSceneManager.MarkDirty();

                            // Offer to cascade the change to the whole subtree.
                            if (go.ChildCount > 0)
                                Origami.Confirm("Apply to Children?",
                                    $"Also set Static = {v} on all child objects of \"{go.Name}\"?",
                                    () => ApplyStaticToChildren(go, v));
                        }).LabelRight(Loc.Get("inspector.static")).Show();
                }

                // Tag + Layer row (label-inside sel dropdowns)
                using (paper.Row("gi_tag_layer")
                    .Height(20)
                    .Margin(0, 0, 2, 0)
                    .RowBetween(4)
                    .Enter())
                {
                    var tagNames = GetTagChoices(out var tagSlots);
                    int tagIdx = Array.IndexOf(tagSlots, go.TagIndex);
                    SelDropdown(paper, font, "gi_tag", Loc.Get("inspector.tag"), go.Tag, tagNames, tagIdx,
                        v =>
                        {
                            if (v >= 0 && v < tagNames.Length && tagSlots[v] != go.TagIndex)
                            {
                                var newTag = tagSlots[v];
                                Undo.RecordGameObjectChange(go, "Change Tag", go.TagIndex, newTag, (g, x) => g.TagIndex = x);
                                go.TagIndex = newTag;
                                EditorSceneManager.MarkDirty();
                            }
                        }, chevron: false, width: UnitValue.Stretch(), owner: UiId.Cat("go_", go.InstanceID), optionValues: tagSlots, tagSlots: true);

                    var allLayers = TagLayerManager.layers;
                    var layerNames = new List<string>();
                    var layerIndices = new List<int>();
                    for (int i = 0; i < allLayers.Length; i++)
                        if (!string.IsNullOrEmpty(allLayers[i])) { layerNames.Add(allLayers[i]); layerIndices.Add(i); }

                    int selLayer = layerIndices.IndexOf(go.LayerIndex);
                    if (selLayer < 0) selLayer = 0;
                    string layerVal = selLayer >= 0 && selLayer < layerNames.Count ? layerNames[selLayer] : "";
                    SelDropdown(paper, font, "gi_layer", Loc.Get("inspector.layer"), layerVal, layerNames.ToArray(), selLayer,
                        v =>
                        {
                            if (v >= 0 && v < layerIndices.Count && layerIndices[v] != go.LayerIndex)
                            {
                                var newIdx = layerIndices[v];
                                Undo.RecordGameObjectChange(go, "Change Layer", go.LayerIndex, newIdx, (g, x) => g.LayerIndex = x);
                                go.LayerIndex = newIdx;
                                EditorSceneManager.MarkDirty();
                            }
                        }, chevron: false, width: UnitValue.Stretch(), owner: UiId.Cat("go_", go.InstanceID), optionValues: layerIndices);
                }
            }
        }
    }

    /// <summary>Icon picker for a GameObject: none / label colors / custom texture asset.</summary>
    private static void DrawIconMenu(Paper paper, GameObject go)
    {
        Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
        {
            b.Header(Loc.Get("inspector.select_icon"));

            b.Item(Loc.Get("common.none"), () => SetIcon(go, 0, ""), icon: EditorIcons.Ban);

            string[] names = { Loc.Get("icon.gray"), Loc.Get("icon.blue"), Loc.Get("icon.cyan"), Loc.Get("icon.green"),
                Loc.Get("icon.yellow"), Loc.Get("icon.orange"), Loc.Get("icon.red"), Loc.Get("icon.purple") };
            for (int i = 0; i < GameObjectIcons.LabelColors.Length; i++)
            {
                int idx = i + 1;
                string label = i < names.Length ? names[i] : idx.ToString();
                b.Item(label, () => SetIcon(go, idx, ""), on: go.LabelIcon == idx && go.IconAssetGuid.Length == 0);
            }

            b.Separator();
            b.Item(Loc.Get("icon.other_texture"), () =>
                GUI.Popups.SelectorModal.Open(Loc.Get("inspector.select_icon"), typeof(Runtime.Resources.Texture2D),
                    GUI.Popups.SelectorTabs.Assets, asset =>
                    {
                        var tex = asset as Runtime.Resources.Texture2D;
                        SetIcon(go, 0, tex != null ? tex.AssetID.ToString() : "");
                    }), icon: EditorIcons.Image);
        });
    }

    private static void SetIcon(GameObject go, int labelIcon, string iconGuid)
    {
        int oldLabel = go.LabelIcon;
        string oldGuid = go.IconAssetGuid;
        Undo.RegisterAction("Set GameObject Icon",
            undo: () => { var g = Undo.FindGO(go.Identifier); if (g != null) { g.LabelIcon = oldLabel; g.IconAssetGuid = oldGuid; } },
            redo: () => { var g = Undo.FindGO(go.Identifier); if (g != null) { g.LabelIcon = labelIcon; g.IconAssetGuid = iconGuid; } });
        go.LabelIcon = labelIcon;
        go.IconAssetGuid = iconGuid;
        EditorSceneManager.MarkDirty();
    }

    /// <summary>Set <see cref="GameObject.IsStatic"/> on every descendant of <paramref name="go"/> as a single grouped undo step.</summary>
    private static void ApplyStaticToChildren(GameObject go, bool value)
    {
        var changing = new List<GameObject>();
        foreach (var child in go.GetChildrenDeep())
        {
            if (child.IsStatic != value)
                changing.Add(child);
        }
        if (changing.Count == 0) return;
        Undo.ApplyGameObjectChanges(changing, "Toggle Static", g => g.IsStatic, (g, x) => g.IsStatic = x, value);
    }

    /// <summary>
    /// Renders an auto-width label followed by the caller's control filling the remainder.
    /// Used for the Tag/Layer header where we want compact label gutters, not the inspector's
    /// fixed-width LabelWidth gutter.
    /// </summary>
    private static void DrawInlineLabeled(Paper paper, string id, string label,
        XEngine.Scribe.FontFile font, Action drawControl)
    {
        using (paper.Row(id).Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).RowBetween(4).Enter())
        {
            paper.Box(UiId.Underscore(id, "lbl"))
                .Width(UnitValue.Auto).Height(EditorTheme.RowHeight)
                .Margin(4, 4, 0, 0)
                .IsNotInteractable()
                .Text(label, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSize);

            using (paper.Box(UiId.Underscore(id, "ctl")).Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).Enter())
            {
                drawControl();
            }
        }
    }

    // ================================================================
    //  Transform
    // ================================================================

    private static void DrawTransform(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        using var numeric = Undo.BeginNumericFields(go, paper);
        var t = go.Transform;
        var goId = go.Identifier;

        bool expanded = SectionHeader(paper, font, "gi_transform", EditorIcons.ArrowsUpDownLeftRight,
            Loc.Get("inspector.transform"), EditorTheme.Ink500, () =>
            {
                if (!EditorGUI.UsesCompactInspectorStyle)
                    ComponentHeaderButton(paper, "gi_tf_reset", EditorIcons.ArrowRotateRight, () => ResetTransform(go));
                ComponentHeaderButton(paper, "gi_tf_dots", EditorIcons.EllipsisVertical, () =>
                    Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
                        b.Item(Loc.Get("inspector.reset"), () => ResetTransform(go), icon: EditorIcons.ArrowRotateRight)),
                    unityIcon: "Popup");
            }, iconType: typeof(Transform));
        if (!expanded) return;

        // Position
        var pos = t.LocalPosition;
        EditorGUI.TransformVectorRow(paper, "gi_pos", Loc.Get("inspector.position"), () =>
            DrawTransformVectorField(paper, UiId.Underscore("gi_pos_vf", numeric.Identity), pos, v => { Undo.RecordGameObjectChange(go, "Change Position", t.LocalPosition, v, (g, x) => g.Transform.LocalPosition = x, coalesce: true, get: static g => g.Transform.LocalPosition); t.LocalPosition = v; }));

        // Rotation (as euler)
        var euler = t.LocalEulerAngles;
        EditorGUI.TransformVectorRow(paper, "gi_rot", Loc.Get("inspector.rotation"), () =>
            DrawTransformVectorField(paper, UiId.Underscore("gi_rot_vf", numeric.Identity), euler, v => { Undo.RecordGameObjectChange(go, "Change Rotation", t.LocalEulerAngles, v, (g, x) => g.Transform.LocalEulerAngles = x, coalesce: true, get: static g => g.Transform.LocalEulerAngles); t.LocalEulerAngles = v; }));

        // Scale
        var scale = t.LocalScale;
        EditorGUI.TransformVectorRow(paper, "gi_scale", Loc.Get("inspector.scale"), () =>
            DrawTransformVectorField(paper, UiId.Underscore("gi_scale_vf", numeric.Identity), scale, v => { Undo.RecordGameObjectChange(go, "Change Scale", t.LocalScale, v, (g, x) => g.Transform.LocalScale = x, coalesce: true, get: static g => g.Transform.LocalScale); t.LocalScale = v; }));
    }

    private static void ResetTransform(GameObject go)
    {
        var t = go.Transform;
        var goId = go.Identifier;
        var (oldP, oldR, oldS) = (t.LocalPosition, t.LocalEulerAngles, t.LocalScale);
        Undo.RegisterAction("Reset Transform",
            undo: () => { var g = Undo.FindGO(goId); if (g != null) { g.Transform.LocalPosition = oldP; g.Transform.LocalEulerAngles = oldR; g.Transform.LocalScale = oldS; } },
            redo: () => { var g = Undo.FindGO(goId); if (g != null) { g.Transform.LocalPosition = Float3.Zero; g.Transform.LocalEulerAngles = Float3.Zero; g.Transform.LocalScale = Float3.One; } });
        t.LocalPosition = Float3.Zero;
        t.LocalEulerAngles = Float3.Zero;
        t.LocalScale = Float3.One;
    }

    private static readonly (Float2 min, Float2 max)[,] AnchorPresets = new (Float2, Float2)[4, 4]
    {
        // Row 0: top fixed (TopLeft, TopCenter, TopRight) + horizontal-stretch top
        { (new(0f, 1f), new(0f, 1f)),     (new(0.5f, 1f), new(0.5f, 1f)),     (new(1f, 1f), new(1f, 1f)),     (new(0f, 1f), new(1f, 1f)) },
        // Row 1: middle fixed (MidLeft, MidCenter, MidRight) + horizontal-stretch middle
        { (new(0f, 0.5f), new(0f, 0.5f)), (new(0.5f, 0.5f), new(0.5f, 0.5f)), (new(1f, 0.5f), new(1f, 0.5f)), (new(0f, 0.5f), new(1f, 0.5f)) },
        // Row 2: bottom fixed (BottomLeft, BottomCenter, BottomRight) + horizontal-stretch bottom
        { (new(0f, 0f), new(0f, 0f)),     (new(0.5f, 0f), new(0.5f, 0f)),     (new(1f, 0f), new(1f, 0f)),     (new(0f, 0f), new(1f, 0f)) },
        // Row 3: vertical-stretch (left, center, right) + stretch-all
        { (new(0f, 0f), new(0f, 1f)),     (new(0.5f, 0f), new(0.5f, 1f)),     (new(1f, 0f), new(1f, 1f)),     (new(0f, 0f), new(1f, 1f)) },
    };

    private static bool ApproxEq(Float2 a, Float2 b)
        => System.Math.Abs(a.X - b.X) < 1e-4f && System.Math.Abs(a.Y - b.Y) < 1e-4f;

    private static void DrawRectTransform(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        using var numeric = Undo.BeginNumericFields(go, paper);
        var rt = go.RectTransform!;
        var t = go.Transform;
        string id = numeric.Identity;

        if (EditorGUI.UsesCompactInspectorStyle)
        {
            if (!SectionHeader(paper, font, "gi_rect_transform", EditorIcons.VectorSquare,
                "Rect Transform", EditorTheme.Ink500, iconType: typeof(RectTransform)))
                return;
        }
        else
        {
            paper.Box("gi_rt_header").Height(22).ChildLeft(8)
                .Text($"{EditorIcons.VectorSquare}  Rect Transform", font)
                .TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);
        }

        // Top block: 4x4 anchor preset grid on the left, position + size fields filling the rest.
        using (paper.Row("gi_rt_top").Height(UnitValue.Auto).RowBetween(8).Margin(4, 4, 2, 2).Enter())
        {
            DrawAnchorPresetGrid(paper, font, go, rt);

            using (paper.Column("gi_rt_top_right").Width(UnitValue.Stretch()).Height(UnitValue.Auto).Enter())
            {
                DrawPositionRow(paper, font, go, rt, t, id);
                DrawSizeRow(paper, font, go, rt, id);
                DrawPivotRow(paper, font, go, rt, id);
            }
        }


        // Anchors (Min/Max) exposed for fine-grained tweaking outside the preset grid.
        EditorGUI.Row(paper, "gi_rt_amin", "Anchor Min", () =>
        {
            Origami.Float2Field(paper, UiId.Underscore("gi_rt_amin_vf", id), rt.AnchorMin, v =>
            {
                Undo.Snapshot(rt);
                SetAnchorsPreservingRect(rt, v, rt.AnchorMax);
                EditorSceneManager.MarkDirty();
            }).Show();
        });

        EditorGUI.Row(paper, "gi_rt_amax", "Anchor Max", () =>
        {
            Origami.Float2Field(paper, UiId.Underscore("gi_rt_amax_vf", id), rt.AnchorMax, v =>
            {
                Undo.Snapshot(rt);
                SetAnchorsPreservingRect(rt, rt.AnchorMin, v);
                EditorSceneManager.MarkDirty();
            }).Show();
        });

        // Rotation (as euler) and scale come from the underlying Transform.
        var euler = t.LocalEulerAngles;
        EditorGUI.Row(paper, "gi_rt_rot", "Rotation", () =>
        {
            DrawTransformVectorField(paper, UiId.Underscore("gi_rt_rot_vf", id), euler, v =>
            {
                Undo.RecordGameObjectChange(go, "Change Rotation", t.LocalEulerAngles, v,
                    (g, x) =>
                    {
                        g.Transform.LocalEulerAngles = x;
                        rt.MarkLayoutDirty();
                    }, coalesce: true, get: static g => g.Transform.LocalEulerAngles);
                t.LocalEulerAngles = v;
                rt.MarkLayoutDirty();
                EditorSceneManager.MarkDirty();
            });
        });

        var scale = t.LocalScale;
        EditorGUI.Row(paper, "gi_rt_scale", "Scale", () =>
        {
            DrawTransformVectorField(paper, UiId.Underscore("gi_rt_scale_vf", id), scale, v =>
            {
                Undo.RecordGameObjectChange(go, "Change Scale", t.LocalScale, v, (g, x) =>
                    {
                        g.Transform.LocalScale = x;
                        rt.MarkLayoutDirty();
                    },
                    coalesce: true, get: static g => g.Transform.LocalScale);
                t.LocalScale = v;
                rt.MarkLayoutDirty();
                EditorSceneManager.MarkDirty();
            });
        });
    }

    /// <summary>
    /// Renders the 4x4 anchor preset grid. The active preset is highlighted; clicking a cell
    /// applies its (AnchorMin, AnchorMax) to the RectTransform.
    /// </summary>
    // Cached row/cell element ids for the anchor preset grid (constant strings; avoids
    // rebuilding interpolated ids every frame while a RectTransform is selected).
    private static readonly string[] AnchorPresetRowIds =
        { "gi_rt_apreset_r0", "gi_rt_apreset_r1", "gi_rt_apreset_r2", "gi_rt_apreset_r3" };
    private static readonly string[,] AnchorPresetCellIds = new string[4, 4];

    private static void DrawAnchorPresetGrid(Paper paper, XEngine.Scribe.FontFile font, GameObject go, RectTransform rt)
    {
        const float CellSize = 22f;
        const float CellGap = 2f;
        const float GridPad = 4f;
        const float GridSize = CellSize * 4 + CellGap * 3 + GridPad * 2;

        if (AnchorPresetCellIds[0, 0] == null)
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    AnchorPresetCellIds[r, c] = $"gi_rt_acell_{r}_{c}";

        using (paper.Column("gi_rt_apreset")
            .Width(GridSize).Height(GridSize)
            .BackgroundColor(EditorTheme.Neutral200)
            .BorderColor(EditorTheme.Ink100).BorderWidth(1)
            .Rounded(3)
            .ChildLeft(GridPad).ChildRight(GridPad).ChildTop(GridPad).ChildBottom(GridPad)
            .ColBetween(CellGap)
            .Enter())
        {
            for (int row = 0; row < 4; row++)
            {
                using (paper.Row(AnchorPresetRowIds[row])
                    .Height(CellSize).RowBetween(CellGap).Enter())
                {
                    for (int col = 0; col < 4; col++)
                    {
                        var preset = AnchorPresets[row, col];
                        DrawAnchorPresetCell(paper, AnchorPresetCellIds[row, col], go, rt,
                            preset.min, preset.max, CellSize);
                    }
                }
            }
        }
    }

    private static void DrawAnchorPresetCell(Paper paper, string id, GameObject go, RectTransform rt,
        Float2 minPreset, Float2 maxPreset, float cellSize)
    {
        bool isFixed = ApproxEq(minPreset, maxPreset);
        bool isActive = ApproxEq(rt.AnchorMin, minPreset) && ApproxEq(rt.AnchorMax, maxPreset);

        var bg = isActive ? EditorTheme.Purple400 : EditorTheme.Neutral300;
        var hoverBg = isActive ? EditorTheme.Purple400 : EditorTheme.Neutral400;
        var indicator = isActive ? EditorTheme.Neutral200 : EditorTheme.Purple400;

        using (paper.Box(id)
            .Width(cellSize).Height(cellSize)
            .BackgroundColor(bg)
            .Hovered.BackgroundColor(hoverBg).End()
            .BorderColor(EditorTheme.Ink100).BorderWidth(1)
            .Rounded(2)
            .OnClick((go, minPreset, maxPreset), (cap, _) =>
            {
                var (capGo, capMin, capMax) = cap;
                var r = capGo.RectTransform;
                if (r == null) return;

                // Changing the anchor preset re-parameterizes the rect but must keep it visually put,
                // so it re-solves SizeDelta/AnchoredPosition. Snapshot the full solved state both ways
                // so undo/redo restore the exact values rather than re-deriving them.
                var oldMin = r.AnchorMin; var oldMax = r.AnchorMax;
                var oldSize = r.SizeDelta; var oldPos = r.AnchoredPosition;

                SetAnchorsPreservingRect(r, capMin, capMax);
                EditorSceneManager.MarkDirty();

                var newMin = r.AnchorMin; var newMax = r.AnchorMax;
                var newSize = r.SizeDelta; var newPos = r.AnchoredPosition;

                Undo.RegisterAction("Change Anchor Preset",
                    undo: () => { var rr = capGo.RectTransform; if (rr != null) { rr.AnchorMin = oldMin; rr.AnchorMax = oldMax; rr.SizeDelta = oldSize; rr.AnchoredPosition = oldPos; } },
                    redo: () => { var rr = capGo.RectTransform; if (rr != null) { rr.AnchorMin = newMin; rr.AnchorMax = newMax; rr.SizeDelta = newSize; rr.AnchoredPosition = newPos; } });
            })
            .Enter())
        {
            // Inner drawable area (cell minus 2px border on each side).
            float inner = cellSize - 4f;

            if (isFixed)
            {
                // Fixed anchor: small dot positioned at the preset corner of the cell.
                // The cell is drawn in the editor's Y-down PaperUI, so flip the anchor's
                // +Y-up Y to place a Y=1 (top) anchor at the visual top of the cell.
                const float DotSize = 4f;
                float range = inner - DotSize;
                float dx = 2f + (float)minPreset.X * range;
                float dy = 2f + (1f - (float)minPreset.Y) * range;
                paper.Box(UiId.Underscore(id, "dot"))
                    .PositionType(PositionType.SelfDirected)
                    .Position(dx, dy)
                    .Width(DotSize).Height(DotSize)
                    .BackgroundColor(indicator)
                    .IsNotInteractable()
                    .Rounded(2);
            }
            else
            {
                // Stretch preset: a bar visualizing the spanned axis (or a filled square for stretch-all).
                bool stretchX = !ApproxEq(new Float2(minPreset.X, 0), new Float2(maxPreset.X, 0));
                bool stretchY = !ApproxEq(new Float2(0, minPreset.Y), new Float2(0, maxPreset.Y));

                const float BarThickness = 4f;
                float bx, by, bw, bh;

                if (stretchX && !stretchY)
                {
                    // Horizontal bar at a fixed Y flip the +Y-up anchor Y for Y-down PaperUI.
                    bx = 2f;
                    by = 2f + (1f - (float)minPreset.Y) * (inner - BarThickness);
                    bw = inner;
                    bh = BarThickness;
                }
                else if (stretchY && !stretchX)
                {
                    bx = 2f + (float)minPreset.X * (inner - BarThickness);
                    by = 2f;
                    bw = BarThickness;
                    bh = inner;
                }
                else
                {
                    // Stretch in both axes fill the cell.
                    bx = 2f;
                    by = 2f;
                    bw = inner;
                    bh = inner;
                }

                paper.Box(UiId.Underscore(id, "bar"))
                    .PositionType(PositionType.SelfDirected)
                    .Position(bx, by)
                    .Width(bw).Height(bh)
                    .BackgroundColor(indicator)
                    .IsNotInteractable()
                    .Rounded(1);
            }
        }
    }

    // Nebula axis colors, matching Origami's vector fields (X red, Y green, Z blue).
    private static readonly System.Drawing.Color AxisXColor = System.Drawing.Color.FromArgb(255, 251, 113, 133);
    private static readonly System.Drawing.Color AxisYColor = System.Drawing.Color.FromArgb(255, 74, 222, 128);
    private static readonly System.Drawing.Color AxisZColor = System.Drawing.Color.FromArgb(255, 96, 165, 250);

    private static bool AxisStretched(float anchorMin, float anchorMax) => MathF.Abs(anchorMin - anchorMax) > 1e-5f;

    // Rect edges relative to their anchors, as functions of AnchoredPosition/SizeDelta/Pivot only
    // (the anchor pixel positions cancel, so no parent rect is needed for these).
    private static float OffsetMin(float anchored, float size, float pivot) => anchored - pivot * size;
    private static float OffsetMax(float anchored, float size, float pivot) => anchored + (1f - pivot) * size;

    // Solve (AnchoredPosition, SizeDelta) for one axis so its min edge (offsetMin) becomes newMin while
    // the max edge is held - i.e. dragging the Left/Bottom field keeps the opposite edge pinned.
    private static void SolveHoldMax(float anchored, float size, float pivot, float newMin, out float outAnchored, out float outSize)
    {
        float omax = OffsetMax(anchored, size, pivot);
        outSize = omax - newMin;
        outAnchored = newMin + pivot * outSize;
    }

    // Solve so the max edge (offsetMax) becomes newMax while the min edge is held (Right/Top field).
    private static void SolveHoldMin(float anchored, float size, float pivot, float newMax, out float outAnchored, out float outSize)
    {
        float omin = OffsetMin(anchored, size, pivot);
        outSize = newMax - omin;
        outAnchored = omin + pivot * outSize;
    }

    private static void NumCell(Paper paper, string id, string label, System.Drawing.Color color, float value, Action<float> onChange)
        => Origami.NumericField<float>(paper, id, value, onChange).DraggableLabel(label, color, compact: true).Show();

    private static void ApplyPosSize(GameObject g, (Float2 pos, Float2 size) v)
    {
        var r = g.RectTransform;
        if (r == null) return;
        r.AnchoredPosition = v.pos;
        r.SizeDelta = v.size;
    }

    // Writes a new value into one axis component of AnchoredPosition/SizeDelta, coalescing the undo so
    // a scrub-drag collapses to a single step. Both are recorded together since a stretched-edge edit
    // moves position and size at once.
    private static void ApplyAxis(GameObject go, RectTransform rt, int axis, float newAnchored, float newSize, string desc)
    {
        Float2 pos = rt.AnchoredPosition, size = rt.SizeDelta;
        Float2 nPos = axis == 0 ? new Float2(newAnchored, pos.Y) : new Float2(pos.X, newAnchored);
        Float2 nSize = axis == 0 ? new Float2(newSize, size.Y) : new Float2(size.X, newSize);
        Undo.RecordGameObjectChange(go, desc, (pos, size), (nPos, nSize), ApplyPosSize, coalesce: true);
        rt.AnchoredPosition = nPos;
        rt.SizeDelta = nSize;
        EditorSceneManager.MarkDirty();
    }

    /// <summary>
    /// Position row. Each axis is contextual (Unity-style): a fixed axis shows Pos X / Pos Y, a
    /// stretched axis shows the edge inset (Left / Top) instead. Z always comes from Transform.LocalPosition.
    /// </summary>
    private static void DrawPositionRow(Paper paper, XEngine.Scribe.FontFile font, GameObject go, RectTransform rt, Transform t, string identity)
    {
        bool sx = AxisStretched(rt.AnchorMin.X, rt.AnchorMax.X);
        bool sy = AxisStretched(rt.AnchorMin.Y, rt.AnchorMax.Y);
        Float2 p = rt.AnchoredPosition, s = rt.SizeDelta, pv = rt.Pivot;

        EditorGUI.Row(paper, "gi_rt_pos", "Position", () =>
        {
            using (paper.Row(UiId.Underscore("gi_rt_pos_r", identity)).Height(UnitValue.Auto).RowBetween(6).Enter())
            {
                if (sx)
                    NumCell(paper, UiId.Underscore("gi_rt_pos_x", identity), "Left", AxisXColor, OffsetMin(p.X, s.X, pv.X), nv =>
                    { SolveHoldMax(p.X, s.X, pv.X, nv, out float a, out float sz); ApplyAxis(go, rt, 0, a, sz, "Rect Left"); });
                else
                    NumCell(paper, UiId.Underscore("gi_rt_pos_x", identity), "X", AxisXColor, p.X, nv =>
                        ApplyAxis(go, rt, 0, nv, rt.SizeDelta.X, "Rect PosX"));

                if (sy)
                    NumCell(paper, UiId.Underscore("gi_rt_pos_y", identity), "Top", AxisYColor, -OffsetMax(p.Y, s.Y, pv.Y), nv =>
                    { SolveHoldMin(p.Y, s.Y, pv.Y, -nv, out float a, out float sz); ApplyAxis(go, rt, 1, a, sz, "Rect Top"); });
                else
                    NumCell(paper, UiId.Underscore("gi_rt_pos_y", identity), "Y", AxisYColor, p.Y, nv =>
                        ApplyAxis(go, rt, 1, nv, rt.SizeDelta.Y, "Rect PosY"));

                NumCell(paper, UiId.Underscore("gi_rt_pos_z", identity), "Z", AxisZColor, t.LocalPosition.Z, nv =>
                {
                    var nl = new Float3(t.LocalPosition.X, t.LocalPosition.Y, nv);
                    Undo.RecordGameObjectChange(go, "Rect PosZ", t.LocalPosition, nl, (g, x) => g.Transform.LocalPosition = x, coalesce: true, get: static g => g.Transform.LocalPosition);
                    t.LocalPosition = nl;
                    EditorSceneManager.MarkDirty();
                });
            }
        }, labelWidth: EditorTheme.LabelWidth / 2f);
    }

    /// <summary>
    /// Size row. Contextual per axis: a fixed axis shows Width / Height, a stretched axis shows the
    /// opposite edge inset (Right / Bottom). An empty third column keeps it aligned with the Z field above.
    /// </summary>
    private static void DrawSizeRow(Paper paper, XEngine.Scribe.FontFile font, GameObject go, RectTransform rt, string identity)
    {
        bool sx = AxisStretched(rt.AnchorMin.X, rt.AnchorMax.X);
        bool sy = AxisStretched(rt.AnchorMin.Y, rt.AnchorMax.Y);
        Float2 p = rt.AnchoredPosition, s = rt.SizeDelta, pv = rt.Pivot;

        EditorGUI.Row(paper, "gi_rt_size", "Size", () =>
        {
            using (paper.Row(UiId.Underscore("gi_rt_size_r", identity)).Height(UnitValue.Auto).RowBetween(6).Enter())
            {
                if (sx)
                    NumCell(paper, UiId.Underscore("gi_rt_size_x", identity), "Right", AxisXColor, -OffsetMax(p.X, s.X, pv.X), nv =>
                    { SolveHoldMin(p.X, s.X, pv.X, -nv, out float a, out float sz); ApplyAxis(go, rt, 0, a, sz, "Rect Right"); });
                else
                    NumCell(paper, UiId.Underscore("gi_rt_size_x", identity), "W", AxisXColor, s.X, nv =>
                        ApplyAxis(go, rt, 0, rt.AnchoredPosition.X, nv, "Rect Width"));

                if (sy)
                    NumCell(paper, UiId.Underscore("gi_rt_size_y", identity), "Bottom", AxisYColor, OffsetMin(p.Y, s.Y, pv.Y), nv =>
                    { SolveHoldMax(p.Y, s.Y, pv.Y, nv, out float a, out float sz); ApplyAxis(go, rt, 1, a, sz, "Rect Bottom"); });
                else
                    NumCell(paper, UiId.Underscore("gi_rt_size_y", identity), "H", AxisYColor, s.Y, nv =>
                        ApplyAxis(go, rt, 1, rt.AnchoredPosition.Y, nv, "Rect Height"));

                paper.Box("gi_rt_size_pad").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            }
        }, labelWidth: EditorTheme.LabelWidth / 2f);
    }

    private static void DrawPivotRow(Paper paper, XEngine.Scribe.FontFile font, GameObject go, RectTransform rt, string identity)
    {

        EditorGUI.Row(paper, "gi_rt_pivot", "Pivot", () =>
        {
            Origami.Float2Field(paper, UiId.Underscore("gi_rt_pivot_vf", identity), rt.Pivot, v =>
            {
                Undo.RecordGameObjectChange(go, "Change Pivot", rt.Pivot, v,
                    (g, x) => { var r = g.RectTransform; if (r != null) r.Pivot = x; }, coalesce: true);
                rt.Pivot = v;
                EditorSceneManager.MarkDirty();
            }).Show();
        }, labelWidth: EditorTheme.LabelWidth/2f);

    }

    // ================================================================
    //  Components
    // ================================================================

    private static void DrawComponents(Paper paper, XEngine.Scribe.FontFile font, GameObject go, bool debug = false)
    {
        if (!Application.IsPlaying)
            EnsureStandardAdditionalData(go);

        go.GetComponents(s_drawComponents);

        // Component drag-to-reorder: while a component of this same GameObject is being dragged,
        // insertion zones appear between the sections (Unity-style blue line drop targets).
        bool dragActive = DragDrop.IsDragging || DragDrop.IsDropFrame;
        var dragPayload = dragActive ? DragDrop.GetPayload<ComponentDragPayload>() : null;
        bool reorderZones = dragPayload is { } dp && dp.GameObject == go && !Application.IsPlaying;
        int visibleIdx = 0;

        for (int i = 0; i < s_drawComponents.Count; i++)
        {
            var comp = s_drawComponents[i];
            if (comp.HideFlags.HasFlag(HideFlags.Hide)) continue;
            if (comp is RectTransform) continue; // drawn at the top in place of Transform

            if (reorderZones)
                DrawReorderZone(paper, go, visibleIdx);

            string compId = UiId.Cat("gi_comp_", comp.Identifier);
            bool isAddedOnPrefab = go.IsPrefabInstance && comp.SourceIdentifier == Guid.Empty
                && PrefabUtility.GetCorrespondingObjectFromSource(comp) == null;
            string compName = isAddedOnPrefab
                ? $"+ {GetComponentTitle(comp.GetType())}"
                : GetComponentTitle(comp.GetType());
            string icon = GetComponentIcon(comp);

            int capturedI = i;
            Color headerColor = !comp.Enabled
                ? EditorTheme.Ink300
                : (isAddedOnPrefab ? EditorHierarchyStyle.PrefabText : EditorTheme.Ink500);
            bool expanded = SectionHeader(paper, font, compId, icon, compName,
                headerColor,
                trailing: () =>
                {
                    // Presets: apply an existing preset or capture the current values as a new one.
                    var presetComp = comp;
                    ComponentHeaderButton(paper, UiId.Underscore(compId, "preset"), EditorIcons.Sliders, () =>
                        BuildPresetMenu(paper, presetComp), unityIcon: "Preset");

                    ComponentHeaderButton(paper, UiId.Underscore(compId, "gear"), EditorIcons.EllipsisVertical, () =>
                        Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
                            BuildComponentContextMenu(b, go, comp, capturedI)),
                        EditorGUI.UsesCompactInspectorStyle ? 4 : 0, unityIcon: "Popup");
                },
                onDragStart: () => DragDrop.StartDrag(new ComponentDragPayload(go, comp)),
                enabledControl: () => Origami.Checkbox(paper, UiId.Underscore(compId, "en"), comp.Enabled,
                    v => { var old = comp.Enabled; var cId = comp.Identifier; Undo.RegisterAction("Toggle Component", () => { var c = Undo.FindComponent(cId); if (c != null) { c.Enabled = old; c.OnValidate(); } }, () => { var c = Undo.FindComponent(cId); if (c != null) { c.Enabled = v; c.OnValidate(); } }); comp.Enabled = v; comp.OnValidate(); })
                    .Small().NoLabel().Show(), iconType: comp.GetType(),
                reorderGo: reorderZones ? go : null, reorderVisibleIdx: visibleIdx, reorderSelf: comp);

            if (expanded)
            {
                // Set overridden field names for PropertyGrid highlighting (supports M4.2 identifier paths & legacy c{idx} paths)
                if (go.IsPrefabInstance)
                {
                    string idPrefix = PrefabUtility.BuildComponentOverridePrefix(go, comp);
                    string legacyPrefix = PrefabUtility.BuildLegacyComponentOverridePrefix(go, i);

                    s_overriddenFields.Clear();
                    // Overrides are stored on the instance root with root-relative paths.
                    var overrideHost = PrefabUtility.GetPrefabInstanceRoot(go) ?? go;
                    foreach (var ov in overrideHost.PrefabOverrides)
                    {
                        if (ov.Path.StartsWith(idPrefix, StringComparison.Ordinal))
                            s_overriddenFields.Add(ov.Path[idPrefix.Length..].Split('.')[0]);
                        else if (ov.Path.StartsWith(legacyPrefix, StringComparison.Ordinal))
                            s_overriddenFields.Add(ov.Path[legacyPrefix.Length..].Split('.')[0]);
                    }
                    PropertyGridUtils.OverriddenFields = s_overriddenFields.Count > 0 ? s_overriddenFields : null;
                }

                // Component body use custom editor or default PropertyGrid. A broken custom editor, a
                // throwing property getter, or a bad [Button] must not take down the whole Inspector.
                // Contain it per component (finally keeps OverriddenFields from leaking to the next).
                try
                {
                    using var numeric = Undo.BeginNumericFields(comp, paper);
                    if (debug)
                    {
                        // Debug mode: raw field grid (private fields included, read-only unless
                        // [SerializeField]); custom component editors are bypassed.
                        Origami.PropertyGrid(paper, compId, comp, EditorApplication.DebugGridConfig)
                            .Overrides(PropertyGridUtils.OverriddenFields)
                            .Show();
                    }
                    else
                    {
                        var customEditor = EditorRegistries.GetCustomEditor(comp.GetType());
                        if (customEditor != null)
                        {
                            customEditor.OnGUI(paper, compId, comp);
                            // Draw [Button] attributed methods for custom editors that don't run PropertyGrid.
                            DrawButtonMethods(paper, UiId.Underscore(compId, "btns"), comp);
                        }
                        else
                        {
                            PropertyGridUtils.Draw(paper, compId, comp);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Runtime.Debug.LogError($"[Inspector] Drawing {comp.GetType().Name} threw and was skipped: {ex.Message}");
                }
                finally
                {
                    PropertyGridUtils.OverriddenFields = null;
                }
            }

            // Echo-serialize only when the selection or scene actually changed — idle inspector
            // frames reuse the stored PrefabOverrides list for highlighting.
            if (go.IsPrefabInstance && s_detectPrefabOverridesThisDraw)
                PrefabUtility.DetectComponentOverrides(go, comp);

            EditorGUI.Divider(paper, UiId.Underscore(compId, "sep"), 6f);
            visibleIdx++;
        }

        if (reorderZones)
            DrawReorderZone(paper, go, visibleIdx);
    }

    /// <summary>An insertion drop target between component sections while reordering.</summary>
    private static void DrawReorderZone(Paper paper, GameObject go, int insertIndex)
    {
        using (paper.Box(UiId.Cat("gi_reorder_", insertIndex))
            .Width(UnitValue.Stretch()).Height(12)
            .Enter())
        {
            bool hovered = paper.IsParentHovered;
            if (hovered) DragDrop.SetVisualMode(paper, DragVisualMode.Move);
            paper.Box(UiId.Underscore(UiId.Cat("gi_reorder_", insertIndex), "ln"))
                .Width(UnitValue.Stretch()).Height(2)
                .Margin(0, 0, 5, 5)
                .BackgroundColor(hovered ? EditorTheme.Purple400 : Color.FromArgb(40, EditorTheme.Purple400))
                .Rounded(1).IsNotInteractable();

            var payload = DragDrop.AcceptDrop<ComponentDragPayload>(hovered);
            if (payload != null && payload.GameObject == go)
                MoveComponentTo(go, payload.Component, insertIndex);
        }
    }

    /// <summary>
    /// Move <paramref name="comp"/> so it sits at <paramref name="insertBeforeVisible"/> among the
    /// visible (non-hidden, non-RectTransform) components. <see cref="GameObject._components"/>
    /// does not contain <see cref="GameObject.Transform"/> (which is a separate field), so index 0
    /// is valid unless a <see cref="RectTransform"/> occupies slot 0. Undoable.
    /// </summary>
    internal static bool MoveComponentTo(GameObject go, MonoBehaviour comp, int insertBeforeVisible)
    {
        if (go == null || comp == null || comp is RectTransform) return false;
        var visible = new List<MonoBehaviour>();
        go.GetComponents(visible);
        for (int i = visible.Count - 1; i >= 0; i--)
        {
            if (visible[i].HideFlags.HasFlag(HideFlags.Hide) || visible[i] is RectTransform)
                visible.RemoveAt(i);
        }

        int clampedVisible = Math.Clamp(insertBeforeVisible, 0, visible.Count);
        int desired = clampedVisible >= visible.Count
            ? go._components.Count
            : go._components.IndexOf(visible[clampedVisible]);
        int oldIdx = go._components.IndexOf(comp);
        if (desired < 0 || oldIdx < 0) return false;

        // Insertion positions after the dragged component shift down one slot once it is removed.
        int minIdx = go._components.Count > 0 && go._components[0] is RectTransform ? 1 : 0;
        int newIdx = oldIdx < desired ? desired - 1 : desired;
        newIdx = Math.Clamp(newIdx, minIdx, go._components.Count - 1);
        if (newIdx == oldIdx) return false;

        var compId = comp.Identifier;
        Undo.RegisterAction("Move Component",
            () => { var c = Undo.FindComponent(compId); if (c != null) { c.SetSiblingIndex(oldIdx); EditorSceneManager.MarkDirty(); } },
            () => { var c = Undo.FindComponent(compId); if (c != null) { c.SetSiblingIndex(newIdx); EditorSceneManager.MarkDirty(); } });
        comp.SetSiblingIndex(newIdx);
        EditorSceneManager.MarkDirty();
        return true;
    }

    private static void BuildComponentContextMenu(ContextBuilder builder, GameObject go, MonoBehaviour comp, int index)
    {
        builder.Item(Loc.Get("inspector.reset"), () =>
        {
            ComponentClipboard.Reset(comp);
            EditorSceneManager.MarkDirty();
        }, icon: EditorIcons.ArrowsRotate);

        builder.Separator();

        builder.Item(Loc.Get("inspector.copy_component"), () => ComponentClipboard.Copy(comp),
            icon: EditorIcons.Copy);
        builder.Item(Loc.Get("inspector.paste_component_as_new"),
            () => { ComponentClipboard.PasteAsNew(go); EditorSceneManager.MarkDirty(); },
            icon: EditorIcons.Paste, enabled: ComponentClipboard.CanPasteAsNew);
        builder.Item(Loc.Get("inspector.paste_component_values"),
            () => { ComponentClipboard.PasteValues(comp); EditorSceneManager.MarkDirty(); },
            icon: EditorIcons.Paste, enabled: ComponentClipboard.CanPasteValues(comp));

        builder.Separator();

        // Menu eligibility is a read-only query. CanDestroy also reports an error,
        // so calling it every repaint floods the Console for required components.
        // Prefab instances support removing both added and inherited components (recording a
        // RemovedComponentOverride for inherited ones).
        bool canRemove = go.IsDisposed || !go.IsComponentRequired(comp, out _);
        builder.Item(Loc.Get("inspector.remove_component"), () =>
        {
            if (go.IsPrefabInstance && comp.SourceIdentifier != Guid.Empty)
            {
                var instRoot = PrefabUtility.GetPrefabInstanceRoot(go) ?? go;
                Guid rootId = instRoot.Identifier;
                Guid targetSrcId = ReferenceEquals(go, instRoot) ? Guid.Empty : go.SourceIdentifier;
                Guid srcCompId = comp.SourceIdentifier;
                Guid compId = comp.Identifier;
                Guid goId = go.Identifier;

                Undo.RegisterAction("Remove Prefab Component",
                    undo: () =>
                    {
                        var r = Undo.FindGO(rootId);
                        if (r == null) return;
                        PrefabUtility.RevertRemovedComponent(r, new RemovedComponentOverride
                        {
                            TargetObjectSourceId = targetSrcId,
                            SourceComponentId = srcCompId,
                        });
                    },
                    redo: () =>
                    {
                        var g = Undo.FindGO(goId);
                        MonoBehaviour? c = g?.GetComponentByIdentifier(compId);
                        if (c == null && g != null)
                        {
                            for (int k = 0; k < g._components.Count; k++)
                                if (g._components[k].SourceIdentifier == srcCompId) { c = g._components[k]; break; }
                        }
                        if (g != null && c != null)
                            PrefabUtility.RemoveComponentFromPrefabInstance(g, c);
                    });

                PrefabUtility.RemoveComponentFromPrefabInstance(go, comp);
                return;
            }

            var serialized = Echo.Serializer.Serialize(comp.GetType(), comp);
            var compType = comp.GetType();
            var compIdLocal = comp.Identifier;
            var compIndex = index;
            var goIdLocal = go.Identifier;
            Undo.RegisterAction("Remove Component",
                undo: () =>
                {
                    var g = Undo.FindGO(goIdLocal);
                    if (g == null) return;
                    var restored = Echo.Serializer.Deserialize(serialized, compType) as MonoBehaviour;
                    if (restored != null)
                    {
                        restored.Identifier = compIdLocal;
                        g.AddComponent(restored);
                        restored.SetSiblingIndex(compIndex);
                    }
                },
                redo: () =>
                {
                    var g = Undo.FindGO(goIdLocal);
                    if (g == null) return;
                    var c = g.GetComponentByIdentifier(compIdLocal);
                    if (c != null) g.RemoveComponent(c);
                });
            go.RemoveComponent(comp);
            EditorSceneManager.MarkDirty();
        }, icon: EditorIcons.Trash, enabled: canRemove);

        builder.Separator();

        var moveCompId = comp.Identifier;
        int minMoveIdx = go._components.Count > 0 && go._components[0] is RectTransform ? 1 : 0;
        builder.Item(Loc.Get("inspector.move_up"), () =>
        {
            if (index > minMoveIdx)
            {
                var oldIdx = index; var newIdx = index - 1;
                Undo.RegisterAction("Move Component Up",
                    () => { var c = Undo.FindComponent(moveCompId); if (c != null) { c.SetSiblingIndex(oldIdx); EditorSceneManager.MarkDirty(); } },
                    () => { var c = Undo.FindComponent(moveCompId); if (c != null) { c.SetSiblingIndex(newIdx); EditorSceneManager.MarkDirty(); } });
                comp.SetSiblingIndex(newIdx);
                EditorSceneManager.MarkDirty();
            }
        }, icon: EditorIcons.ArrowUp, enabled: index > minMoveIdx);

        builder.Item(Loc.Get("inspector.move_down"), () =>
        {
            if (index < go._components.Count - 1)
            {
                var oldIdx = index; var newIdx = index + 1;
                Undo.RegisterAction("Move Component Down",
                    () => { var c = Undo.FindComponent(moveCompId); if (c != null) { c.SetSiblingIndex(oldIdx); EditorSceneManager.MarkDirty(); } },
                    () => { var c = Undo.FindComponent(moveCompId); if (c != null) { c.SetSiblingIndex(newIdx); EditorSceneManager.MarkDirty(); } });
                comp.SetSiblingIndex(newIdx);
                EditorSceneManager.MarkDirty();
            }
        }, icon: EditorIcons.ArrowDown, enabled: index < go._components.Count - 1);

        builder.Separator();

        builder.Item(Loc.Get("inspector.pop_out"), () =>
        {
            ComponentPopoutPanel.PopOut(go, comp);
        }, icon: EditorIcons.ArrowUpRightFromSquare);
    }

    /// <summary>
    /// Preset menu for a component: apply a matching preset, or capture current values as a new
    /// .preset asset. Per-type defaults are managed in the preset asset's own inspector.
    /// </summary>
    private static void BuildPresetMenu(Paper paper, MonoBehaviour comp)
    {
        Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
        {
            b.Header(Loc.Get("presets.preset"));

            var presets = Presets.PresetUtility.FindPresets(comp.GetType());
            if (presets.Count > 0)
            {
                foreach (var (entry, preset) in presets)
                {
                    var capturedPreset = preset;
                    string file = entry.Path;
                    string name = System.IO.Path.GetFileNameWithoutExtension(file);
                    b.Item(name,
                        () =>
                        {
                            Presets.PresetUtility.ApplyToComponent(capturedPreset, comp);
                            EditorSceneManager.MarkDirty();
                        }, icon: EditorIcons.Sliders);
                }
            }
            else
            {
                b.Item(Loc.Get("presets.none_found"), () => { }, enabled: false);
            }

            b.Separator();
            b.Item(Loc.Get("presets.create_new"), () =>
                Presets.PresetUtility.CreatePreset(comp, AssetCreateMenu.GetCurrentFolder()), icon: EditorIcons.Plus);
        });
    }

    // ================================================================
    //  [Button] Methods
    // ================================================================

    public static void DrawButtonMethods(Paper paper, string id, MonoBehaviour comp)
    {
        var methods = comp.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        int btnIdx = 0;
        foreach (var method in methods)
        {
            var btnAttr = method.GetCustomAttribute<ButtonAttribute>();
            if (btnAttr == null) continue;
            if (method.GetParameters().Length > 0) continue; // Only parameterless methods

            string label = btnAttr.Label ?? PropertyGridUtils.NicifyName(method.Name);
            Origami.Button(paper, UiId.Cat(UiId.Underscore(id, ""), btnIdx), label, () => { method.Invoke(comp, null); }).Show();
            btnIdx++;
        }
    }

    // ================================================================
    //  Embedded materials (Unity-style, below Add Component)
    // ================================================================

    private static readonly List<Material> s_embeddedMaterials = new();

    /// <summary>Unique materials referenced by MeshRenderer / SkinnedMeshRenderer on <paramref name="go"/>.</summary>
    public static void CollectRendererMaterials(GameObject go, List<Material> dest)
    {
        dest.Clear();
        if (go == null) return;
        AppendUniqueMaterials(go.GetComponent<MeshRenderer>()?.Materials, dest);
        AppendUniqueMaterials(go.GetComponent<SkinnedMeshRenderer>()?.Materials, dest);
    }

    private static void AppendUniqueMaterials(List<AssetRef<Material>>? refs, List<Material> dest)
    {
        if (refs == null) return;
        for (int i = 0; i < refs.Count; i++)
        {
            // AssetRef is a struct; EnsureLoaded caches on the copy, then write back.
            var aref = refs[i];
            aref.EnsureLoaded();
            refs[i] = aref;
            Material? mat = aref.Res;
            if (mat == null) continue;
            bool seen = false;
            for (int j = 0; j < dest.Count; j++)
            {
                if (ReferenceEquals(dest[j], mat)) { seen = true; break; }
                if (mat.AssetID != Guid.Empty && dest[j].AssetID == mat.AssetID) { seen = true; break; }
            }
            if (!seen) dest.Add(mat);
        }
    }

    private static bool MaterialHeader(Paper paper, XEngine.Scribe.FontFile font, string id,
        string title, Material material, Texture2D? thumbnail)
    {
        bool expanded = IsExpanded(id);
        // Unity's IN BigTitle: 6px top + 21px title spacing + 18px controls + 5px bottom.
        // The 32px preview spans both lines; the 10px inline margin precedes its 6px inset.
        using (paper.Row(UiId.Underscore(id, "head")).Height(50).Margin(0, 0, 6, 4)
            .Padding(16, 6, 6, 5).RowBetween(6)
            .BackgroundColor(EditorTheme.IsLight ? EditorTheme.Neutral300 : Color.FromArgb(62, 62, 62)).Enter())
        {
            var icon = paper.Box(UiId.Underscore(id, "ico")).Size(32, 32)
                .OnClick(id, (i, _) => ToggleSection(i));
            if (thumbnail is { IsDisposed: false })
                icon.OnPostLayout((handle, _) => DrawMaterialTitleThumbnail(paper, ref handle, thumbnail, 32));
            else
                icon.Text(EditorIcons.Palette, font).TextColor(EditorTheme.AccentText)
                    .FontSize(24).Alignment(TextAlignment.MiddleCenter);
            bool focused;
            using (paper.Column(UiId.Underscore(id, "content")).Width(UnitValue.Stretch()).Height(39).Enter())
            {
                var click = paper.Row(UiId.Underscore(id, "hclick")).Height(18)
                    .OnClick(id, (i, _) => ToggleSection(i));
                focused = paper.IsElementFocused(click._handle.Data.ID);
                using (click.Enter())
                    paper.Box(UiId.Underscore(id, "title")).Width(UnitValue.Stretch()).Height(18).Clip().IsNotInteractable()
                        .Text(title, font).FontSize(12)
                        .TextColor(focused
                            ? (EditorTheme.IsLight ? Color.FromArgb(18, 92, 178) : Color.FromArgb(129, 180, 255))
                            : (EditorTheme.IsLight ? EditorTheme.Ink500 : Color.FromArgb(210, 210, 210)))
                        .Alignment(TextAlignment.MiddleLeft);
                paper.Box(UiId.Underscore(id, "gap")).Height(3).IsNotInteractable();
                using (paper.Row(UiId.Underscore(id, "controls")).Height(18).StopEventPropagation().Enter())
                    MaterialEditorGUI.DrawShader(paper, id, material, headerControl: true);
            }
            // Paper offsets SelfDirected children by parent Padding (16, 6), so (-14, 10) places
            // the 13x18 disclosure caret cleanly in the left gutter beside the 32x32 thumbnail.
            var fold = paper.Box(UiId.Underscore(id, "chev")).PositionType(PositionType.SelfDirected)
                .Position(-14, 10).Size(13, 18).OnClick(id, (i, _) => ToggleSection(i));
            int foldId = fold._handle.Data.ID;
            fold.Icon(paper, EditorFoldoutIcons.Instance.GetIcon(expanded,
                paper.IsElementHovered(foldId) && paper.IsPointerDown(PaperMouseBtn.Left),
                focused || paper.IsElementFocused(foldId), paper.DisplayFramebufferScale.X),
                EditorTheme.IsLight ? EditorTheme.Ink500 : Color.White, size: 13);
        }
        return expanded;
    }

    private static void DrawEmbeddedMaterials(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        CollectRendererMaterials(go, s_embeddedMaterials);
        AppendUniqueUiMaterials(go, s_embeddedMaterials);
        if (s_embeddedMaterials.Count == 0) return;
        MaterialEditorGUI.FlushDueSaves();

        EditorGUI.Divider(paper, "gi_sep_mats", 6f);
        for (int i = 0; i < s_embeddedMaterials.Count; i++)
        {
            Material mat = s_embeddedMaterials[i];
            bool readOnlyShared = IsSharedUiMaterial(mat);
            string shaderName = mat.Shader != null ? mat.Shader.Name : "None";
            bool unityInspector = EditorGUI.UsesCompactInspectorStyle;
            string displayName = readOnlyShared
                ? (ReferenceEquals(mat, GameCanvas.SharedTextMaterial) || ReferenceEquals(mat, GameCanvas.SharedTextWorldMaterial)
                    ? "Default Text Material" : "Default UI Material")
                : string.IsNullOrEmpty(mat.Name) ? "Material" : mat.Name;
            string title = unityInspector
                ? $"{displayName} (Material)"
                : string.IsNullOrEmpty(mat.Name) ? shaderName : $"{mat.Name}  ({shaderName})";
            string sid = $"gi_mat_{go.Identifier}_{i}_{mat.AssetID:N}";
            var thumbnail = unityInspector ? EditorAssetBackend.Instance?.GetThumbnailTexture(mat.AssetID) : null;
            bool expanded;
            using (Origami.BeginReadOnlyScope(readOnlyShared))
            {
                expanded = unityInspector ? MaterialHeader(paper, font, sid, title, mat, thumbnail)
                    : SectionHeader(paper, font, sid, EditorIcons.Palette, title, EditorTheme.Ink500);
            }
            if (!expanded)
                continue;

            // Height(Auto) is mandatory inside ScrollView's Auto-height content column; default Stretch
            // collapses the body to 0px and prevents scrolling to overflowing material properties.
            using (Origami.BeginReadOnlyScope(readOnlyShared))
            using (paper.Column(UiId.Underscore(sid, "body"))
                .Height(UnitValue.Auto)
                .Padding(unityInspector ? 0f : 8f, unityInspector ? 0f : 8f, unityInspector ? 2f : 4f, 4f)
                .Enter())
            {
                if (unityInspector) MaterialEditorGUI.DrawProperties(paper, sid, mat, showHeading: false);
                else MaterialEditorGUI.Draw(paper, sid, mat);
            }
        }
    }

    private static void AppendUniqueUiMaterials(GameObject go, List<Material> dest)
    {
        if (go == null) return;
        foreach (var ui in go.GetComponents<Runtime.UI.UIBehaviour>())
        {
            if (ui.HideFlags.HasFlag(HideFlags.Hide) || !ui.IsGraphic) continue;
            Material? mat = ui.GetMaterial();
            if (mat == null) continue;
            bool seen = false;
            for (int j = 0; j < dest.Count; j++)
            {
                if (ReferenceEquals(dest[j], mat)) { seen = true; break; }
                if (mat.AssetID != Guid.Empty && dest[j].AssetID == mat.AssetID) { seen = true; break; }
            }
            if (!seen) dest.Add(mat);
        }
    }

    private static bool IsSharedUiMaterial(Material mat)
        => mat.AssetID == Guid.Empty
        && (ReferenceEquals(mat, GameCanvas.SharedUIMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedUIWorldMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedTextMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedTextWorldMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedUIAdditiveMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedUIGrayscaleMaterial)
            || ReferenceEquals(mat, GameCanvas.SharedUIPmaMaterial));

    // ================================================================
    //  Add Component
    // ================================================================

    private static void DrawAddComponentButton(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        using (paper.Row("gi_add_comp_row").Height(28).ChildLeft(20).ChildRight(20).Enter())
        {
            var trigger = paper.Box("gi_add_comp")
                .Height(28).Rounded(4)
                .BackgroundColor(EditorTheme.Ink100)
                .Hovered.BackgroundColor(EditorTheme.Ink200).End()
                .OnClick(go, (g, _) => ToggleAddComponentPopup(g));

            using (trigger.Enter())
            {
                var trigHandle = paper.CurrentParent;

                paper.Box("gi_add_comp_lbl")
                    .Width(UnitValue.Stretch()).Height(28).IsNotInteractable()
                    .Text($"{EditorIcons.Plus}  {Loc.Get("inspector.add_component")}", font)
                    .TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

                if (_addComponentOpen && _addComponentTarget == go)
                {
                    if (paper.IsKeyPressed(PaperKey.Escape))
                        CloseAddComponentPopup();
                    else
                    {
                        RenderAddComponentBackdrop(paper);
                        RenderAddComponentPopover(paper, trigHandle);
                    }
                }
            }
        }
    }

    // ================================================================
    //  Prefab Header
    // ================================================================

    private static bool s_overridesDropdownOpen;
    private static Guid s_overridesDropdownTargetId;

    private static void DrawPrefabHeader(Paper paper, XEngine.Scribe.FontFile font, GameObject go)
    {
        var root = PrefabUtility.GetPrefabInstanceRoot(go);
        bool isRoot = PrefabUtility.IsInstanceRoot(go);
        bool isNested = PrefabUtility.IsNestedPrefabRoot(go);

        var entry = EditorAssetBackend.Instance?.GetEntry(go.PrefabAssetId);
        bool isMissing = entry == null;
        PrefabAssetType assetType = PrefabUtility.GetPrefabAssetType(go);
        bool isVariant = assetType == PrefabAssetType.Variant;
        bool isModel = assetType == PrefabAssetType.Model;
        string prefabName = isMissing ? Loc.Get("inspector.missing") : System.IO.Path.GetFileNameWithoutExtension(entry!.Path);

        string label = isMissing ? Loc.Get("inspector.missing_prefab")
            : isVariant ? $"Variant: {prefabName}"
            : isNested ? Loc.Get("inspector.nested_prefab", new { name = prefabName })
            : Loc.Get("inspector.prefab", new { name = prefabName });

        var hostRoot = root ?? go;
        var addedGos = PrefabUtility.GetAddedGameObjects(hostRoot);
        var removedGos = PrefabUtility.GetRemovedGameObjects(hostRoot);
        var addedComps = PrefabUtility.GetAddedComponents(hostRoot);
        var removedComps = PrefabUtility.GetRemovedComponents(hostRoot);
        var propOverrides = hostRoot.PrefabOverrides;
        int totalOverrides = addedGos.Count + removedGos.Count + addedComps.Count + removedComps.Count + propOverrides.Count;
        bool hasOverrides = totalOverrides > 0;

        if (s_overridesDropdownTargetId != hostRoot.Identifier || !hasOverrides)
        {
            s_overridesDropdownOpen = false;
            s_overridesDropdownTargetId = hostRoot.Identifier;
        }

        var barColor = isMissing ? Color.FromArgb(40, EditorTheme.Red300) : Color.FromArgb(38, EditorHierarchyStyle.PrefabText);
        var borderColor = isMissing ? EditorTheme.Red300 : Color.FromArgb(140, EditorHierarchyStyle.PrefabText);
        var textColor = isMissing ? EditorTheme.Red300 : (EditorTheme.IsLight ? EditorTheme.Blue300 : EditorHierarchyStyle.PrefabText);

        using (paper.Column("gi_prefab_section")
            .Height(UnitValue.Auto)
            .BackgroundColor(barColor)
            .BorderColor(borderColor).BorderWidth(1)
            .Rounded(4).Margin(0, 4, 0, 4)
            .Padding(4, 4, 4, 4)
            .Enter())
        {
            using (paper.Row("gi_prefab_bar")
                .Height(24).RowBetween(4)
                .Enter())
            {
                paper.Box("gi_prefab_icon")
                    .Width(UnitValue.Stretch()).Height(24).Clip()
                    .Text($"{EditorIcons.Cubes}  {label}", font)
                    .TextColor(textColor)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

                if (!isMissing)
                {
                    if (!isModel)
                        Origami.Button(paper, "gi_prefab_open", "Open", () => PrefabEditingMode.Enter(go.PrefabAssetId)).Width(46).Show();

                    Origami.Button(paper, "gi_prefab_select", Loc.Get("inspector.select"), () => Selection.Ping(go.PrefabAssetId)).Width(50).Show();

                    string ovLabel = hasOverrides ? $"Overrides ({totalOverrides})" : "Overrides";
                    var ovBtn = Origami.Button(paper, "gi_prefab_overrides_btn", ovLabel, () =>
                    {
                        s_overridesDropdownTargetId = hostRoot.Identifier;
                        s_overridesDropdownOpen = !s_overridesDropdownOpen;
                    }).Width(hasOverrides ? 92 : 72);
                    if (!hasOverrides) ovBtn.Disabled();
                    ovBtn.Show();
                }
            }

            if (hasOverrides && s_overridesDropdownOpen)
            {
                paper.Box("gi_prefab_ov_sep").Height(1)
                    .BackgroundColor(borderColor).Margin(0, 2, 0, 2);

                DrawOverridesDropdownContent(paper, font, hostRoot, addedGos, removedGos, addedComps, removedComps, propOverrides);
            }
        }
    }

    private static void DrawOverridesDropdownContent(
        Paper paper,
        XEngine.Scribe.FontFile font,
        GameObject root,
        List<AddedGameObjectInfo> addedGos,
        List<RemovedGameObjectInfo> removedGos,
        List<AddedComponentInfo> addedComps,
        List<RemovedComponentInfo> removedComps,
        List<PropertyOverride> propOverrides)
    {
        float fs = EditorTheme.FontSize;
        var db = EditorAssetBackend.Instance;
        var chain = PrefabUtility.GetPrefabVariantChain(root.PrefabAssetId);

        using (paper.Column("gi_prefab_ov_list")
            .Height(UnitValue.Auto)
            .Margin(4, 4, 2, 2)
            .RowBetween(2)
            .Enter())
        {
            // 1. Added GameObjects
            for (int i = 0; i < addedGos.Count; i++)
            {
                var addedGo = addedGos[i].AddedGameObject;
                DrawOverrideRow(paper, font, UiId.Cat("gi_ov_addgo_", i),
                    $"+ GameObject: {addedGo.Name}", EditorHierarchyStyle.PrefabText, fs,
                    onRevert: () => PrefabUtility.RevertAddedGameObject(root, addedGo),
                    onApply: () => PrefabUtility.ApplyAddedGameObject(root, addedGo));
            }

            // 2. Removed GameObjects
            for (int i = 0; i < removedGos.Count; i++)
            {
                var rem = removedGos[i];
                DrawOverrideRow(paper, font, UiId.Cat("gi_ov_remgo_", i),
                    $"- GameObject: {rem.Name}", EditorTheme.Red400, fs,
                    onRevert: () => PrefabUtility.RevertRemovedGameObject(root, rem.SourceObjectId),
                    onApply: () => PrefabUtility.ApplyRemovedGameObject(root, rem.SourceObjectId));
            }

            // 3. Added Components
            for (int i = 0; i < addedComps.Count; i++)
            {
                var info = addedComps[i];
                DrawOverrideRow(paper, font, UiId.Cat("gi_ov_addc_", i),
                    $"+ {info.TargetGameObject.Name} / {GetComponentTitle(info.Component.GetType())}",
                    EditorHierarchyStyle.PrefabText, fs,
                    onRevert: () => PrefabUtility.RevertAddedComponent(root, info.Component),
                    onApply: () => PrefabUtility.ApplyAddedComponent(root, info.Component));
            }

            // 4. Removed Components
            for (int i = 0; i < removedComps.Count; i++)
            {
                var info = removedComps[i];
                string compName = info.SourceComponent != null
                    ? GetComponentTitle(info.SourceComponent.GetType())
                    : info.Override.SourceComponentId.ToString("N")[..8];
                DrawOverrideRow(paper, font, UiId.Cat("gi_ov_remc_", i),
                    $"- {info.TargetGameObject.Name} / {compName}", EditorTheme.Red400, fs,
                    onRevert: () => PrefabUtility.RevertRemovedComponent(root, info.Override),
                    onApply: () => PrefabUtility.ApplyRemovedComponent(root, info.Override));
            }

            // 5. Modified Properties
            for (int i = 0; i < propOverrides.Count; i++)
            {
                var ov = propOverrides[i];
                string display = FormatOverrideDisplayPath(root, ov.Path);
                DrawOverrideRow(paper, font, UiId.Cat("gi_ov_prop_", i),
                    display, EditorTheme.AccentText, fs,
                    onRevert: () => PrefabUtility.RevertSingleOverride(root, ov.Path),
                    onApply: () => PrefabUtility.ApplyPropertyOverride(root, ov));
            }

            // Footer: Revert All + target-aware Apply All (for Variants: apply to Variant or Base)
            paper.Box("gi_ov_footer_sep").Height(1).BackgroundColor(EditorTheme.Ink200).Margin(0, 2, 0, 2);
            using (paper.Row("gi_ov_footer").Height(24).RowBetween(4).Enter())
            {
                Origami.Button(paper, "gi_ov_revert_all", "Revert All", () =>
                {
                    PrefabUtility.RevertOverrides(root);
                    s_overridesDropdownOpen = false;
                }).Width(78).Show();

                paper.Box("gi_ov_footer_spacer").Width(UnitValue.Stretch());

                for (int c = 0; c < chain.Count; c++)
                {
                    Guid targetGuid = chain[c];
                    var targetEntry = db?.GetEntry(targetGuid);
                    string targetName = targetEntry != null
                        ? System.IO.Path.GetFileNameWithoutExtension(targetEntry.Path)
                        : targetGuid.ToString("N")[..6];
                    bool readOnly = AssetDatabase.Get(targetGuid) is PrefabAsset { IsReadOnly: true };
                    string btnLabel = chain.Count == 1
                        ? "Apply All"
                        : (readOnly ? $"{targetName} (Model)" : $"Apply -> {targetName}");

                    var applyBtn = Origami.Button(paper, UiId.Cat("gi_ov_apply_tgt_", c), btnLabel, () =>
                    {
                        PrefabUtility.ApplyPrefabInstance(root, targetGuid);
                        s_overridesDropdownOpen = false;
                    }).Width(chain.Count == 1 ? 78 : 118);
                    if (readOnly) applyBtn.Disabled();
                    applyBtn.Show();
                }
            }
        }
    }

    private static void DrawOverrideRow(
        Paper paper,
        XEngine.Scribe.FontFile font,
        string rowId,
        string displayText,
        Color textColor,
        float fs,
        Action onRevert,
        Action onApply)
    {
        using (paper.Row(rowId)
            .Height(EditorTheme.RowHeight)
            .BackgroundColor(EditorTheme.Neutral300)
            .Rounded(3)
            .ChildLeft(6).RowBetween(4)
            .Enter())
        {
            paper.Box(UiId.Underscore(rowId, "lbl"))
                .Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).Clip()
                .Text(displayText, font).TextColor(textColor)
                .FontSize(fs - 2).Alignment(TextAlignment.MiddleLeft);

            paper.Box(UiId.Underscore(rowId, "rev"))
                .Width(48).Height(EditorTheme.RowHeight).Rounded(3)
                .Hovered.BackgroundColor(EditorTheme.Ink200).End()
                .Text(Loc.Get("inspector.revert"), font).TextColor(EditorTheme.Ink400)
                .FontSize(fs - 2).Alignment(TextAlignment.MiddleCenter)
                .OnClick(onRevert, (cb, _) => cb());

            paper.Box(UiId.Underscore(rowId, "app"))
                .Width(44).Height(EditorTheme.RowHeight).Rounded(3)
                .Hovered.BackgroundColor(EditorTheme.Ink200).End()
                .Text(Loc.Get("inspector.apply"), font).TextColor(EditorTheme.Ink400)
                .FontSize(fs - 2).Alignment(TextAlignment.MiddleCenter)
                .OnClick(onApply, (cb, _) => cb());
        }
    }

    private static string FormatOverrideDisplayPath(GameObject root, string rawPath)
    {
        if (string.IsNullOrEmpty(rawPath)) return rawPath;
        string[] parts = rawPath.Split('.');
        GameObject current = root;
        int i = 0;
        while (i < parts.Length && parts[i].Length == 33 && parts[i][0] == 'i'
               && Guid.TryParseExact(parts[i].AsSpan(1), "N", out Guid goId))
        {
            GameObject? next = current.FindChildByIdentifier(goId, deep: true);
            if (next != null) current = next;
            i++;
        }
        if (i >= parts.Length) return rawPath;

        string goLabel = ReferenceEquals(current, root) ? root.Name : $"{root.Name}/{current.Name}";
        if (parts[i] == "$")
            return $"{goLabel}.{string.Join('.', parts, i + 1, parts.Length - i - 1)}";

        if (parts[i].Length == 32 && Guid.TryParseExact(parts[i].AsSpan(), "N", out Guid compId))
        {
            MonoBehaviour? comp = current.GetComponentByIdentifier(compId);
            string compLabel = comp != null ? GetComponentTitle(comp.GetType()) : parts[i][..8];
            return $"{goLabel} / {compLabel}.{string.Join('.', parts, i + 1, parts.Length - i - 1)}";
        }
        return rawPath;
    }

    // ================================================================
    //  Helpers
    // ================================================================

    private static string GetComponentIcon(MonoBehaviour comp) => EditorRegistries.GetComponentIcon(comp);

    // ================================================================
    //  Anchor editing that preserves screen position
    // ================================================================

    /// <summary>
    /// Change a RectTransform's anchors while keeping its on-screen rect fixed: the anchor reference
    /// shifts and <see cref="RectTransform.AnchoredPosition"/> / <see cref="RectTransform.SizeDelta"/>
    /// are back-solved against the parent rect so the element does not move (Unity-style).
    /// </summary>
    private static void SetAnchorsPreservingRect(RectTransform rt, Float2 newMin, Float2 newMax)
    {
        Rect world = rt.ComputedRect;
        Rect parent = GetParentRect(rt);

        rt.AnchorMin = newMin;
        rt.AnchorMax = newMax;

        // Without a laid-out rect (parent or self) there is nothing to preserve; just apply anchors.
        if (parent.Size.X <= 0 || parent.Size.Y <= 0 || world.Size.X <= 0 || world.Size.Y <= 0)
            return;

        SolveAxis(parent.Min.X + newMin.X * parent.Size.X, parent.Min.X + newMax.X * parent.Size.X,
            world.Min.X, world.Max.X, rt.Pivot.X, out float sizeX, out float posX);
        SolveAxis(parent.Min.Y + newMin.Y * parent.Size.Y, parent.Min.Y + newMax.Y * parent.Size.Y,
            world.Min.Y, world.Max.Y, rt.Pivot.Y, out float sizeY, out float posY);

        rt.SizeDelta = new Float2(sizeX, sizeY);
        rt.AnchoredPosition = new Float2(posX, posY);
    }

    // Inverse of RectTransform.ComputeRect for one axis (single formula covering both fixed and
    // stretch anchors, matching ComputeRect: size = anchorSpan + SizeDelta, min = anchorMin +
    // AnchoredPosition - Pivot*SizeDelta). Given the target span [rMin,rMax] and the anchor pixel
    // positions, solve the SizeDelta/AnchoredPosition that reproduce it.
    private static void SolveAxis(float aMinPx, float aMaxPx,
        float rMin, float rMax, float pivot, out float size, out float pos)
    {
        size = (rMax - rMin) - (aMaxPx - aMinPx);
        pos = rMin - aMinPx + pivot * size;
    }

    // The rect this element is laid out inside: the parent RectTransform's computed rect, or the
    // canvas root rect when the element is a direct child of the canvas.
    private static Rect GetParentRect(RectTransform rt)
    {
        var canvas = rt.GameObject.GetComponentInParent<GameCanvas>(includeSelf: true);
        var parentGo = rt.GameObject.Parent;
        var parentRt = parentGo?.RectTransform;
        if (parentRt != null && parentGo != canvas?.GameObject &&
            parentRt.ComputedRect.Size.X > 0 && parentRt.ComputedRect.Size.Y > 0)
            return parentRt.ComputedRect;
        return canvas?.RootRect ?? default;
    }

    // ================================================================
    //  Add Component Popup
    // ================================================================

    private struct ComponentEntry
    {
        public string Path;     // Full path e.g. "Physics/Colliders/Box Collider"
        public string Category; // e.g. "Physics/Colliders"
        public string Name;     // e.g. "Box Collider"
        public string Icon;
        public Type Type;
    }

    private static bool _addComponentOpen;
    private static GameObject? _addComponentTarget;
    private static string _addComponentSearch = "";
    private static List<string> _addComponentNavStack = [];
    private static List<ComponentEntry>? _cachedComponents;
    private static readonly List<ComponentEntry> _addComponentFiltered = new();
    private static readonly List<ComponentEntry> _addComponentLeaves = new();
    private static readonly HashSet<string> _addComponentSubfolderSet = new(StringComparer.Ordinal);
    private static readonly List<string> _addComponentSubfolders = new();

    // Matches Origami's DropdownBuilder default popover cap (Widgets/Dropdown.cs), so the Add
    // Component popover scrolls the same way any other dropdown in the editor does.
    private const float PopoverMaxListHeight = 320f;

    /// <summary>
    /// Drop the cached component list (which holds every MonoBehaviour <see cref="Type"/>,
    /// including user ones) whenever script assemblies change. In particular, a built-in package
    /// can be compiled after the first editor registry scan, so retaining the prior list would
    /// leave newly supplied controls out of Add Component until the next reload.
    /// </summary>
    [Runtime.OnAssemblyUnload]
    public static void ClearAddComponentCache()
    {
        _cachedComponents = null;
        _addComponentTarget = null;
        _addComponentNavStack = [];
        _addComponentFiltered.Clear();
        _addComponentLeaves.Clear();
        _addComponentSubfolderSet.Clear();
        _addComponentSubfolders.Clear();
        // Hot-reload: the per-frame draw scratch list is only cleared at the start of the next
        // Draw call, but the reload GC loop runs before that - drop the last frame's live user
        // MonoBehaviours so they cannot pin the collectible ALC.
        s_drawComponents.Clear();
        PropertyGridRenderer.ClearTransientCaches();
    }

    [Runtime.OnAssemblyLoad]
    private static void ClearAddComponentCacheAfterAssemblyLoad() => _cachedComponents = null;

    private static void ToggleAddComponentPopup(GameObject target)
    {
        if (_addComponentOpen && _addComponentTarget == target)
        {
            CloseAddComponentPopup();
            return;
        }

        _addComponentTarget = target;
        _addComponentSearch = "";
        _addComponentNavStack = [];
        _cachedComponents ??= GatherComponents();
        _addComponentOpen = true;
    }

    private static void CloseAddComponentPopup()
    {
        _addComponentOpen = false;
        _addComponentTarget = null;
    }

    // Fullscreen, invisible click-catcher so clicking anywhere outside the popover closes it -
    // the same click-outside behaviour Origami's dropdowns use (see DropdownInternal.RenderBackdrop).
    private static void RenderAddComponentBackdrop(Paper paper)
    {
        paper.Box("gi_acp_backdrop")
            .PositionType(PositionType.SelfDirected)
            .Position(-9999, -9999)
            .Size(99999, 99999)
            .Layer(Layer.Overlay)
            .StopEventPropagation()
            .OnClick(0, (_, _) => CloseAddComponentPopup());
    }

    // Popover anchored directly below the Add Component button, styled like Origami's dropdown
    // popovers - same background, border, shadow, rounding and row hover, sourced from EditorTheme.
    private static void RenderAddComponentPopover(Paper paper, ElementHandle trigHandle)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        float triggerWidth = trigHandle.Data.LayoutRect.Size.X > 0 ? (float)trigHandle.Data.LayoutRect.Size.X : 280f;
        float triggerHeight = trigHandle.Data.LayoutRect.Size.Y > 0 ? (float)trigHandle.Data.LayoutRect.Size.Y : 28f;

        const float padX = 5f, padY = 5f, searchH = 28f, searchGap = 4f;

        using (paper.Column("gi_acp_pop")
            .PositionType(PositionType.SelfDirected)
            .Position(0, triggerHeight + 4f)
            .Width(triggerWidth)
            .Height(UnitValue.Auto)
            .BackgroundColor(EditorTheme.Popover)
            .BorderColor(EditorTheme.BorderStrong).BorderWidth(1)
            .DropShadow(0, 14, 40, -6, EditorTheme.Shadow)
            .Rounded(EditorTheme.Roundness)
            .Padding(padX, padX, padY, padY)
            .ColBetween(searchGap)
            .HookToParent()
            .Layer(Layer.Topmost)
            .ClampToScreen()
            .StopEventPropagation()
            .Enter())
        {
            using (paper.Row("gi_acp_search_row").Height(searchH).Enter())
            {
                Origami.SearchField(paper, "gi_acp_search", _addComponentSearch, v => _addComponentSearch = v, Loc.Get("popup.search_components")).Show();
            }

            var components = _cachedComponents ?? [];

            Origami.ScrollView(paper, "gi_acp_scroll", triggerWidth - padX * 2, PopoverMaxListHeight)
                .Padding(0)
                .Body(() =>
            {
                if (!string.IsNullOrEmpty(_addComponentSearch))
                    DrawAddComponentSearchResults(paper, font, components);
                else
                    DrawAddComponentBrowseLevel(paper, font, components);
            });
        }
    }

    // Flat, globally-filtered list shown while the search box has text (ignores current folder).
    private static void DrawAddComponentSearchResults(Paper paper, XEngine.Scribe.FontFile font, List<ComponentEntry> components)
    {
        _addComponentFiltered.Clear();
        for (int i = 0; i < components.Count; i++)
        {
            var c = components[i];
            if (c.Name.Contains(_addComponentSearch, StringComparison.OrdinalIgnoreCase) ||
                c.Path.Contains(_addComponentSearch, StringComparison.OrdinalIgnoreCase))
            {
                _addComponentFiltered.Add(c);
            }
        }

        if (_addComponentFiltered.Count == 0)
        {
            paper.Box("acp_empty").Height(40)
                .Text(Loc.Get("popup.no_components"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            return;
        }

        for (int i = 0; i < _addComponentFiltered.Count; i++)
            DrawComponentItem(paper, font, UiId.Cat("acp_item_", i), _addComponentFiltered[i]);
    }

    // Unity-style click-to-navigate browser: the current folder's subfolders and components,
    // with a "Back" row when nested. Clicking a folder drills in; clicking Back steps back out.
    private static void DrawAddComponentBrowseLevel(Paper paper, XEngine.Scribe.FontFile font, List<ComponentEntry> components)
    {
        string prefix = string.Join("/", _addComponentNavStack);
        var (leaves, subfolders) = SplitComponentLevel(components, prefix);

        if (_addComponentNavStack.Count > 0)
        {
            string currentName = _addComponentNavStack[^1];
            using (paper.Row("acp_back")
                .Height(EditorTheme.RowHeight)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Rounded(EditorTheme.Roundness).ChildLeft(9).ChildRight(9).RowBetween(9)
                .OnClick(0, (_, _) => _addComponentNavStack.RemoveAt(_addComponentNavStack.Count - 1))
                .Enter())
            {
                paper.Box("acp_back_ico").Width(16).Height(EditorTheme.RowHeight)
                    .Text(EditorIcons.ChevronLeft, font).TextColor(EditorTheme.Ink400)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter);
                paper.Box("acp_back_name").Height(EditorTheme.RowHeight)
                    .Text(currentName, font).TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
            }

            paper.Box("acp_back_sep").Height(1).Margin(8, 3, 8, 3).BackgroundColor(EditorTheme.BorderSoft);
        }

        foreach (var folder in subfolders)
        {
            var captured = folder;
            using (paper.Row(UiId.Cat("acp_folder_", folder))
                .Height(EditorTheme.RowHeight)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .Rounded(EditorTheme.Roundness).ChildLeft(9).ChildRight(9).RowBetween(9)
                .OnClick(0, (_, _) => _addComponentNavStack.Add(captured))
                .Enter())
            {
                paper.Box(UiId.Underscore(UiId.Cat("acp_folder_", folder), "ico")).Width(16).Height(EditorTheme.RowHeight)
                    .Text(EditorIcons.Folder, font).TextColor(EditorTheme.Ink400)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter);

                paper.Box(UiId.Underscore(UiId.Cat("acp_folder_", folder), "name"))
                    .Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight)
                    .Text(folder, font).TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

                paper.Box(UiId.Underscore(UiId.Cat("acp_folder_", folder), "arw")).Width(16).Height(EditorTheme.RowHeight)
                    .Text(EditorIcons.ChevronRight, font).TextColor(EditorTheme.Ink300)
                    .FontSize(11f).Alignment(TextAlignment.MiddleCenter);
            }
        }

        if (subfolders.Count > 0 && leaves.Count > 0)
            paper.Box("acp_level_sep").Height(1).Margin(8, 3, 8, 3).BackgroundColor(EditorTheme.BorderSoft);

        foreach (var comp in leaves)
            DrawComponentItem(paper, font, UiId.Cat("acp_item_", comp.Type.Name), comp);

        if (subfolders.Count == 0 && leaves.Count == 0)
        {
            paper.Box("acp_empty").Height(40)
                .Text(Loc.Get("popup.no_components"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
        }
    }

    // Splits components into this level's direct items (Category == prefix) and its immediate
    // subfolder names (the next path segment past prefix), so browsing can drill in one segment
    // at a time regardless of how deep the full category path goes.
    private static (List<ComponentEntry> Leaves, List<string> Subfolders) SplitComponentLevel(List<ComponentEntry> components, string prefix)
    {
        _addComponentLeaves.Clear();
        _addComponentSubfolderSet.Clear();
        _addComponentSubfolders.Clear();

        for (int i = 0; i < components.Count; i++)
        {
            var c = components[i];
            if (c.Category == prefix)
            {
                _addComponentLeaves.Add(c);
                continue;
            }

            if (prefix.Length > 0 && !c.Category.StartsWith(prefix + "/", StringComparison.Ordinal))
                continue;

            string rel = prefix.Length > 0 ? c.Category[(prefix.Length + 1)..] : c.Category;
            int slash = rel.IndexOf('/');
            string folder = slash < 0 ? rel : rel[..slash];
            if (_addComponentSubfolderSet.Add(folder))
                _addComponentSubfolders.Add(folder);
        }

        _addComponentSubfolders.Sort(StringComparer.OrdinalIgnoreCase);
        _addComponentLeaves.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return (_addComponentLeaves, _addComponentSubfolders);
    }

    private static void DrawComponentItem(Paper paper, XEngine.Scribe.FontFile font, string id, ComponentEntry comp)
    {
        using (paper.Row(id)
            .Height(EditorTheme.RowHeight)
            .Hovered.BackgroundColor(EditorTheme.Hover).End()
            .Rounded(EditorTheme.Roundness).ChildLeft(9).ChildRight(9).RowBetween(9)
            .OnClick(comp.Type, (type, _) =>
            {
                if (_addComponentTarget != null)
                {
                    AddComponentWithUndo(_addComponentTarget, type);
                    CloseAddComponentPopup();
                }
            })
            .Enter())
        {
            paper.Box(UiId.Underscore(id, "ico"))
                .Width(16).Height(EditorTheme.RowHeight)
                .Text(comp.Icon, font).TextColor(EditorTheme.Ink400)
                .FontSize(11f).Alignment(TextAlignment.MiddleCenter);

            paper.Box(UiId.Underscore(id, "name"))
                .Height(EditorTheme.RowHeight)
                .Text(comp.Name, font).TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
        }
    }

    /// <summary>
    /// Adds a component of <paramref name="type"/> to <paramref name="go"/> and registers a matching
    /// undo/redo step. Shared by the popup and the drag-a-script-onto-the-inspector path.
    /// </summary>
    public static MonoBehaviour? AddComponentWithUndo(GameObject go, Type type)
    {
        var addedComp = go.AddComponent(type);
        if (addedComp != null)
        {
            if (addedComp is Camera addedCamera)
                StandardAdditionalCameraData.GetOrAdd(addedCamera);
            else if (addedComp is Light addedLight)
                StandardAdditionalLightData.GetOrAdd(addedLight);

            // Preset Manager: newly added components pick up their type's default preset, if set.
            Presets.PresetUtility.ApplyDefaultTo(addedComp);

            var compId = addedComp.Identifier;
            var goId = go.Identifier;
            var serialized = Echo.Serializer.Serialize(addedComp.GetType(), addedComp);
            var compType = addedComp.GetType();
            Undo.RegisterAction("Add Component",
                undo: () => { var g = Undo.FindGO(goId); if (g == null) return; var c = g.GetComponentByIdentifier(compId); if (c != null) g.RemoveComponent(c); },
                redo: () => { var g = Undo.FindGO(goId); if (g == null) return; var c = Echo.Serializer.Deserialize(serialized, compType) as MonoBehaviour; if (c != null) { c.Identifier = compId; g.AddComponent(c); } });
        }
        return addedComp;
    }

    /// <summary>
    /// Adds an already-constructed component instance (e.g. a deserialized paste) to
    /// <paramref name="go"/> and registers a matching undo/redo step.
    /// </summary>
    public static MonoBehaviour? AddComponentInstanceWithUndo(GameObject go, MonoBehaviour instance)
    {
        go.AddComponent(instance);

        if (instance is Camera addedCamera)
            StandardAdditionalCameraData.GetOrAdd(addedCamera);
        else if (instance is Light addedLight)
            StandardAdditionalLightData.GetOrAdd(addedLight);

        var compId = instance.Identifier;
        var goId = go.Identifier;
        var serialized = Echo.Serializer.Serialize(instance.GetType(), instance);
        var compType = instance.GetType();
        Undo.RegisterAction("Add Component",
            undo: () => { var g = Undo.FindGO(goId); if (g == null) return; var c = g.GetComponentByIdentifier(compId); if (c != null) g.RemoveComponent(c); },
            redo: () => { var g = Undo.FindGO(goId); if (g == null) return; var c = Echo.Serializer.Deserialize(serialized, compType) as MonoBehaviour; if (c != null) { c.Identifier = compId; g.AddComponent(c); } });
        return instance;
    }

    /// <summary>
    /// Exposes the sorted [AddComponentMenu] catalog so the top-level Component menu shares the
    /// exact same discovery, icons, and legacy-UI visibility filtering as the Inspector popup.
    /// </summary>
    internal static IReadOnlyList<(string Path, string Icon, Type Type)> GetAvailableComponentMenuEntries()
    {
        _cachedComponents ??= GatherComponents();
        var list = new List<(string Path, string Icon, Type Type)>(_cachedComponents.Count);
        for (int i = 0; i < _cachedComponents.Count; i++)
        {
            var c = _cachedComponents[i];
            list.Add((c.Path, c.Icon, c.Type));
        }
        return list;
    }

    private static List<ComponentEntry> GatherComponents()
    {
        var result = new List<ComponentEntry>();

        foreach (var type in EditorUtils.GetAllTypes())
        {
            if (!typeof(MonoBehaviour).IsAssignableFrom(type) || type.IsAbstract) continue;
            if (type == typeof(MonoBehaviour)) continue;
            if (type.Name == "MissingMonobehaviour") continue;
            if (!IsAddComponentTypeVisible(type)) continue;

            var menuAttr = type.GetCustomAttribute<AddComponentMenuAttribute>();
            string path = menuAttr?.Path ?? type.Name;
            string icon = menuAttr?.Icon ?? "";

            int lastSlash = path.LastIndexOf('/');
            string category = lastSlash >= 0 ? path[..lastSlash] : "";
            string name = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;

            if (string.IsNullOrEmpty(icon))
            {
                icon = category switch
                {
                    var c when c.StartsWith("Rendering") => EditorIcons.Cube,
                    var c when c.StartsWith("Audio") => EditorIcons.VolumeHigh,
                    var c when c.StartsWith("Light") => EditorIcons.Sun,
                    var c when c.Contains("Collider") => EditorIcons.VectorSquare,
                    var c when c.Contains("Constraint") || c.Contains("Joint") => EditorIcons.Link,
                    var c when c.StartsWith("Physics") => EditorIcons.Atom,
                    var c when c.StartsWith("UI") => EditorIcons.Desktop,
                    var c when c.StartsWith("Effects") => EditorIcons.Burst,
                    var c when c.StartsWith("Terrain") => EditorIcons.Mountain,
                    _ => EditorIcons.PuzzlePiece
                };
            }

            result.Add(new ComponentEntry
            {
                Path = path,
                Category = category,
                Name = name,
                Icon = icon,
                Type = type
            });
        }

        result.Sort(static (left, right) =>
        {
            int pathComparison = StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            return pathComparison != 0
                ? pathComparison
                : StringComparer.Ordinal.Compare(left.Type.FullName, right.Type.FullName);
        });
        return result;
    }

    /// <summary>
    /// Determines whether a component is offered for new authoring through the Add Component popup.
    /// Legacy UI classes remain loadable so old scenes and prefabs stay valid, but their controls
    /// never appear in authoring UI. XGUI is an Editor built-in package and owns new UI controls.
    /// </summary>
    internal static bool IsAddComponentTypeVisible(Type type)
    {
        if (type.GetCustomAttribute<System.ComponentModel.EditorBrowsableAttribute>()?.State ==
            System.ComponentModel.EditorBrowsableState.Never)
            return false;
        return !IsLegacyUiCompatibilityComponent(type);
    }

    private static bool IsLegacyUiCompatibilityComponent(Type type)
    {
        if (!ReferenceEquals(type.Assembly, typeof(GameCanvas).Assembly)) return false;

        // Runtime-owned Canvas and EventSystem contracts remain authorable because the package's
        // creation helpers compose them. These are the legacy visual, layout, and control classes
        // superseded by XGUI.
        return type.Name is "UIImage"
            or "TextComponent"
            or "UIButton"
            or "UISlider"
            or "UIScrollbar"
            or "UIScrollRect"
            or "UIInputField"
            or "UIDropdown"
            or "Selectable"
            or "RectMask"
            or "UILayoutElement"
            or "UILayoutGroup"
            or "UIHorizontalOrVerticalLayoutGroup"
            or "UIHorizontalLayoutGroup"
            or "UIVerticalLayoutGroup"
            or "UIGridLayoutGroup"
            or "UIContentSizeFitter";
    }
}
