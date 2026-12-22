using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Optional toolbar-search chrome; ordinary text and search fields retain their defaults.</summary>
public readonly record struct OrigamiSearchFieldStyle(Color Background, Color Border, Color TopBorder,
    Color HoverBorder, Color FocusBorder, float LeftRadius = 4f);
