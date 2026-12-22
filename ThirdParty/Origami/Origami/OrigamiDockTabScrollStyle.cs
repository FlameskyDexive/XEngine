using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Optional host-owned Dock strip arrows, selected at the drawing DPI.</summary>
public interface IOrigamiDockTabScrollIcons
{
    IOrigamiIcon? GetArrow(bool right, float dpiScale);
}

/// <summary>Opaque edge overlays keep clipped tab text from showing through the scrollers.</summary>
public readonly record struct OrigamiDockTabScrollStyle(
    Color Background, Color HoverBackground, Color BottomBorder, float IconSize,
    IOrigamiDockTabScrollIcons Icons);
