using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>One Scene drag's original values; cumulative multipliers never compound into prior frames.</summary>
internal sealed class SceneScaleDragSnapshot
{
    private readonly List<Entry> _entries = new();
    private readonly record struct Entry(GameObject Target, Float3 LocalScale, Float3 Position);
    private Float3 _center;
    private bool _aroundCenter;
    private long _selectionVersion;
    internal bool Active => _entries.Count != 0;
    internal bool SelectionChanged => Active && _selectionVersion != Selection.ChangeVersion;

    internal void Begin(Float3 center, bool aroundCenter)
    {
        Clear(); _center = center; _aroundCenter = aroundCenter; _selectionVersion = Selection.ChangeVersion;
        var selected = Selection.Selected;
        for (int i = 0; i < selected.Count; i++)
            if (selected[i] is GameObject target && !target.IsDisposed)
                _entries.Add(new Entry(target, target.Transform.LocalScale, target.Transform.Position));
    }

    internal void Apply(Float3 cumulative)
    {
        if (SelectionChanged) { Clear(); return; }
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.Target.IsDisposed) continue;
            entry.Target.Transform.LocalScale = entry.LocalScale * cumulative;
            if (_aroundCenter)
                entry.Target.Transform.Position = _center + (entry.Position - _center) * cumulative;
        }
    }

    internal void Clear() => _entries.Clear();
}
