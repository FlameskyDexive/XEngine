using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Project grid/table sub-asset disclosure chevrons (IP-A3.5a): the shared foldout
/// chevron family from IP-A3.4 (collapsed points right, expanded points down) drawn into the same
/// centred 14x16 slot the disclosure control has always used. The glyphs are theme-ink vectors —
/// one artwork for every DPI, the tint contributes only its alpha — with bounded state caching so
/// warm lookups allocate nothing.</summary>
internal static class ProjectSubAssetDisclosureIcons
{
    private static readonly IOrigamiIcon?[] Icons = new IOrigamiIcon?[2];

    internal static IOrigamiIcon Get(bool expanded, float dpi)
    {
        int slot = expanded ? 1 : 0;
        return Icons[slot] ??= new SlottedIcon(
            EditorFoldoutIcons.Instance.GetIcon(expanded, pressed: false, focused: false, dpiScale: 1f)!);
    }

    /// <summary>Centres the chevron's 14x16 logical slot in the square disclosure hit target
    /// without stretching it.</summary>
    internal static Rect DrawRect(Rect slot)
    {
        const float width = 14f;
        const float height = 16f;
        float x = slot.Min.X + (slot.Size.X - width) * .5f;
        float y = slot.Min.Y + (slot.Size.Y - height) * .5f;
        return new Rect(x, y, x + width, y + height);
    }

    private sealed class SlottedIcon(IOrigamiIcon source) : IStableOrigamiIcon
    {
        public object? PaintDependency => source is IStableOrigamiIcon stable ? stable.PaintDependency : source;

        public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
            => source.Draw(canvas, DrawRect(rect), color, strokeWidth);
    }
}
