using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Optional immutable state images supplied by a desktop host.</summary>
public interface IOrigamiCheckboxIcons
{
    IOrigamiIcon? GetIcon(bool value, bool mixed, bool hovered, bool focused);
}

/// <summary>Optional checkbox image provider that selects a source bitmap for the current display scale.</summary>
public interface IOrigamiDpiAwareCheckboxIcons : IOrigamiCheckboxIcons
{
    /// <summary>Return the checkbox state image best suited to <paramref name="dpiScale"/>.</summary>
    IOrigamiIcon? GetIcon(bool value, bool mixed, bool hovered, bool focused, float dpiScale);
}

/// <summary>Optional compact checkbox chrome for desktop editor hosts.</summary>
public readonly record struct OrigamiCheckboxStyle(
    float Size, float RowHeight, float CornerRadius,
    Color Background, Color HoverBackground, Color PressedBackground,
    Color Border, Color HoverBorder, Color FocusBorder, Color Mark, Color DisabledMark)
{
    internal static OrigamiCheckboxStyle? Lerp(OrigamiCheckboxStyle? a, OrigamiCheckboxStyle? b, float t)
    {
        if (a is not { } x || b is not { } y) return t < .5f ? a : b;
        return new(Mix(x.Size, y.Size, t), Mix(x.RowHeight, y.RowHeight, t),
            Mix(x.CornerRadius, y.CornerRadius, t),
            OrigamiRamp.LerpColor(x.Background, y.Background, t),
            OrigamiRamp.LerpColor(x.HoverBackground, y.HoverBackground, t),
            OrigamiRamp.LerpColor(x.PressedBackground, y.PressedBackground, t),
            OrigamiRamp.LerpColor(x.Border, y.Border, t),
            OrigamiRamp.LerpColor(x.HoverBorder, y.HoverBorder, t),
            OrigamiRamp.LerpColor(x.FocusBorder, y.FocusBorder, t),
            OrigamiRamp.LerpColor(x.Mark, y.Mark, t),
            OrigamiRamp.LerpColor(x.DisabledMark, y.DisabledMark, t));
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;
}
