namespace XEngine.Scribe;

/// <summary>Color for a half-open UTF-16 source range in a plain text layout.
/// A shaped cluster takes the color of its first source character.</summary>
public readonly struct FontColorRange
{
    public readonly int Start, End;
    public readonly FontColor Color;
    public FontColorRange(int start, int end, FontColor color)
    { Start = start; End = end; Color = color; }
}
