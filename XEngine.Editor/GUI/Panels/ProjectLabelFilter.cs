using System;
using System.Collections.Generic;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Retained PopupList data; candidate work runs only when its inputs change.</summary>
internal sealed class ProjectLabelFilter
{
    internal sealed class Row
    {
        internal readonly string Text;
        internal int Frequency;
        internal bool Selected, WasSelected;
        internal readonly int Order;
        internal Row(string text, int order) { Text = text; Order = order; }
    }

    internal readonly List<Row> Rows = new();
    private readonly List<Row> _visible = new(15);
    private readonly Dictionary<string, Row> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _perAsset = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty = true;
    internal string Prefix { get; private set; } = "";
    internal string Completion { get; private set; } = "";
    internal int CompletionIndex { get; private set; } = -1;
    internal string DisplayText => Completion.Length == 0 ? Prefix : Completion;

    internal void Clear()
    {
        Rows.Clear(); _byName.Clear(); _perAsset.Clear(); _visible.Clear();
        SetPrefix("", false); _dirty = true;
    }

    // Unity capitalizes the first character in the score-bearing ListElement constructor.
    internal Row GetOrAdd(string text)
    {
        if (_byName.TryGetValue(text, out var existing)) return existing;
        if (text.Length != 0) text = char.ToUpper(text[0]) + text[1..];
        var row = new Row(text, Rows.Count);
        Rows.Add(row); _byName.Add(text, row); _dirty = true;
        return row;
    }

    internal void AddAsset(IReadOnlyList<string> labels)
    {
        _perAsset.Clear();
        for (int i = 0; i < labels.Count; i++)
            if (!string.IsNullOrWhiteSpace(labels[i]) && _perAsset.Add(labels[i])) GetOrAdd(labels[i]).Frequency++;
        _dirty = true;
    }

    internal void Sync(IReadOnlyList<string> labels)
    {
        if (labels.Count == 0) return; // Empty query retains Unity's existing visual checks.
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i]; row.Selected = false;
            for (int j = 0; j < labels.Count; j++)
                if (row.Text.Equals(labels[j], StringComparison.Ordinal)) { row.Selected = row.WasSelected = true; break; }
        }
        _dirty = true;
    }

    internal void Toggle(Row target, bool control)
    {
        if (!control)
            for (int i = 0; i < Rows.Count; i++) if (!ReferenceEquals(Rows[i], target)) Rows[i].Selected = false;
        target.Selected = !target.Selected;
        if (target.Selected) target.WasSelected = true;
        _dirty = true;
    }

    // Asset authoring differs from Project filtering: empty means no checked labels,
    // spelling is insensitive, and missing selected labels must remain available.
    internal void SyncAssetSelection(IReadOnlyList<string> labels)
    {
        for (int i = 0; i < labels.Count; i++) GetOrAdd(labels[i]);
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i]; row.Selected = false;
            for (int j = 0; j < labels.Count; j++)
                if (row.Text.Equals(labels[j], StringComparison.OrdinalIgnoreCase))
                { row.Selected = true; break; }
            row.WasSelected |= row.Selected;
        }
        _dirty = true;
    }

    internal void ResetScores()
    {
        for (int i = 0; i < Rows.Count; i++) Rows[i].WasSelected = Rows[i].Selected;
        _dirty = true;
    }

    internal IReadOnlyList<Row> Visible
    {
        get
        {
            if (!_dirty) return _visible;
            _visible.Clear();
            for (int i = 0; i < Rows.Count; i++)
            {
                var row = Rows[i];
                if (!row.Text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                int slot = 0;
                while (slot < _visible.Count && CompareScore(_visible[slot], row) <= 0) slot++;
                if (slot >= 15) continue;
                _visible.Insert(slot, row);
                if (_visible.Count > 15) _visible.RemoveAt(15);
            }
            _visible.Sort(static (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Text, b.Text));
            _dirty = false;
            return _visible;
        }
    }

    private static int CompareScore(Row a, Row b)
    {
        int priority = b.WasSelected.CompareTo(a.WasSelected);
        if (priority != 0) return priority;
        int frequency = b.Frequency.CompareTo(a.Frequency);
        return frequency != 0 ? frequency : a.Order.CompareTo(b.Order);
    }

    internal void SetPrefix(string prefix, bool autocomplete)
    {
        Prefix = prefix; _dirty = true;
        if (!autocomplete) { Completion = ""; CompletionIndex = -1; return; }
        var visible = Visible;
        int previous = -1;
        for (int i = 0; i < visible.Count; i++) if (visible[i].Text == Completion) { previous = i; break; }
        CompletionIndex = previous >= 0 ? previous : Math.Clamp(CompletionIndex, 0, Math.Max(0, visible.Count - 1));
        Completion = visible.Count == 0 ? "" : visible[CompletionIndex].Text;
    }

    internal void MoveCompletion(int direction)
    {
        var visible = Visible;
        if (visible.Count == 0) { CompletionIndex = -1; Completion = ""; return; }
        if (CompletionIndex < 0 && direction < 0) CompletionIndex = visible.Count;
        CompletionIndex = (CompletionIndex + direction + visible.Count) % visible.Count;
        Completion = visible[CompletionIndex].Text;
    }

    internal void HoverCompletion(int index)
    {
        var visible = Visible;
        if ((uint)index >= visible.Count) return;
        CompletionIndex = index; Completion = visible[index].Text;
    }

    internal void SelectInitialCompletion(string text)
    {
        SetPrefix("", false);
        var visible = Visible;
        for (int i = 0; i < visible.Count; i++)
            if (visible[i].Text.Equals(text, StringComparison.OrdinalIgnoreCase))
            { HoverCompletion(i); break; }
    }
}
