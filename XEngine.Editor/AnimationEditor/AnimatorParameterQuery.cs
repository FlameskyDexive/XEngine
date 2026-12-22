using System;
using System.Collections.Generic;
using XEngine.Animation;

namespace XEngine.Editor.AnimationEditor;

internal enum AnimatorParameterFilter { Name, Float, Int, Bool, Trigger }

/// <summary>Preserves asset indices and parameter identities through filtered/sorted presentation.</summary>
internal sealed class AnimatorParameterQuery
{
    internal readonly record struct Entry(int Index, AnimatorController.Parameter Parameter);
    private readonly List<Entry> _results = new();
    private readonly List<(AnimatorController.Parameter Parameter, string Name, AnimatorParameterType Type)> _source = new();
    private AnimatorController? _controller;
    private string? _text;
    private AnimatorParameterFilter _filter;
    internal int Revision { get; private set; }

    internal IReadOnlyList<Entry> Prepare(AnimatorController controller, string text, AnimatorParameterFilter filter)
    {
        var parameters = controller.Parameters;
        bool changed = !ReferenceEquals(_controller, controller) || _text != text || _filter != filter || _source.Count != parameters.Count;
        if (!changed)
            for (int i = 0; i < parameters.Count; i++)
                if (!ReferenceEquals(_source[i].Parameter, parameters[i]) || _source[i].Name != parameters[i].Name || _source[i].Type != parameters[i].Type)
                { changed = true; break; }
        if (!changed) return _results;
        _controller = controller; _text = text; _filter = filter; Revision++;
        _source.Clear(); _results.Clear();
        string[] tokens = text.ToLower().Split(' ');
        for (int i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i]; _source.Add((p, p.Name, p.Type));
            if (filter != AnimatorParameterFilter.Name && !p.Type.ToString().Equals(filter.ToString(), StringComparison.Ordinal)) continue;
            string name = p.Name.ToLower().Replace(" ", "", StringComparison.Ordinal);
            bool match = true;
            for (int t = 0; t < tokens.Length; t++)
                if (!name.Contains(tokens[t], StringComparison.Ordinal)) { match = false; break; }
            if (match) _results.Add(new(i, p));
        }
        if (text.Length > 0 || filter != AnimatorParameterFilter.Name)
            _results.Sort((a, b) =>
            {
                bool ap = a.Parameter.Name.ToLower().Replace(" ", "", StringComparison.Ordinal).StartsWith(tokens[0], StringComparison.Ordinal);
                bool bp = b.Parameter.Name.ToLower().Replace(" ", "", StringComparison.Ordinal).StartsWith(tokens[0], StringComparison.Ordinal);
                if (ap != bp) return ap ? -1 : 1;
                int result = a.Parameter.Name.CompareTo(b.Parameter.Name);
                return result != 0 ? result : a.Index.CompareTo(b.Index);
            });
        return _results;
    }
}
