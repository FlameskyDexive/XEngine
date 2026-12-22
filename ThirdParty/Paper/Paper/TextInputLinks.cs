using System;
using XEngine.Scribe;
using XEngine.Vector;

namespace XEngine.PaperUI;

/// <summary>A link's half-open UTF-16 range and caller-owned destination ID.</summary>
public readonly record struct TextInputLinkSpan(int Start, int Length, int Id);

/// <summary>Immutable link ranges bound to an exact plain text value. The original shaped text
/// remains the source for rendering, hit testing, selection and clipboard. Clusters take the
/// color and link of their first source character. Only read-only, unmasked inputs use links.</summary>
public sealed class TextInputLinks
{
    private readonly TextInputLinkSpan[] _spans;
    private readonly FontColorRange[] _colors;
    private readonly Action<int> _activate;
    public string Text { get; }
    public int Count => _spans.Length;
    public TextInputLinkSpan GetSpan(int index) => _spans[index];
    internal ReadOnlySpan<FontColorRange> Colors => _colors;

    public TextInputLinks(string text, ReadOnlySpan<TextInputLinkSpan> spans, Color32 color, Action<int> activate)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        _activate = activate ?? throw new ArgumentNullException(nameof(activate));
        _spans = spans.ToArray(); _colors = new FontColorRange[spans.Length];
        int previousEnd = 0;
        for (int i = 0; i < spans.Length; i++)
        {
            var span = spans[i];
            if (span.Start < previousEnd || span.Length <= 0 || span.Start > text.Length - span.Length)
                throw new ArgumentException("Links must be sorted, non-overlapping ranges within the text.", nameof(spans));
            int end = span.Start + span.Length;
            if ((span.Start > 0 && char.IsLowSurrogate(text[span.Start]) && char.IsHighSurrogate(text[span.Start - 1]))
                || (end < text.Length && char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1])))
                throw new ArgumentException("Link boundaries must not split a surrogate pair.", nameof(spans));
            _colors[i] = new FontColorRange(span.Start, end, new FontColor(color.R, color.G, color.B, color.A));
            previousEnd = end;
        }
    }

    internal void Activate(int index) => _activate(_spans[index].Id);

    /// <summary>Returns the actual glyph-advance hit, never the nearest caret in blank space.</summary>
    internal int HitTest(TextLayout layout, Float2 point)
    {
        for (int li = 0; li < layout.Lines.Count; li++)
        {
            var line = layout.Lines[li];
            if (point.Y < line.Position.Y || point.Y >= line.Position.Y + line.Height) continue;
            for (int i = 0; i < _spans.Length; i++)
            {
                var span = _spans[i];
                int from = Math.Max(span.Start, line.StartIndex), to = Math.Min(span.Start + span.Length, line.EndIndex);
                if (from >= to) continue;
                // Match single-pass coloring at a ligature boundary: a cluster belongs to a
                // range exactly when its first source character does. Never hit half a glyph.
                for (int gi = 0; gi < line.Glyphs.Count; gi++)
                {
                    var glyph = line.Glyphs[gi];
                    int end = glyph.CharIndex + glyph.CharCount;
                    if (from > glyph.CharIndex && from < end) from = end;
                    if (to > glyph.CharIndex && to < end) to = end;
                }
                if (from >= to) continue;
                // Use the original wrapped layout's advances, including spaces inside a path.
                // Never extend the link to the nearest caret in the rest of the line.
                float x1 = from == line.StartIndex ? line.Position.X : layout.GetCursorPosition(from).X;
                float x2 = to == line.EndIndex ? line.Position.X + line.Width : layout.GetCursorPosition(to).X;
                if (point.X >= x1 && point.X < x2) return i;
            }
        }
        return -1;
    }
}
