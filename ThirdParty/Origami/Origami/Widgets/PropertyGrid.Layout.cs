// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Reflection;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

// ════════════════════════════════════════════════════════════════
//  Row / List / Group / Button descriptors (runtime-decoupled)
// ════════════════════════════════════════════════════════════════

/// <summary>Per-member row presentation options resolved by the host before drawing a row.</summary>
public struct PropertyGridRowOptions
{
    public bool HideLabel;
    public float? LabelWidthOverride;
    public string? SuffixLabel;
    public bool SuffixOverlay;
    public Color? TintColor;
    public int IndentLevel;
    public bool InlineProperty;
    public float InlineLabelWidth;
    public bool HideReferenceObjectPicker;
    public PropertyGridListOptions? ListOptions;
}

/// <summary>Collection presentation options resolved from <c>[ListDrawerSettings]</c> or host hooks.</summary>
public sealed class PropertyGridListOptions
{
    public bool ShowFoldout = true;
    public bool? DefaultExpanded;
    public bool HideAddButton;
    public bool HideRemoveButton;
    public bool IsReadOnly;
    public bool DraggableItems = true;
    public bool ShowIndexLabels = true;
    public bool ShowItemCount = true;
    public Func<object, string?>? ResolveElementLabel;
    public Func<object, object?>? CustomAdd;
    public Action<object, int>? CustomRemoveAt;
}

/// <summary>Layout container kinds supported by the PropertyGrid grouping engine.</summary>
public enum PropertyGridGroupKind
{
    Box,
    Foldout,
    Title,
    Tab,
    Horizontal,
    Vertical,
}

/// <summary>Alignment for title headers inside <see cref="PropertyGridRenderer"/>.</summary>
public enum PropertyGridTitleAlignment
{
    Left,
    Centered,
    Right,
    Split,
}

/// <summary>Generic layout group descriptor consumed by <see cref="PropertyGridRenderer"/>.</summary>
public sealed class PropertyGridGroupDescriptor
{
    public PropertyGridGroupKind Kind;
    public string GroupPath = "";
    public string GroupName = "";
    public string TabName = "";
    public float Order;
    public bool ShowLabel = true;
    public bool CenterLabel;
    public bool DefaultExpanded;
    public bool HasDefinedExpanded;
    public string? Subtitle;
    public PropertyGridTitleAlignment TitleAlignment;
    public bool HorizontalLine = true;
    public bool BoldTitle = true;
    public bool Indent;
    public float Width;
    public float MarginLeft;
    public float MarginRight;
    public float LabelWidth;
    public float Gap = 6f;
    public float PaddingTop;
    public float PaddingBottom;
}

/// <summary>Resolved presentation options for a <c>[Button]</c> method.</summary>
public readonly struct PropertyGridButtonOptions
{
    public string? Label { get; init; }
    public float Height { get; init; }
    public Color? TintColor { get; init; }
}

/// <summary>Host callback that populates <see cref="PropertyGridRowOptions"/> for a member.</summary>
public delegate void PropertyGridRowOptionsResolver(MemberInfo member, object target, ref PropertyGridRowOptions options);

public static partial class PropertyGridRenderer
{
    // ── Ambient row/target state (saved/restored across nested grids) ──

    /// <summary>Resolved row options for the member currently being drawn.</summary>
    [ThreadStatic] public static PropertyGridRowOptions CurrentRowOptions;

    [ThreadStatic] internal static PropertyGridRowOptions InheritedRowOptions;
    [ThreadStatic] internal static object? CurrentTarget;
    [ThreadStatic] internal static Attribute[]? CurrentMemberAttributes;
    [ThreadStatic] internal static bool InHorizontalGroup;

    // ── Cached per-type layout tree ───────────────────────────────────

    internal enum LayoutMemberKind { Field, Property, Button }

    internal abstract class LayoutNode
    {
        public float Order;
        public int FirstSeenIndex;
        public float HorizontalWidth;
        public float HorizontalMarginLeft;
        public float HorizontalMarginRight;
    }

    internal sealed class MemberLayoutNode : LayoutNode
    {
        public LayoutMemberKind Kind;
        public FieldInfo? Field;
        public PropertyInfo? Property;
        public MethodInfo? ButtonMethod;
        public string DefaultButtonLabel = "";
        public MemberInfo Member => (MemberInfo?)Field ?? (MemberInfo?)Property ?? ButtonMethod!;
        public Attribute[] Attributes = Array.Empty<Attribute>();
    }

    internal sealed class TabPageNode
    {
        public string TabName = "";
        public float Order;
        public int FirstSeenIndex;
        public readonly List<LayoutNode> Children = new();
    }

    internal sealed class GroupLayoutNode : LayoutNode
    {
        public PropertyGridGroupDescriptor Descriptor = new();
        public bool HasExplicitOrder;
        public readonly List<LayoutNode> Children = new();
        public readonly List<TabPageNode> Tabs = new();
    }

    internal sealed class TypeLayoutPlan
    {
        public readonly List<LayoutNode> Roots = new();
        public bool HasExplicitGroupsOrOrder;
    }

    internal static TypeLayoutPlan GetOrBuildLayoutPlan(Type type, PropertyGridConfig config, bool includePrivate)
    {
        var cache = includePrivate ? config.PlanCacheAll : config.PlanCache;
        if (cache.TryGetValue(type, out TypeLayoutPlan? cached))
            return cached;

        var built = BuildLayoutPlan(
            GetSerializableFields(type, includePrivate),
            GetShownProperties(type),
            GetButtonMethods(type),
            config);
        cache.AddOrUpdate(type, built);
        return built;
    }

    internal static TypeLayoutPlan BuildMultiTargetLayoutPlan(
        IReadOnlyList<object> targets, PropertyGridConfig config, bool includePrivate)
    {
        var repType = targets[0].GetType();
        var commonFields = CommonSerializableFields(targets, includePrivate);
        return BuildLayoutPlan(commonFields, GetShownProperties(repType), GetButtonMethods(repType), config);
    }

    private static TypeLayoutPlan BuildLayoutPlan(
        FieldInfo[] fields,
        PropertyInfo[] properties,
        ButtonMethod[] buttons,
        PropertyGridConfig config)
    {
        var entries = new List<MemberLayoutNode>(fields.Length + properties.Length + buttons.Length);
        int seq = 0;

        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            var meta = GetFieldMeta(f);
            float order = config.ResolveMemberOrder?.Invoke(f) ?? 0f;
            entries.Add(new MemberLayoutNode
            {
                Kind = LayoutMemberKind.Field,
                Field = f,
                Attributes = meta.Attributes,
                Order = order,
                FirstSeenIndex = seq++,
            });
        }

        for (int i = 0; i < properties.Length; i++)
        {
            var p = properties[i];
            var attrs = GetMemberAttributes(p);
            float order = config.ResolveMemberOrder?.Invoke(p) ?? 0f;
            entries.Add(new MemberLayoutNode
            {
                Kind = LayoutMemberKind.Property,
                Property = p,
                Attributes = attrs,
                Order = order,
                FirstSeenIndex = seq++,
            });
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            var b = buttons[i];
            var attrs = GetMemberAttributes(b.Method);
            float order = config.ResolveMemberOrder?.Invoke(b.Method) ?? 0f;
            entries.Add(new MemberLayoutNode
            {
                Kind = LayoutMemberKind.Button,
                ButtonMethod = b.Method,
                DefaultButtonLabel = b.Label,
                Attributes = attrs,
                Order = order,
                FirstSeenIndex = seq++,
            });
        }

        // Stable sort by (Order, FirstSeenIndex)
        entries.Sort(static (a, b) =>
        {
            int c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : a.FirstSeenIndex.CompareTo(b.FirstSeenIndex);
        });

        var plan = new TypeLayoutPlan();
        var groupMap = new Dictionary<string, GroupLayoutNode>(StringComparer.Ordinal);

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Order != 0f) plan.HasExplicitGroupsOrOrder = true;

            PropertyGridGroupDescriptor[]? groups = config.ResolveMemberGroups?.Invoke(entry.Member);
            if (groups == null || groups.Length == 0)
            {
                plan.Roots.Add(entry);
                continue;
            }

            plan.HasExplicitGroupsOrOrder = true;

            // Sort descriptors by path depth ascending so parent groups establish their own descriptors first.
            if (groups.Length > 1)
            {
                Array.Sort(groups, static (a, b) => CountSlashes(a.GroupPath).CompareTo(CountSlashes(b.GroupPath)));
            }

            // Pick the deepest descriptor as the member's immediate container; also ensure any sibling/parent
            // descriptors register their metadata on matching path nodes.
            GroupLayoutNode? targetGroup = null;
            PropertyGridGroupDescriptor? leafDescriptor = null;

            for (int g = 0; g < groups.Length; g++)
            {
                var desc = groups[g];
                var node = EnsureGroupPath(plan.Roots, groupMap, desc, entry.Order, entry.FirstSeenIndex);
                if (targetGroup == null || CountSlashes(desc.GroupPath) >= CountSlashes(leafDescriptor!.GroupPath))
                {
                    targetGroup = node;
                    leafDescriptor = desc;
                }
            }

            if (targetGroup != null && leafDescriptor != null)
            {
                if (leafDescriptor.Kind == PropertyGridGroupKind.Horizontal)
                {
                    entry.HorizontalWidth = leafDescriptor.Width;
                    entry.HorizontalMarginLeft = leafDescriptor.MarginLeft;
                    entry.HorizontalMarginRight = leafDescriptor.MarginRight;
                }

                if (targetGroup.Descriptor.Kind == PropertyGridGroupKind.Tab)
                {
                    string tabName = string.IsNullOrEmpty(leafDescriptor.TabName) ? "Tab" : leafDescriptor.TabName;
                    var page = FindOrCreateTabPage(targetGroup, tabName, entry.Order, entry.FirstSeenIndex);
                    page.Children.Add(entry);
                }
                else
                {
                    targetGroup.Children.Add(entry);
                }
            }
            else
            {
                plan.Roots.Add(entry);
            }
        }

        SortNodeTree(plan.Roots);
        return plan;
    }

    private static int CountSlashes(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        int n = 0;
        for (int i = 0; i < path.Length; i++)
            if (path[i] == '/') n++;
        return n;
    }

    private static GroupLayoutNode EnsureGroupPath(
        List<LayoutNode> roots,
        Dictionary<string, GroupLayoutNode> groupMap,
        PropertyGridGroupDescriptor leafDesc,
        float memberOrder,
        int memberSeq)
    {
        string fullPath = string.IsNullOrWhiteSpace(leafDesc.GroupPath) ? "_DefaultGroup" : leafDesc.GroupPath;
        string[] parts = fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) parts = new[] { "_DefaultGroup" };

        List<LayoutNode> currentList = roots;
        GroupLayoutNode? currentGroup = null;
        string accumPath = "";

        for (int i = 0; i < parts.Length; i++)
        {
            string seg = parts[i];
            accumPath = i == 0 ? seg : accumPath + "/" + seg;
            bool isLeaf = i == parts.Length - 1;

            if (!groupMap.TryGetValue(accumPath, out GroupLayoutNode? existing))
            {
                var desc = isLeaf
                    ? CloneDescriptor(leafDesc, accumPath, seg)
                    : new PropertyGridGroupDescriptor
                    {
                        Kind = PropertyGridGroupKind.Vertical,
                        GroupPath = accumPath,
                        GroupName = seg,
                    };

                existing = new GroupLayoutNode
                {
                    Descriptor = desc,
                    HasExplicitOrder = isLeaf && desc.Order != 0f,
                    Order = isLeaf && desc.Order != 0f ? desc.Order : memberOrder,
                    FirstSeenIndex = memberSeq,
                };
                if (isLeaf && desc.Kind == PropertyGridGroupKind.Horizontal)
                {
                    existing.HorizontalWidth = 0f;
                }

                groupMap[accumPath] = existing;
                if (currentGroup != null && currentGroup.Descriptor.Kind == PropertyGridGroupKind.Tab)
                {
                    // If parent is a TabGroup, attach under a page named after this segment or default tab.
                    var page = FindOrCreateTabPage(currentGroup, seg, memberOrder, memberSeq);
                    page.Children.Add(existing);
                }
                else
                {
                    currentList.Add(existing);
                }
            }
            else if (isLeaf)
            {
                // Merge concrete leaf descriptor onto placeholder or existing group node
                MergeGroupDescriptor(existing, leafDesc, accumPath, seg);
            }

            currentGroup = existing;
            currentList = existing.Children;
        }

        return currentGroup!;
    }

    private static PropertyGridGroupDescriptor CloneDescriptor(PropertyGridGroupDescriptor src, string path, string name)
        => new()
        {
            Kind = src.Kind,
            GroupPath = path,
            GroupName = string.IsNullOrEmpty(src.GroupName) ? name : src.GroupName,
            TabName = src.TabName,
            Order = src.Order,
            ShowLabel = src.ShowLabel,
            CenterLabel = src.CenterLabel,
            DefaultExpanded = src.DefaultExpanded,
            HasDefinedExpanded = src.HasDefinedExpanded,
            Subtitle = src.Subtitle,
            TitleAlignment = src.TitleAlignment,
            HorizontalLine = src.HorizontalLine,
            BoldTitle = src.BoldTitle,
            Indent = src.Indent,
            Width = src.Width,
            MarginLeft = src.MarginLeft,
            MarginRight = src.MarginRight,
            LabelWidth = src.LabelWidth,
            Gap = src.Gap,
            PaddingTop = src.PaddingTop,
            PaddingBottom = src.PaddingBottom,
        };

    private static void MergeGroupDescriptor(GroupLayoutNode existing, PropertyGridGroupDescriptor incoming, string path, string seg)
    {
        var cur = existing.Descriptor;
        // Placeholder created for an intermediate path defaults to Vertical — promote it when concrete attr arrives.
        if (cur.Kind == PropertyGridGroupKind.Vertical && incoming.Kind != PropertyGridGroupKind.Vertical)
        {
            existing.Descriptor = CloneDescriptor(incoming, path, seg);
            if (incoming.Order != 0f) { existing.Order = incoming.Order; existing.HasExplicitOrder = true; }
            return;
        }

        if (incoming.Order != 0f && !existing.HasExplicitOrder)
        {
            existing.Order = incoming.Order;
            existing.HasExplicitOrder = true;
            cur.Order = incoming.Order;
        }
        if (incoming.HasDefinedExpanded && !cur.HasDefinedExpanded)
        {
            cur.DefaultExpanded = incoming.DefaultExpanded;
            cur.HasDefinedExpanded = true;
        }
        if (!string.IsNullOrEmpty(incoming.Subtitle) && string.IsNullOrEmpty(cur.Subtitle))
            cur.Subtitle = incoming.Subtitle;
        if (incoming.LabelWidth > 0f && cur.LabelWidth <= 0f)
            cur.LabelWidth = incoming.LabelWidth;
        if (incoming.Indent) cur.Indent = true;
        if (incoming.CenterLabel) cur.CenterLabel = true;
        if (!incoming.ShowLabel) cur.ShowLabel = false;
    }

    private static TabPageNode FindOrCreateTabPage(GroupLayoutNode tabGroup, string tabName, float order, int seq)
    {
        for (int i = 0; i < tabGroup.Tabs.Count; i++)
            if (string.Equals(tabGroup.Tabs[i].TabName, tabName, StringComparison.Ordinal))
                return tabGroup.Tabs[i];

        var page = new TabPageNode { TabName = tabName, Order = order, FirstSeenIndex = seq };
        tabGroup.Tabs.Add(page);
        return page;
    }

    private static void SortNodeTree(List<LayoutNode> nodes)
    {
        nodes.Sort(static (a, b) =>
        {
            int c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : a.FirstSeenIndex.CompareTo(b.FirstSeenIndex);
        });
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is GroupLayoutNode g)
            {
                SortNodeTree(g.Children);
                for (int t = 0; t < g.Tabs.Count; t++)
                    SortNodeTree(g.Tabs[t].Children);
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MemberInfo, Attribute[]> s_memberAttrCache = new();

    private static Attribute[] GetMemberAttributes(MemberInfo member)
        => s_memberAttrCache.GetValue(member, static m =>
        {
            var raw = m.GetCustomAttributes(true);
            int count = 0;
            for (int i = 0; i < raw.Length; i++)
                if (raw[i] is Attribute) count++;
            if (count == 0) return Array.Empty<Attribute>();
            var arr = new Attribute[count];
            int k = 0;
            for (int i = 0; i < raw.Length; i++)
                if (raw[i] is Attribute a) arr[k++] = a;
            return arr;
        });

    // ── Layout Rendering ──────────────────────────────────────────────

    private static void DrawLayoutNodes(
        Paper paper,
        string id,
        List<LayoutNode> nodes,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config,
        Action<object>? onChange,
        HashSet<string>? overrides,
        int depth,
        IReadOnlySet<string>? excludedFields)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node is MemberLayoutNode memberNode)
            {
                DrawMemberNode(paper, id, memberNode, targets, representative, config, onChange, overrides, depth, excludedFields);
            }
            else if (node is GroupLayoutNode groupNode)
            {
                DrawGroupNode(paper, id, groupNode, targets, representative, config, onChange, overrides, depth, excludedFields);
            }
        }
    }

    private static bool IsLayoutNodeVisible(LayoutNode node, object representative, PropertyGridConfig config, IReadOnlySet<string>? excludedFields)
    {
        if (node is MemberLayoutNode m)
        {
            if (m.Field != null && excludedFields?.Contains(m.Field.Name) == true)
                return false;
            var attrs = m.Attributes;
            for (int i = 0; i < attrs.Length; i++)
            {
                var h = config.Handlers.GetHandler(attrs[i].GetType());
                if (h != null && !h.ShouldDraw(attrs[i], m.Member, representative))
                    return false;
            }
            return true;
        }
        if (node is GroupLayoutNode g)
        {
            if (g.Descriptor.Kind == PropertyGridGroupKind.Tab)
            {
                for (int t = 0; t < g.Tabs.Count; t++)
                    for (int c = 0; c < g.Tabs[t].Children.Count; c++)
                        if (IsLayoutNodeVisible(g.Tabs[t].Children[c], representative, config, excludedFields))
                            return true;
                return false;
            }
            for (int c = 0; c < g.Children.Count; c++)
                if (IsLayoutNodeVisible(g.Children[c], representative, config, excludedFields))
                    return true;
            return false;
        }
        return true;
    }

    private static void DrawGroupNode(
        Paper paper,
        string id,
        GroupLayoutNode group,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config,
        Action<object>? onChange,
        HashSet<string>? overrides,
        int depth,
        IReadOnlySet<string>? excludedFields)
    {
        if (!IsLayoutNodeVisible(group, representative, config, excludedFields))
            return;

        var desc = group.Descriptor;
        string groupId = InternFieldId(id, "grp_" + desc.GroupPath.Replace('/', '_'));
        var theme = Origami.Current;
        var m = theme.Metrics;
        var font = theme.Font;
        float rowSpacing = m.Fields?.RowSpacing ?? m.SpacingLarge;

        switch (desc.Kind)
        {
            case PropertyGridGroupKind.Box:
            {
                float padX = InHorizontalGroup ? 0f : m.PaddingLarge;
                using (paper.Box(InternFieldId(groupId, "wrap")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Padding(padX, padX, 2f, 2f).Enter())
                using (paper.Column(groupId).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Rounded(6f).BorderColor(theme.BorderSoft).BorderWidth(1f)
                    .BackgroundColor(Color.FromArgb(14, 255, 255, 255)).Clip().Enter())
                {
                    if (desc.ShowLabel && !string.IsNullOrEmpty(desc.GroupName) && !desc.GroupName.StartsWith("_Default", StringComparison.Ordinal))
                    {
                        var semi = theme.SemiBold ?? font;
                        if (semi != null)
                        {
                            using (paper.Row(InternFieldId(groupId, "hdr")).Width(UnitValue.Stretch()).Height(24f)
                                .Padding(8f, 8f, 0, 0).BackgroundColor(theme.Glass).Enter())
                            {
                                paper.Box(InternFieldId(groupId, "htxt")).Width(UnitValue.Stretch()).Height(24f).IsNotInteractable()
                                    .Text(desc.GroupName, semi).TextColor(theme.Ink.C500)
                                    .FontSize(m.FontSize)
                                    .Alignment(desc.CenterLabel ? TextAlignment.MiddleCenter : TextAlignment.MiddleLeft);
                            }
                            paper.Box(InternFieldId(groupId, "hdiv")).Width(UnitValue.Stretch()).Height(1f)
                                .BackgroundColor(theme.BorderSoft).IsNotInteractable();
                        }
                    }

                    using (paper.Column(InternFieldId(groupId, "body")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                        .Padding(0f, 0f, 6f, 6f).ColBetween(rowSpacing).Enter())
                    {
                        DrawLayoutNodes(paper, groupId, group.Children, targets, representative, config, onChange, overrides, depth, excludedFields);
                    }
                }
                break;
            }

            case PropertyGridGroupKind.Foldout:
            {
                float padX = InHorizontalGroup ? 0f : m.PaddingLarge;
                bool defaultExp = desc.HasDefinedExpanded ? desc.DefaultExpanded : config.ExpandByDefault;
                using (paper.Box(InternFieldId(groupId, "wrap")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Padding(padX, padX, 2f, 2f).Enter())
                {
                    Origami.Foldout(paper, groupId, desc.GroupName)
                        .DefaultExpanded(defaultExp)
                        .Body(() =>
                        {
                            using (paper.Column(InternFieldId(groupId, "fbody")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                                .ColBetween(rowSpacing).Enter())
                            {
                                DrawLayoutNodes(paper, groupId, group.Children, targets, representative, config, onChange, overrides, depth, excludedFields);
                            }
                        });
                }
                break;
            }

            case PropertyGridGroupKind.Title:
            {
                using (paper.Column(groupId).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .ColBetween(rowSpacing).Enter())
                {
                    DrawSectionTitle(paper, InternFieldId(groupId, "title"), desc.GroupName, desc.Subtitle,
                        desc.TitleAlignment, desc.HorizontalLine, desc.BoldTitle, config);

                    if (desc.Indent)
                    {
                        using (paper.Column(InternFieldId(groupId, "tbody")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                            .Padding(14f, 0f, 0f, 0f).ColBetween(rowSpacing).Enter())
                        {
                            DrawLayoutNodes(paper, groupId, group.Children, targets, representative, config, onChange, overrides, depth, excludedFields);
                        }
                    }
                    else
                    {
                        DrawLayoutNodes(paper, groupId, group.Children, targets, representative, config, onChange, overrides, depth, excludedFields);
                    }
                }
                break;
            }

            case PropertyGridGroupKind.Tab:
            {
                if (group.Tabs.Count == 0) break;
                float padX = InHorizontalGroup ? 0f : m.PaddingLarge;
                using (paper.Box(InternFieldId(groupId, "wrap")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Padding(padX, padX, 2f, 2f).Enter())
                using (paper.Column(groupId).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Rounded(6f).BorderColor(theme.BorderSoft).BorderWidth(1f)
                    .BackgroundColor(Color.FromArgb(10, 255, 255, 255)).Clip().Enter())
                {
                    var hostEl = paper.CurrentParent;
                    int activeTab = paper.GetElementStorage(hostEl, "tab_idx", 0);
                    if ((uint)activeTab >= (uint)group.Tabs.Count) activeTab = 0;

                    var tabsBuilder = Origami.Tabs(paper, InternFieldId(groupId, "tabs"), activeTab,
                        idx => paper.SetElementStorage(hostEl, "tab_idx", idx))
                        .Underline()
                        .Width(UnitValue.Stretch())
                        .Height(26f);
                    for (int t = 0; t < group.Tabs.Count; t++)
                        tabsBuilder.Tab(group.Tabs[t].TabName);
                    tabsBuilder.Show();

                    var activePage = group.Tabs[activeTab];
                    using (paper.Column(InternFieldId(groupId, "tpage_" + activeTab)).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                        .Padding(0f, 0f, 6f, 6f).ColBetween(rowSpacing).Enter())
                    {
                        DrawLayoutNodes(paper, InternFieldId(groupId, "tp_" + activeTab), activePage.Children,
                            targets, representative, config, onChange, overrides, depth, excludedFields);
                    }
                }
                break;
            }

            case PropertyGridGroupKind.Horizontal:
            {
                float padX = InHorizontalGroup ? 0f : m.PaddingLarge;
                bool prevHoriz = InHorizontalGroup;
                var prevInherited = InheritedRowOptions;
                if (desc.LabelWidth > 0f)
                {
                    var nextInherited = InheritedRowOptions;
                    nextInherited.LabelWidthOverride = desc.LabelWidth;
                    InheritedRowOptions = nextInherited;
                }
                InHorizontalGroup = true;
                try
                {
                    using (paper.Row(groupId).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                        .Padding(padX, padX, 0f, 0f).RowBetween(desc.Gap).Enter())
                    {
                        for (int c = 0; c < group.Children.Count; c++)
                        {
                            var child = group.Children[c];
                            if (!IsLayoutNodeVisible(child, representative, config, excludedFields))
                                continue;

                            var slot = paper.Column(InternFieldId(groupId, "hc_" + c))
                                .Height(UnitValue.Auto)
                                .ColBetween(rowSpacing);

                            if (child.HorizontalWidth > 1f)
                                slot.Width(child.HorizontalWidth);
                            else if (child.HorizontalWidth > 0f && child.HorizontalWidth <= 1f)
                                slot.Width(UnitValue.Percentage(child.HorizontalWidth * 100f));
                            else
                                slot.Width(UnitValue.Stretch());

                            if (child.HorizontalMarginLeft > 0f || child.HorizontalMarginRight > 0f)
                                slot.Margin(child.HorizontalMarginLeft, child.HorizontalMarginRight, 0f, 0f);

                            using (slot.Enter())
                            {
                                if (child is MemberLayoutNode cm)
                                    DrawMemberNode(paper, groupId, cm, targets, representative, config, onChange, overrides, depth, excludedFields);
                                else if (child is GroupLayoutNode cg)
                                    DrawGroupNode(paper, groupId, cg, targets, representative, config, onChange, overrides, depth, excludedFields);
                            }
                        }
                    }
                }
                finally
                {
                    InHorizontalGroup = prevHoriz;
                    InheritedRowOptions = prevInherited;
                }
                break;
            }

            case PropertyGridGroupKind.Vertical:
            default:
            {
                using (paper.Column(groupId).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Padding(0f, 0f, desc.PaddingTop, desc.PaddingBottom).ColBetween(rowSpacing).Enter())
                {
                    DrawLayoutNodes(paper, groupId, group.Children, targets, representative, config, onChange, overrides, depth, excludedFields);
                }
                break;
            }
        }
    }

    /// <summary>Draws a rich section title header (used by <c>[Title]</c> and <c>[TitleGroup]</c>).</summary>
    public static void DrawSectionTitle(
        Paper paper,
        string id,
        string title,
        string? subtitle,
        PropertyGridTitleAlignment alignment,
        bool horizontalLine,
        bool bold,
        PropertyGridConfig? config = null)
    {
        if (config?.DrawTitleHeader != null)
        {
            config.DrawTitleHeader(paper, id, title, subtitle, alignment, horizontalLine, bold);
            return;
        }

        var theme = Origami.Current;
        var m = theme.Metrics;
        var font = theme.Font;
        if (font == null) return;
        var titleFont = bold ? (theme.SemiBold ?? theme.Bold ?? font) : font;
        float padX = InHorizontalGroup ? 0f : m.PaddingLarge;

        using (paper.Column(id).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .Padding(padX, padX, 6f, 2f).ColBetween(2f).Enter())
        {
            if (alignment == PropertyGridTitleAlignment.Split && !string.IsNullOrEmpty(subtitle))
            {
                using (paper.Row(InternFieldId(id, "row")).Width(UnitValue.Stretch()).Height(UnitValue.Auto).Enter())
                {
                    paper.Box(InternFieldId(id, "t")).Width(UnitValue.Stretch()).Height(m.RowHeight).IsNotInteractable()
                        .Text(title, titleFont).TextColor(theme.Ink.C500).FontSize(m.FontSize + 0.5f)
                        .Alignment(TextAlignment.MiddleLeft);
                    paper.Box(InternFieldId(id, "st")).Width(UnitValue.Auto).Height(m.RowHeight).IsNotInteractable()
                        .Text(subtitle, font).TextColor(theme.Ink.C200).FontSize(MathF.Max(10f, m.FontSize - 1f))
                        .Alignment(TextAlignment.MiddleRight);
                }
            }
            else
            {
                TextAlignment ta = alignment switch
                {
                    PropertyGridTitleAlignment.Centered => TextAlignment.MiddleCenter,
                    PropertyGridTitleAlignment.Right => TextAlignment.MiddleRight,
                    _ => TextAlignment.MiddleLeft,
                };
                paper.Box(InternFieldId(id, "t")).Width(UnitValue.Stretch()).Height(m.RowHeight).IsNotInteractable()
                    .Text(title, titleFont).TextColor(theme.Ink.C500).FontSize(m.FontSize + 0.5f)
                    .Alignment(ta);

                if (!string.IsNullOrEmpty(subtitle))
                {
                    paper.Box(InternFieldId(id, "st")).Width(UnitValue.Stretch()).Height(MathF.Max(14f, m.RowHeight - 4f))
                        .IsNotInteractable()
                        .Text(subtitle, font).TextColor(theme.Ink.C200).FontSize(MathF.Max(10f, m.FontSize - 1f))
                        .Alignment(ta);
                }
            }

            if (horizontalLine)
            {
                paper.Box(InternFieldId(id, "ln")).Width(UnitValue.Stretch()).Height(1f)
                    .Margin(0f, 0f, 2f, 2f)
                    .BackgroundColor(theme.BorderSoft).IsNotInteractable();
            }
        }
    }

    // ── Unified Member Drawing (Field / Property / Button) ────────────

    private static void DrawMemberNode(
        Paper paper,
        string id,
        MemberLayoutNode node,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config,
        Action<object>? onChange,
        HashSet<string>? overrides,
        int depth,
        IReadOnlySet<string>? excludedFields)
    {
        if (node.Kind == LayoutMemberKind.Field && excludedFields?.Contains(node.Field!.Name) == true)
            return;

        var member = node.Member;
        var attrs = node.Attributes;

        // Phase 0: Visibility gate — runs BEFORE any decorative handlers ([Header]/[Title]/[InfoBox]/[Space])
        // or ReadOnly scope pushes, preventing ghost headers or leaked ReadOnly scopes on hidden members.
        for (int i = 0; i < attrs.Length; i++)
        {
            var handler = config.Handlers.GetHandler(attrs[i].GetType());
            if (handler != null && !handler.ShouldDraw(attrs[i], member, representative))
                return;
        }

        string memberId = node.Kind switch
        {
            LayoutMemberKind.Field => InternFieldId(id, node.Field!.Name),
            LayoutMemberKind.Property => InternFieldId(InternFieldId(id, "p"), node.Property!.Name),
            _ => InternFieldId(InternFieldId(id, "btn"), node.ButtonMethod!.Name),
        };

        // Save ambient state so recursive / nested draws never clobber outer member context.
        var prevTooltip = CurrentTooltip;
        var prevMember = CurrentMember;
        var prevTargets = CurrentFieldTargets;
        var prevPrivate = CurrentFieldPrivate;
        var prevRowOpts = CurrentRowOptions;
        var prevTarget = CurrentTarget;
        var prevAttrs = CurrentMemberAttributes;

        // Resolve per-member row options starting from inherited container/type options.
        var rowOpts = InheritedRowOptions;
        config.ResolveRowOptions?.Invoke(member, representative, ref rowOpts);

        string? tooltip = config.ResolveTooltip?.Invoke(member);
        CurrentTooltip = string.IsNullOrEmpty(tooltip) ? null : tooltip;
        CurrentMember = member;
        CurrentFieldTargets = targets;
        CurrentTarget = representative;
        CurrentRowOptions = rowOpts;
        CurrentMemberAttributes = attrs;
        CurrentFieldPrivate = node.Kind == LayoutMemberKind.Field
            && _includePrivate
            && !node.Field!.IsPublic
            && !IsExplicitlyExposed(node.Field!);

        // Phase 1: Pre-draw attribute handlers (decorations, ReadOnly scopes, legacy ShowIf).
        // Track ranCount so even if a legacy OnBeforeDraw returns false, earlier handlers unwind cleanly.
        int ranCount = 0;
        bool skip = false;
        try
        {
            for (int i = 0; i < attrs.Length; i++)
            {
                var handler = config.Handlers.GetHandler(attrs[i].GetType());
                if (handler != null)
                {
                    bool keep = handler.OnBeforeDrawMember(paper, memberId, attrs[i], member, representative, depth);
                    ranCount = i + 1;
                    if (!keep)
                    {
                        skip = true;
                        break;
                    }
                }
            }

            if (!skip)
            {
                if (node.Kind == LayoutMemberKind.Field)
                    DrawFieldMember(paper, memberId, node.Field!, attrs, targets, representative, config, onChange, overrides, depth);
                else if (node.Kind == LayoutMemberKind.Property)
                    DrawPropertyMember(paper, memberId, node.Property!, attrs, targets, representative, config, onChange, depth);
                else
                    DrawButtonMember(paper, memberId, node.ButtonMethod!, node.DefaultButtonLabel, targets, representative, config);
            }
        }
        finally
        {
            // Phase 3: Unwind post-draw handlers in reverse order for all handlers whose pre-draw ran.
            for (int i = ranCount - 1; i >= 0; i--)
            {
                var handler = config.Handlers.GetHandler(attrs[i].GetType());
                handler?.OnAfterDrawMember(paper, memberId, attrs[i], member, representative, depth);
            }

            CurrentTooltip = prevTooltip;
            CurrentMember = prevMember;
            CurrentFieldTargets = prevTargets;
            CurrentFieldPrivate = prevPrivate;
            CurrentRowOptions = prevRowOpts;
            CurrentTarget = prevTarget;
            CurrentMemberAttributes = prevAttrs;
        }
    }

    private static void DrawFieldMember(
        Paper paper,
        string fieldId,
        FieldInfo field,
        Attribute[] attrs,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config,
        Action<object>? onChange,
        HashSet<string>? overrides,
        int depth)
    {
        bool multi = targets.Count > 1;
        bool isMixed = multi && IsFieldMixed(targets, field);
        Action<object?> applyAll = GetFieldApply(paper, fieldId, field, targets, config, onChange);

        string label = ResolveEffectiveMemberLabel(field, representative, config, GetFieldMeta(field).Label);
        bool handled = false;

        // Legacy full-row OnDraw attribute handlers
        for (int i = 0; i < attrs.Length; i++)
        {
            var handler = config.Handlers.GetHandler(attrs[i].GetType());
            if (handler != null)
            {
                IsMixedField = isMixed;
                bool h = handler.OnDraw(paper, fieldId, CurrentRowOptions.HideLabel ? "" : label, attrs[i], field, representative, applyAll, depth);
                IsMixedField = false;
                if (h) { handled = true; break; }
            }
        }

        if (!handled)
        {
            object? value = field.GetValue(representative);
            bool isOverridden = overrides?.Contains(field.Name) ?? false;
            DrawField(paper, fieldId, label, field.FieldType, value, config, applyAll, depth, isOverridden, isMixed);
        }
    }

    private static void DrawPropertyMember(
        Paper paper,
        string propId,
        PropertyInfo prop,
        Attribute[] attrs,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config,
        Action<object>? onChange,
        int depth)
    {
        object? propValue;
        try { propValue = prop.GetValue(representative); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ShowInInspector getter threw on {prop.Name}: {ex.Message}");
            return;
        }

        string fallbackLabel = ResolveFieldLabel(prop.Name, attrs);
        string label = ResolveEffectiveMemberLabel(prop, representative, config, fallbackLabel);
        bool isReadOnly = Origami.IsReadOnly || !IsPropertyEditable(prop);

        Action<object?> applyProp = v =>
        {
            for (int t = 0; t < targets.Count; t++)
            {
                if (targets[t] == null) continue;
                var p = targets[t].GetType() == prop.DeclaringType ? prop : ResolveProperty(targets[t].GetType(), prop.Name);
                if (p == null) continue;
                try { p.SetValue(targets[t], v, null); } catch { continue; }
                config.OnMemberValueChanged?.Invoke(p, targets[t], v);
                config.OnFieldChanged?.Invoke(targets[t]);
            }
            onChange?.Invoke(targets[0]);
        };

        using (Origami.BeginReadOnlyScope(isReadOnly))
        {
            DrawField(paper, propId, label, prop.PropertyType, propValue, config, applyProp, depth, false, false);
        }
    }

    private static void DrawButtonMember(
        Paper paper,
        string btnId,
        MethodInfo method,
        string defaultLabel,
        IReadOnlyList<object> targets,
        object representative,
        PropertyGridConfig config)
    {
        var opts = config.ResolveButtonOptions?.Invoke(method, representative);
        string label = opts?.Label ?? ResolveEffectiveMemberLabel(method, representative, config, defaultLabel);
        float padX = InHorizontalGroup ? 0f : Origami.Current.Metrics.PaddingLarge;
        float indent = CurrentRowOptions.IndentLevel > 0 ? CurrentRowOptions.IndentLevel * 14f : 0f;

        using (paper.Row(InternFieldId(btnId, "row")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .Padding(padX + indent, padX, 0f, 0f).Enter())
        {
            var btn = Origami.Button(paper, btnId, label, () =>
            {
                for (int t = 0; t < targets.Count; t++)
                {
                    if (targets[t] == null) continue;
                    try { method.Invoke(targets[t], null); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Button error: {ex.Message}"); }
                }
            }).FullWidth();

            if (opts?.Height > 0f)
                btn.Height(opts.Value.Height);
            else if (InHorizontalGroup)
                btn.Height(MathF.Max(22f, Origami.Current.Metrics.RowHeight));
            if (Origami.IsReadOnly)
                btn.Disabled();
            if (CurrentTooltip is string tt)
                btn.Tooltip(tt);

            Color? tint = opts?.TintColor ?? CurrentRowOptions.TintColor;
            if (tint is Color c)
                btn.Variant(MapColorToVariant(c));

            btn.Show();
        }
    }

    private static OrigamiVariant MapColorToVariant(Color c)
    {
        if (c.R > 180 && c.G < 110 && c.B < 110) return OrigamiVariant.Danger;
        if (c.G > 160 && c.R < 130) return OrigamiVariant.Success;
        if (c.R > 180 && c.G > 140 && c.B < 100) return OrigamiVariant.Warning;
        if (c.B > 170 && c.R < 130) return OrigamiVariant.Info;
        return OrigamiVariant.Primary;
    }

    private static string ResolveEffectiveMemberLabel(MemberInfo member, object target, PropertyGridConfig config, string fallback)
    {
        if (config.ResolveMemberLabel != null)
        {
            string? resolved = config.ResolveMemberLabel(member, target);
            if (resolved != null) return resolved;
        }
        return fallback;
    }

    private static bool TryDrawControlOverride(
        Paper paper,
        string controlId,
        Type fieldType,
        object? value,
        PropertyGridConfig config,
        Action<object?> onChange,
        int depth)
    {
        var member = CurrentMember;
        var target = CurrentTarget;
        var attrs = CurrentMemberAttributes;
        if (member == null || target == null || attrs == null || attrs.Length == 0)
            return false;

        for (int i = 0; i < attrs.Length; i++)
        {
            var handler = config.Handlers.GetHandler(attrs[i].GetType());
            if (handler != null && handler.OnDrawControl(paper, controlId, attrs[i], member, target, value, fieldType, onChange, depth))
                return true;
        }
        return false;
    }

    private static bool HasControlOverrideHandler(PropertyGridConfig config)
    {
        var attrs = CurrentMemberAttributes;
        if (attrs == null || attrs.Length == 0) return false;
        for (int i = 0; i < attrs.Length; i++)
        {
            var handler = config.Handlers.GetHandler(attrs[i].GetType());
            if (handler != null && handler.HandlesControlDraw)
                return true;
        }
        return false;
    }
}
