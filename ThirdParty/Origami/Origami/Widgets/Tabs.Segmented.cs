using System;
using System.Drawing;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.OrigamiUI;

public sealed partial class TabsBuilder
{
    private bool _centered, _disabled;

    /// <summary>Center the natural-width segmented group in a full-width host.</summary>
    public TabsBuilder Centered(bool centered = true) { _centered = centered; return this; }
    /// <summary>Disable selection and close/press actions for segmented tabs.</summary>
    public TabsBuilder Disabled(bool disabled = true) { _disabled = disabled; return this; }

    private void ShowSegmented()
    {
        var style = _theme.SegmentedTabs ?? new OrigamiSegmentedTabStyle(24, 12, 6, 3,
            _theme.Neutral.C300, _theme.Neutral.C200, _theme.Neutral.C400, _theme.Primary.C500,
            _theme.BorderStrong, _theme.Primary.C500, _theme.Ink.C500, _theme.Ink.C300);
        float height = _height > 0 ? _height : style.Height;
        bool enabled = !_disabled && !Origami.IsReadOnly;
        IDisposable? center = _centered
            ? _paper.Row($"{_id}_center").Width(_width ?? UnitValue.Stretch()).Height(height).Enter() : null;
        try
        {
            var bar = _paper.Row(_id).Width(_centered ? UnitValue.Auto : _width ?? UnitValue.Auto)
                .Height(height).Padding(1).RowBetween(1).Rounded(style.CornerRadius)
                .BackgroundColor(style.Border);
            if (_centered) bar.Margin(UnitValue.Stretch(), UnitValue.Stretch(), 0, 0);
            using (bar.Enter())
            {
                var strip = _paper.CurrentParent;
                bool keyboardHandled = false;
                for (int i = 0; i < _items.Count; i++)
                    DrawSegment(i, height - 2, style, strip, enabled, ref keyboardHandled);
            }
        }
        finally { center?.Dispose(); }
    }

    private void DrawSegment(int index, float height, OrigamiSegmentedTabStyle style,
        ElementHandle strip, bool enabled, ref bool keyboardHandled)
    {
        var item = _items[index]; var font = _theme.Font;
        bool selected = index == _selectedIndex;
        bool fillWidth = !_centered && _width is { HasAuto: false };
        var tab = _paper.Row($"{_id}_t{index}")
            .Width(fillWidth ? UnitValue.Stretch() : UnitValue.Auto)
            .Height(height).MinWidth(24).Padding(style.Padding, style.Padding, 0, 0).RowBetween(4)
            .Rounded(index == 0 ? MathF.Max(0, style.CornerRadius - 1) : 0,
                index == _items.Count - 1 ? MathF.Max(0, style.CornerRadius - 1) : 0,
                index == _items.Count - 1 ? MathF.Max(0, style.CornerRadius - 1) : 0,
                index == 0 ? MathF.Max(0, style.CornerRadius - 1) : 0);
        if (enabled)
        {
            tab.TabIndex(0).Cursor(PaperCursor.Pointer).OnClick(_ =>
            {
                if (index != _selectedIndex) _onSelect(index);
            });
            if (_onTabPress != null) tab.OnPress(e => _onTabPress(index, e.PointerPosition));
        }
        using (tab.Enter())
        {
            var handle = _paper.CurrentParent;
            int requested = _paper.GetElementStorage(strip, "segment-focus", -1);
            if (enabled && requested == index)
            {
                _paper.SetFocus(handle);
                _paper.SetElementStorage(strip, "segment-focus", -1);
            }
            bool hovered = enabled && _paper.IsParentHovered;
            bool pressed = enabled && _paper.IsParentActive;
            bool focused = enabled && _paper.IsElementFocused(handle.Data.ID);
            Color fill = selected ? hovered ? style.SelectedHoverBackground ?? style.SelectedBackground : style.SelectedBackground
                : pressed ? style.PressedBackground
                : hovered ? style.HoverBackground : style.Background;
            tab.BackgroundColor(fill);
            // Paper's ordinary style/text/icon commands retain their own stable paint dependencies.
            // Keep font and optional image resources out of an aggregate custom paint closure.
            if (focused)
            {
                if (style.FocusBottomColor is { } focusBottom && style.FocusBottomHeight > 0)
                    _paper.Box($"{_id}_focus{index}").PositionType(PositionType.SelfDirected)
                        .Left(-style.Padding).Top(MathF.Max(0, height - style.FocusBottomHeight))
                        .Width(UnitValue.Percentage(100))
                        .Height(MathF.Min(height, style.FocusBottomHeight))
                        .BackgroundColor(focusBottom).IsNotInteractable();
                else
                    tab.BorderWidth(1).BorderColor(style.FocusBorder);
            }
            if (focused && !keyboardHandled)
            {
                int next = index;
                if (_paper.IsKeyPressed(PaperKey.Left)) next = (index + _items.Count - 1) % _items.Count;
                else if (_paper.IsKeyPressed(PaperKey.Right)) next = (index + 1) % _items.Count;
                else if (_paper.IsKeyPressed(PaperKey.Home)) next = 0;
                else if (_paper.IsKeyPressed(PaperKey.End)) next = _items.Count - 1;
                bool activate = _paper.IsKeyPressed(PaperKey.Space) || _paper.IsKeyPressed(PaperKey.Enter)
                    || _paper.IsKeyPressed(PaperKey.KeypadEnter);
                if (next != index || activate)
                {
                    keyboardHandled = true;
                    if (next != _selectedIndex) _onSelect(next);
                    _paper.SetElementStorage(strip, "segment-focus", next);
                }
            }
            Color text = enabled ? style.Text : style.DisabledText;
            if (item.Icon != null)
                _paper.Box($"{_id}_icon{index}").Size(style.FontSize, style.FontSize)
                    .Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch()).IsNotInteractable()
                    .Icon(_paper, item.Icon, text);
            else if (font != null && !string.IsNullOrEmpty(item.Glyph))
                _paper.Box($"{_id}_glyph{index}").Size(style.FontSize, height).IsNotInteractable()
                    .Text(item.Glyph, font).FontSize(style.FontSize).TextColor(text)
                    .Alignment(TextAlignment.MiddleCenter);
            if (font != null)
            {
                _paper.Box($"{_id}_label{index}").Width(fillWidth ? UnitValue.Stretch() : UnitValue.Auto)
                    .Height(height).Text(item.Label, font).FontSize(style.FontSize).TextColor(text)
                    // Auto widths already fit the full label. Truncating them can feed fractional
                    // text measurements back into Auto sizing and remove a character unnecessarily.
                    .Alignment(TextAlignment.MiddleCenter).TextTruncate(fillWidth).IsNotInteractable();
                if (!string.IsNullOrEmpty(item.Badge))
                    _paper.Box($"{_id}_badge{index}").Width(UnitValue.Auto).Height(height)
                        .Text(item.Badge, font).FontSize(style.FontSize - 2).TextColor(text)
                        .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            }
            if (_onClose != null)
            {
                var close = _paper.Box($"{_id}_x{index}").Size(14, height)
                    .Icon(_paper, _theme.Icons.Close, text, size: 10);
                if (enabled) close.IsNotFocusable().OnPress(e => { e.StopPropagation(); _paper.SetFocus(handle); })
                    .OnClick(e => { e.StopPropagation(); _onClose(index); }).Cursor(PaperCursor.Pointer);
                else close.IsNotInteractable();
            }
        }
    }
}
