namespace XEngine.Scribe;

/// <summary>The size unit selected once when a font face is constructed.</summary>
public enum FontSizeMode
{
    /// <summary>Existing Scribe convention: hhea ascent-minus-descent equals the requested size.</summary>
    PixelHeight = 0,
    /// <summary>The requested size is the font em in pixels (head.unitsPerEm).</summary>
    Em = 1
}
