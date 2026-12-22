using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Optional host-owned popup arrow images, resolved lazily at the drawing DPI.</summary>
public interface IOrigamiPopupIcons
{
    IOrigamiIcon? GetArrow(float dpiScale);
}

/// <summary>Closed popup chrome. Font and height use the shared field metrics.</summary>
public readonly record struct OrigamiPopupFieldStyle(
    float CornerRadius, float PaddingLeft, float PaddingRight, float ArrowSize, float DisabledOpacity,
    Color Background, Color HoverBackground, Color ActiveBackground, Color Border,
    Color BottomBorder, Color FocusBorder, Color Text, Color PlaceholderText)
{
    internal static OrigamiPopupFieldStyle? Lerp(OrigamiPopupFieldStyle? a, OrigamiPopupFieldStyle? b, float t)
    {
        if (a is not { } x || b is not { } y) return t < .5f ? a : b;
        return new(Mix(x.CornerRadius,y.CornerRadius,t), Mix(x.PaddingLeft,y.PaddingLeft,t),
            Mix(x.PaddingRight,y.PaddingRight,t), Mix(x.ArrowSize,y.ArrowSize,t),
            Mix(x.DisabledOpacity,y.DisabledOpacity,t),
            OrigamiRamp.LerpColor(x.Background,y.Background,t),
            OrigamiRamp.LerpColor(x.HoverBackground,y.HoverBackground,t),
            OrigamiRamp.LerpColor(x.ActiveBackground,y.ActiveBackground,t),
            OrigamiRamp.LerpColor(x.Border,y.Border,t), OrigamiRamp.LerpColor(x.BottomBorder,y.BottomBorder,t),
            OrigamiRamp.LerpColor(x.FocusBorder,y.FocusBorder,t), OrigamiRamp.LerpColor(x.Text,y.Text,t),
            OrigamiRamp.LerpColor(x.PlaceholderText,y.PlaceholderText,t));
    }
    private static float Mix(float a,float b,float t) => a+(b-a)*t;
}
