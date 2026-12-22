using System;
using System.Collections.Generic;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Popup-owned ordered selection and moving cursor, matching the installed TreeView range rules.</summary>
internal sealed class AnimationPropertySelection
{
    internal readonly List<string> Ordered = new();
    internal readonly HashSet<string> Ids = new(StringComparer.Ordinal);
    internal string? Cursor { get; private set; }

    internal void Clear() { Ordered.Clear(); Ids.Clear(); Cursor = null; }
    internal void Union(string id) { if (Ids.Add(id)) Ordered.Add(id); Cursor = id; }

    internal void Select(AnimationPropertyTree tree, string id, bool toggle, bool range, bool forceBounds = false)
    {
        var index = tree.Index;
        int clicked = index?.GetVisibleRank(id) ?? -1;
        if (clicked < 0) return;
        if (range)
        {
            if (id == Cursor) return;
            int first = -1, last = -1;
            for (int i = 0; i < index!.Count; i++)
                if (Ids.Contains(tree.Nodes[index.GetNodeIndex(i)].Id)) { if (first < 0) first = i; last = i; }
            if (first < 0) { Replace(id); return; }
            int anchor = Cursor == null ? -1 : index.GetVisibleRank(Cursor);
            int direction = anchor < 0 ? 0 : clicked > anchor ? 1 : -1;
            bool inside = first < clicked && clicked < last, add = false;
            int from = clicked, to = clicked;
            if (Ordered.Count > 1)
            {
                if (Ids.Contains(id) || inside)
                { from = direction > 0 ? first : clicked; to = direction > 0 ? clicked : last; add = inside && !Ids.Contains(id); }
                else if (direction > 0)
                { from = clicked > last ? last + 1 : clicked; to = clicked > last ? clicked : last; add = clicked > last; }
                else if (direction < 0)
                { from = clicked < first ? clicked : first; to = clicked < first ? first - 1 : clicked; add = clicked < first; }
            }
            if (!add || forceBounds)
            {
                if (clicked > last) { from = first; to = clicked; }
                else if (clicked >= first && clicked < last)
                { from = direction > 0 ? clicked : first; to = direction > 0 ? last : clicked; }
                else { from = clicked; to = last; }
            }
            if (!add || forceBounds) { Ordered.Clear(); Ids.Clear(); }
            for (int i = from; i <= to; i++)
            { string row = tree.Nodes[index.GetNodeIndex(i)].Id; if (Ids.Add(row)) Ordered.Add(row); }
            Cursor = id;
        }
        else if (toggle)
        {
            if (Ids.Remove(id)) Ordered.Remove(id); else { Ids.Add(id); Ordered.Add(id); }
            Cursor = id;
        }
        else Replace(id);
    }

    private void Replace(string id) { Clear(); Union(id); }

    internal void Fold(AnimationPropertyTree tree, bool expand)
    {
        var visible = new List<string>();
        for (int i = 0; i < tree.Nodes.Count; i++)
        {
            var node = tree.Nodes[i];
            if (node.HasChildren && Ids.Contains(node.Id) && tree.Index!.GetVisibleRank(node.Id) >= 0) visible.Add(node.Id);
        }
        // Snapshot before changing expansion: collapsing a parent must not hide a selected candidate.
        for (int i = 0; i < visible.Count; i++)
        { tree.Expansion[visible[i]] = expand; tree.Index!.SetExpanded(visible[i], expand); }
    }
}
