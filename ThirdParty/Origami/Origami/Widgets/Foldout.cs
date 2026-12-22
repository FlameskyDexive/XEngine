// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;

using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>
/// Fluent builder for an Origami foldout. Construct via <see cref="Origami.Foldout"/>;
/// chain modifiers; call <see cref="Body"/> to render.
/// </summary>
/// <remarks>
/// Layout when expanded:
/// <list type="bullet">
/// <item><description>Header — top-rounded only, fills the foldout's row width, hosts the chevron / toggle / label / badge.</description></item>
/// <item><description>Body wrapper — bottom-rounded, same surface tone as the header (extends visually). Wraps the inner content panel and a vertical scroll if needed.</description></item>
/// <item><description>Inner content panel — sits inside the body wrapper with margin and its own rounded outline; uses a darker fill so it reads as a recessed inset where actual content lives.</description></item>
/// </list>
/// </remarks>
public sealed class FoldoutBuilder
{
    private static readonly object s_foldoutPaintSource = new();

    private readonly Paper _paper;
    private readonly string _id;
    private readonly string _label;
    private readonly OrigamiTheme _theme;
    private readonly OrigamiFoldoutStyle _style;

    private OrigamiVariant _variant = OrigamiVariant.Default;
    private bool _defaultExpanded;
    private bool _animateExpansion = true;
    private bool? _expandedOverride;
    private Action<bool>? _onExpandChanged;
    private bool? _toggleValue;
    private Action<bool>? _toggleSetter;
    private string? _badge;
    private IOrigamiIcon? _icon;

    private Color? _headerBgOverride;
    private Color? _bodyBgOverride;
    private bool _bodyOutlined;
    private float? _roundingOverride;

    internal FoldoutBuilder(Paper paper, string id, string label, OrigamiTheme theme, OrigamiFoldoutStyle style)
    {
        _paper = paper ?? throw new ArgumentNullException(nameof(paper));
        _id = id ?? throw new ArgumentNullException(nameof(id));
        _label = label ?? string.Empty;
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _style = style;
    }

    // ── Variant ────────────────────────────────────────────────────────

    public FoldoutBuilder Variant(OrigamiVariant variant) { _variant = variant; return this; }
    public FoldoutBuilder Primary() => Variant(OrigamiVariant.Primary);
    public FoldoutBuilder Success() => Variant(OrigamiVariant.Success);
    public FoldoutBuilder Warning() => Variant(OrigamiVariant.Warning);
    public FoldoutBuilder Danger() => Variant(OrigamiVariant.Danger);
    public FoldoutBuilder Info() => Variant(OrigamiVariant.Info);
    public FoldoutBuilder Subtle() => Variant(OrigamiVariant.Subtle);

    // ── Behaviour ──────────────────────────────────────────────────────

    /// <summary>First-time expansion state. After the first frame, user expand state persists in element storage.</summary>
    public FoldoutBuilder DefaultExpanded(bool expanded = true) { _defaultExpanded = expanded; return this; }

    /// <summary>Disable the height transition for settings lists that must open completely on one redraw.</summary>
    public FoldoutBuilder AnimateExpansion(bool animate = true) { _animateExpansion = animate; return this; }

    /// <summary>
    /// Controlled expansion: the caller owns the open state. Overrides the internal storage so the
    /// foldout renders exactly <paramref name="value"/>; <paramref name="onChanged"/> fires with the
    /// requested state when the header is clicked. Use this for accordions (single-open groups).
    /// </summary>
    public FoldoutBuilder Expanded(bool value, Action<bool> onChanged)
    {
        _expandedOverride = value;
        _onExpandChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        return this;
    }

    /// <summary>
    /// Add an enable toggle next to the header chevron. The label dims when <paramref name="value"/> is false;
    /// <paramref name="setter"/> fires on click.
    /// </summary>
    public FoldoutBuilder Toggle(bool value, Action<bool> setter)
    {
        _toggleValue = value;
        _toggleSetter = setter ?? throw new ArgumentNullException(nameof(setter));
        return this;
    }

    /// <summary>Right-aligned text on the header — use for counts, summaries, status indicators.</summary>
    public FoldoutBuilder Badge(string? text) { _badge = text; return this; }

    /// <summary>
    /// Optional leading vector icon, drawn between the caret and the label. The stroke color is
    /// preset to the acc-300 accent (<c>theme.Primary.C700</c>); the action receives the icon's
    /// canvas and bounds — draw a path and <c>Stroke()</c> (or override the stroke color yourself).
    /// </summary>
    public FoldoutBuilder Icon(IOrigamiIcon? icon) { _icon = icon; return this; }

    // ── Per-instance style overrides ───────────────────────────────────

    public FoldoutBuilder HeaderBackground(Color color) { _headerBgOverride = color; return this; }
    public FoldoutBuilder BodyBackground(Color color) { _bodyBgOverride = color; return this; }
    public FoldoutBuilder BodyOutlined(bool outlined = true) { _bodyOutlined = outlined; return this; }
    public FoldoutBuilder Rounding(float radius) { _roundingOverride = radius; return this; }

    // ── Terminator ─────────────────────────────────────────────────────

    /// <summary>Render the foldout. <paramref name="drawContents"/> only runs when expanded.</summary>
    public void Body(Action drawContents)
    {
        ArgumentNullException.ThrowIfNull(drawContents);

        var ink = _theme.Ink;
        var metrics = _theme.Metrics;
        bool inspectorStyle = _style == OrigamiFoldoutStyle.UnityInspector;
        float rounding = _roundingOverride ?? (inspectorStyle ? 0f : 9f);

        // Nebula "w2fold" tokens.
        Color bdSoft = _theme.BorderSoft;   // --bd-soft
        Color glassIn = _theme.Glass;       // --glass-in
        Color hoverPurple = _theme.Hover;    // rgba(168,85,247,0.12)
        Color caretCol = ink.C200;                            // --t-lo
        Color labelCol = ink.C500;                            // --t-hi
        Color badgeCol = ink.C300;                            // --t-mid
        Color accIcon = _theme.Primary.C700;                 // --acc-300

        bool hasToggle = _toggleValue.HasValue;
        bool isEnabled = _toggleValue ?? true;

        // Subtle and Inspector foldouts suppress the idle glass fill; everything else uses glass-in unless overridden.
        Color headerBg = _headerBgOverride
            ?? (inspectorStyle || _variant == OrigamiVariant.Subtle ? Color.Transparent : glassIn);

        float headH = inspectorStyle ? MathF.Max(16f, metrics.HeaderHeight) : metrics.FontSize + 18f;
        float padX = inspectorStyle ? 4f : 11f;
        float gap = inspectorStyle ? 6f : 8f;

        // Standalone Origami keeps its bordered card. The Inspector profile uses a flat header/body
        // separator like Unity's component groups.
        var container = _paper.Column($"{_id}")
            .Width(UnitValue.Stretch())
            .Height(UnitValue.Auto);
        if (inspectorStyle)
            container.Rounded(rounding).BorderColor(Color.Transparent).BorderWidth(0f).Clip();
        else
            container.Rounded(rounding).BorderColor(bdSoft).BorderWidth(1f).Clip();

        using (container.Enter())
        {
            var header = _paper.Row($"{_id}_header")
                .Width(UnitValue.Stretch())
                .Height(headH);
            if (inspectorStyle)
                header.TabIndex(0);

            bool expanded = _expandedOverride ?? _paper.GetElementStorage(header._handle, "exp", _defaultExpanded);
            Action<bool>? onExpandChanged = _onExpandChanged;
            void ToggleExpanded()
            {
                if (inspectorStyle)
                    _paper.SetFocus(header._handle);
                if (onExpandChanged != null)
                    onExpandChanged(!expanded);
                else
                    _paper.SetElementStorage(header._handle, "exp", !expanded);
            }

            // Grab the open/close animation value up front so we can skip the body when fully closed.
            float anim;
            using (header.Enter())
                anim = _animateExpansion ? _paper.AnimateBool(expanded, 0.2f) : expanded ? 1f : 0f;

            if (headerBg.A > 0)
                header.BackgroundColor(headerBg);
            if (!inspectorStyle)
                header.Hovered.BackgroundColor(hoverPurple).End();
            // Round the header fill to match the clipped rounded container (a rectangular clip alone
            // leaves square top corners poking over the border): top-only when a body follows, else all.
            if (expanded || anim > float.Epsilon)
                header.RoundedTop(rounding);
            else
                header.Rounded(rounding);
            header.OnClick(_ => ToggleExpanded());
            header.Cursor(PaperCursor.Pointer);

            using (header.Enter())
            {
                var headerHandle = _paper.CurrentParent;
                // Inspector header text is an interactable child whose click bubbles to this row,
                // so the active element is often the label rather than the header itself.
                bool pressed = inspectorStyle
                    ? _paper.IsElementHovered(headerHandle.Data.ID) && _paper.IsPointerDown(PaperMouseBtn.Left)
                    : _paper.IsParentActive;
                bool focused = _paper.IsElementFocused(headerHandle.Data.ID);
                if (inspectorStyle && focused
                    && (_paper.IsKeyPressed(PaperKey.Space)
                        || _paper.IsKeyPressed(PaperKey.Enter)
                        || _paper.IsKeyPressed(PaperKey.KeypadEnter)))
                {
                    ToggleExpanded();
                }

                float leftPad = padX;

                // Inspector foldouts use the installed Unity IMGUI state images. Standalone Origami
                // cards retain their animated vector disclosure and never depend on editor art.
                float arrowSize = inspectorStyle ? 13f : 14f;
                using (_paper.Box($"{_id}_arrow")
                    .Width(arrowSize).Height(headH)
                    .Margin(leftPad, gap, 0, 0)
                    .IsNotInteractable()
                    .Enter())
                {
                    var caretHandle = _paper.CurrentParent;
                    IOrigamiIcon? disclosure = null;
                    if (inspectorStyle && _theme.FoldoutIcons is { } foldoutIcons)
                    {
                        disclosure = foldoutIcons is IOrigamiDpiAwareFoldoutIcons dpiAware
                            ? dpiAware.GetIcon(expanded, pressed, focused, _paper.DisplayFramebufferScale.X)
                            : foldoutIcons.GetIcon(expanded, pressed, focused);
                    }

                    if (disclosure is { } image)
                    {
                        if (image is IStableOrigamiIcon stable)
                        {
                            ulong iconVersion = (expanded ? 1UL : 0UL) | (pressed ? 2UL : 0UL) | (focused ? 4UL : 0UL);
                            _paper.DrawVersioned(ref caretHandle, "origami.foldout.disclosure", iconVersion, 0,
                                stable, stable.PaintDependency, (canvas, rr) => DrawDisclosure(image, canvas, rr));
                        }
                        else
                            _paper.Draw((canvas, rr) => DrawDisclosure(image, canvas, rr));
                    }
                    else
                    {
                        // The glyph font is empty. The vector fallback keeps custom themes usable.
                        float a = anim;
                        ulong caretVersion = unchecked((uint)BitConverter.SingleToInt32Bits(a))
                            | (ulong)unchecked((uint)caretCol.ToArgb()) << 32;
                        _paper.DrawVersioned(ref caretHandle, "origami.foldout.caret", caretVersion, 0,
                            s_foldoutPaintSource, null, (canvas, rr) =>
                        {
                            float cx = (float)(rr.Min.X + rr.Size.X * 0.5f);
                            float cy = (float)(rr.Min.Y + rr.Size.Y * 0.5f);
                            DrawCaret(canvas, cx, cy, a, caretCol);
                        });
                    }
                }
                leftPad = 0f;

                // Optional leading accent icon (acc-300), vertically centered in the header.
                if (_icon != null)
                {
                    var icon = _icon;
                    using (_paper.Box($"{_id}_icon")
                        .Width(14f).Height(headH)
                        .Margin(0, gap, 0, 0)
                        .IsNotInteractable()
                        .Enter())
                    {
                        var iconHandle = _paper.CurrentParent;
                        if (icon is IStableOrigamiIcon stable)
                        {
                            ulong iconVersion = unchecked((uint)accIcon.ToArgb());
                            _paper.DrawVersioned(ref iconHandle, "origami.foldout.icon", iconVersion, 0,
                                icon, stable.PaintDependency, (canvas, rr) =>
                            {
                                const float isz = 14f;
                                float ix = (float)(rr.Min.X + (rr.Size.X - isz) * 0.5f);
                                float iy = (float)(rr.Min.Y + (rr.Size.Y - isz) * 0.5f);
                                var cell = new XEngine.Vector.Rect(ix, iy, ix + isz, iy + isz);
                                icon.Draw(canvas, cell, accIcon);
                            });
                        }
                        else
                        {
                            _paper.Draw((canvas, rr) =>
                            {
                                const float isz = 14f;
                                float ix = (float)(rr.Min.X + (rr.Size.X - isz) * 0.5f);
                                float iy = (float)(rr.Min.Y + (rr.Size.Y - isz) * 0.5f);
                                var cell = new XEngine.Vector.Rect(ix, iy, ix + isz, iy + isz);
                                icon.Draw(canvas, cell, accIcon);
                            });
                        }
                    }
                }

                if (_theme.Font != null)
                {
                    bool drawBadge = !string.IsNullOrEmpty(_badge);

                    // Enable toggle (optional). The glyph font is empty, so this reads as a small
                    // click target that dims the label as feedback.
                    if (hasToggle)
                    {
                        var setter = _toggleSetter!;
                        if (inspectorStyle)
                        {
                            using (_paper.Box($"{_id}_chk_host")
                                .Width(_theme.Checkboxes?.Size ?? 14f).Height(headH)
                                .Margin(0, gap, 0, 0)
                                .IsNotInteractable()
                                .Enter())
                            {
                                Origami.Checkbox(_paper, $"{_id}_chk", isEnabled, setter)
                                    .Style(ToggleStyle.Checkbox)
                                    .Size(_theme.Checkboxes?.Size ?? 14f)
                                    .NoLabel()
                                    .StopPropagationOnClick()
                                    .Show();
                            }
                        }
                        else
                        {
                            _paper.Box($"{_id}_chk")
                                .Width(metrics.IconWidth).Height(headH)
                                .Margin(0, gap, 0, 0)
                                .Alignment(TextAlignment.MiddleCenter)
                                .OnClick(0, (_, e) => { e.StopPropagation(); setter(!isEnabled); });
                        }
                    }

                    // Label — fills the remaining width; carries the right edge padding when no badge follows.
                    _paper.Box($"{_id}_lbl")
                        .Width(UnitValue.Stretch())
                        .Margin(leftPad, drawBadge ? 0 : padX, 0, 0)
                        .Text(_label, inspectorStyle ? _theme.Font : _theme.SemiBold ?? _theme.Font)
                        .TextColor(hasToggle && !isEnabled ? ink.C300 : labelCol)
                        .Alignment(TextAlignment.MiddleLeft)
                        .FontSize(metrics.FontSize);

                    // Badge — last child, carries the right edge padding.
                    if (drawBadge)
                    {
                        _paper.Box($"{_id}_badge")
                            .Width(UnitValue.Auto).Height(headH)
                            .Margin(metrics.BadgePadLeft, padX, 0, 0)
                            .Text(_badge, _theme.Font)
                            .TextColor(badgeCol)
                            .FontSize(metrics.FontSize - 1f)
                            .Alignment(TextAlignment.MiddleRight);
                    }
                }
            }

            // ── Body ──────────────────────────────────────────────────

            if (!expanded && anim <= float.Epsilon)
                return;

            Color bodyBg = _bodyBgOverride ?? Color.Transparent;

            // Body wrapper collapses via an animated height and is clipped so content wipes in/out.
            var body = _paper.Column($"{_id}_body")
                .Width(UnitValue.Stretch())
                .Height(UnitValue.Lerp(0, UnitValue.Auto, anim))
                .Clip();
            if (bodyBg.A > 0)
                body.BackgroundColor(bodyBg);

            using (body.Enter())
            {
                // 1px bd-soft rule separating the header from the body (CSS border-top).
                _paper.Box($"{_id}_sep")
                    .Width(UnitValue.Stretch()).Height(1f)
                    .BackgroundColor(bdSoft)
                    .IsNotInteractable();

                float contentLeft = inspectorStyle ? 0f : 12f;
                float contentRight = inspectorStyle ? 0f : 12f;
                float contentTop = inspectorStyle ? 2f : 10f;
                float contentBottom = inspectorStyle ? 2f : 10f;
                var content = _paper.Box($"{_id}_inner")
                    .Width(UnitValue.Stretch())
                    .Height(UnitValue.Auto)
                    .Padding(contentLeft, contentRight, contentTop, contentBottom)
                    .TextColor(ink.C300)                 // --t-mid body text
                    .FontSize(metrics.FontSize);
                if (_bodyOutlined && !inspectorStyle)
                    content.BorderColor(bdSoft).BorderWidth(1f);

                using (content.Enter())
                    drawContents();
            }
        }
    }

    // Two-segment chevron. Base shape points right (collapsed); rotates 90° to point down as
    // `anim` goes 0 → 1. Points from the prototype: (-2,-3.5) → (1.5,0) → (-2,3.5) about the center.
    private static void DrawCaret(Canvas canvas, float cx, float cy, float anim, Color color)
    {
        float th = anim * (MathF.PI * 0.5f);
        float cos = MathF.Cos(th), sin = MathF.Sin(th);

        float ax = cx + (-2f) * cos - (-3.5f) * sin;
        float ay = cy + (-2f) * sin + (-3.5f) * cos;
        float bx = cx + (1.5f) * cos;
        float by = cy + (1.5f) * sin;
        float dx = cx + (-2f) * cos - (3.5f) * sin;
        float dy = cy + (-2f) * sin + (3.5f) * cos;

        canvas.SaveState();
        canvas.SetStrokeColor(color);
        canvas.SetStrokeWidth(1.5f);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.BeginPath();
        canvas.MoveTo(ax, ay);
        canvas.LineTo(bx, by);
        canvas.LineTo(dx, dy);
        canvas.Stroke();
        canvas.RestoreState();
    }

    private static void DrawDisclosure(IOrigamiIcon image, Canvas canvas, XEngine.Vector.Rect bounds)
    {
        const float size = 13f;
        float x = (float)(bounds.Min.X + (bounds.Size.X - size) * 0.5f);
        float y = (float)(bounds.Min.Y + (bounds.Size.Y - size) * 0.5f);
        image.Draw(canvas, new XEngine.Vector.Rect(x, y, x + size, y + size), Color.White);
    }
}
