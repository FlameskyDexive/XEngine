using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.OrigamiUI;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Popup-owned topology; rebuilt on catalog/search changes, never during viewport painting.</summary>
internal sealed class AnimationPropertyTree
{
    private sealed class Branch
    {
        internal readonly TreeNode? Node;
        internal readonly int Order;
        internal readonly List<Branch> Children = new();
        internal Branch(TreeNode? node, int order) { Node = node; Order = order; }
    }

    internal readonly List<TreeNode> Nodes = new();
    private readonly Dictionary<string, bool> _storedExpansion = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _searchExpansion = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _resolved = new(StringComparer.Ordinal);
    internal Dictionary<string, bool> Expansion => Searching ? _searchExpansion : _storedExpansion;
    internal HierarchyRowIndex? Index { get; private set; }
    internal bool Searching { get; private set; }
    internal int Revision { get; private set; }

    internal static string BindingId(AnimationPropertyCatalog.Entry entry)
        => "property:" + entry.Path + "\0" + entry.TypeName + "\0" + entry.Property;

    /// <summary>Resolve groups against the complete catalog, including search-hidden descendants.</summary>
    internal static void CollectSelectedBindings(IReadOnlyList<AnimationPropertyCatalog.Entry> catalog,
        HashSet<string> selection, List<AnimationPropertyCatalog.Entry> result)
    {
        result.Clear(); var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < catalog.Count; i++)
        {
            var entry = catalog[i]; string id = BindingId(entry);
            bool include = selection.Contains(id) || selection.Contains("component:" + entry.Path + "\0" + entry.TypeName);
            string path = entry.Path;
            while (!include && path.Length > 0)
            {
                include = selection.Contains("object:" + path);
                int slash = path.LastIndexOf('/'); if (slash < 0) break;
                path = path[..slash];
            }
            if (include && seen.Add(id)) result.Add(entry);
        }
    }

    // Match the installed TreeViewController single-selection navigation. Return/rename and
    // multi-selection actions belong to their owning feature, not to this topology model.
    internal int Navigate(string? selectedId, XEngine.PaperUI.PaperKey key, int pageRows)
    {
        if (Index is not { Count: > 0 } index) return -1;
        int rank = selectedId == null ? -1 : index.GetVisibleRank(selectedId);
        int next = rank;
        if (key == XEngine.PaperUI.PaperKey.Down) next = Math.Clamp(rank + 1, 0, index.Count - 1);
        else if (key == XEngine.PaperUI.PaperKey.Up) next = Math.Clamp(rank - 1, 0, index.Count - 1);
        else if (key == XEngine.PaperUI.PaperKey.Home) next = 0;
        else if (key == XEngine.PaperUI.PaperKey.End) next = index.Count - 1;
        else if (rank >= 0 && key == XEngine.PaperUI.PaperKey.PageUp) next = Math.Max(0, rank - Math.Max(1, pageRows));
        else if (rank >= 0 && key == XEngine.PaperUI.PaperKey.PageDown) next = Math.Min(index.Count - 1, rank + Math.Max(1, pageRows));
        else if (rank >= 0 && (key == XEngine.PaperUI.PaperKey.Left || key == XEngine.PaperUI.PaperKey.Right))
        {
            int slot = index.GetNodeIndex(rank); var node = Nodes[slot];
            bool expand = key == XEngine.PaperUI.PaperKey.Right;
            if (node.HasChildren && index.IsExpanded(slot) != expand)
            { Expansion[node.Id] = expand; index.SetExpanded(node.Id, expand); }
            else if (expand)
            {
                // Unity's fast-expand advances to the next expandable row, skipping leaves.
                for (int i = rank + 1; i < index.Count; i++)
                    if (Nodes[index.GetNodeIndex(i)].HasChildren) { next = i; break; }
            }
            else if (node.Depth > 0)
            { int parent = index.GetParentIndex(slot); if (parent >= 0) next = index.GetVisibleRank(parent); }
            else
            {
                for (int i = rank - 1; i >= 0; i--)
                    if (Nodes[index.GetNodeIndex(i)].HasChildren) { next = i; break; }
            }
        }
        return next;
    }

    internal void Reset()
    {
        Nodes.Clear(); Index = null; _storedExpansion.Clear(); _searchExpansion.Clear(); _resolved.Clear();
        Searching = false; Revision++;
    }

    internal void Rebuild(string rootName, IReadOnlyList<AnimationPropertyCatalog.Entry> catalog, string search,
        List<AnimationPropertyCatalog.Entry> filtered)
    {
        Nodes.Clear(); filtered.Clear(); Searching = search.Length > 0;
        var hiddenRoot = new Branch(null, 0);
        var objects = new Dictionary<string, Branch>(StringComparer.Ordinal) { [""] = hiddenRoot };
        var components = new Dictionary<string, Branch>(StringComparer.Ordinal);
        var bindings = new HashSet<string>(StringComparer.Ordinal);
        bool rootMatch = Searching && rootName.Contains(search, StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < catalog.Count; i++)
        {
            var entry = catalog[i];
            string type = ComponentLabel(entry);
            string property = PropertyGridUtils.NicifyName(entry.Property);
            if (Searching && !rootMatch && !entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !type.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !property.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            // Runtime bindings identify a target by path/type/property, not component instance.
            // Repeated components must not produce duplicate stable IDs in the visible index.
            string propertyId = BindingId(entry);
            if (!bindings.Add(propertyId)) continue;
            int entryIndex = filtered.Count; filtered.Add(entry);
            Branch owner = ObjectBranch(entry.Path, objects, hiddenRoot);
            string componentId = "component:" + entry.Path + "\0" + entry.TypeName;
            if (!components.TryGetValue(componentId, out var component))
            {
                component = new Branch(new TreeNode { Id = componentId, Label = type, HasChildren = true }, entry.IsTransformChannel ? 0 : 1);
                components.Add(componentId, component); owner.Children.Add(component);
            }
            component.Children.Add(new Branch(new TreeNode
            {
                Id = propertyId,
                Label = property, IsLeaf = true, UserData = entryIndex,
            }, 0));
        }
        Append(hiddenRoot, -1);
        _searchExpansion.Clear();
        if (Searching)
            for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].HasChildren) _searchExpansion[Nodes[i].Id] = true;
        Index = new HierarchyRowIndex(Nodes, Expansion, _resolved);
        Revision++;
    }

    private static Branch ObjectBranch(string path, Dictionary<string, Branch> objects, Branch root)
    {
        if (objects.TryGetValue(path, out var branch)) return branch;
        int slash = path.LastIndexOf('/');
        Branch parent = slash < 0 ? root : ObjectBranch(path[..slash], objects, root);
        branch = new Branch(new TreeNode { Id = "object:" + path, Label = path[(slash + 1)..], HasChildren = true }, 2);
        parent.Children.Add(branch); objects.Add(path, branch);
        return branch;
    }

    private void Append(Branch branch, int depth)
    {
        if (branch.Node != null) { branch.Node.Depth = depth; Nodes.Add(branch.Node); }
        branch.Children.Sort(static (a, b) =>
        {
            int order = a.Order.CompareTo(b.Order);
            if (order != 0) return order;
            int label = StringComparer.Ordinal.Compare(a.Node!.Label, b.Node!.Label);
            return label != 0 ? label : StringComparer.Ordinal.Compare(a.Node.Id, b.Node.Id);
        });
        for (int i = 0; i < branch.Children.Count; i++) Append(branch.Children[i], depth + 1);
    }

    internal static string ComponentLabel(AnimationPropertyCatalog.Entry entry)
    {
        if (entry.IsTransformChannel) return "Transform";
        if (entry.IsBlendShape) return "Skinned Mesh Renderer";
        int dot = entry.TypeName.LastIndexOf('.');
        return PropertyGridUtils.NicifyName(entry.TypeName[(dot + 1)..]);
    }
}
