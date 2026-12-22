using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Compact joined toolbar segment metrics and state colors.</summary>
public readonly record struct OrigamiSegmentedTabStyle(
    float Height, float FontSize, float Padding, float CornerRadius,
    Color Background, Color HoverBackground, Color PressedBackground, Color SelectedBackground,
    Color Border, Color FocusBorder, Color Text, Color DisabledText,
    Color? SelectedHoverBackground = null, Color? FocusBottomColor = null, float FocusBottomHeight = 0);
