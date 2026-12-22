using System;
using System.Drawing;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.OrigamiUI;

public static partial class Origami
{
    /// <summary>A closed popup field whose caller owns the chooser and its contents.</summary>
    public static ElementBuilder PopupButton(Paper paper, string id, string caption, Action open,
        float height = 18f)
    {
        var theme = Current;
        bool editable = !IsReadOnly;
        var trigger = paper.Row(id).Width(UnitValue.Stretch()).Height(height);
        if (!editable) trigger.IsNotFocusable();
        var permission = PopupEditPermission.Capture(paper, trigger._handle, editable);
        trigger.OnClick((permission, open), static (state, e) =>
        {
            e.StopPropagation();
            if (state.permission.TryGetEditableTrigger(out _)) state.open();
        });
        if (editable && paper.IsElementFocused(trigger._handle.Data.ID)
            && (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter)
                || paper.IsKeyPressed(PaperKey.Space)) && permission.TryGetEditableTrigger(out _))
            open();
        if (theme.PopupFields is { } style)
        {
            PopupFieldInternal.ConfigureFrame(trigger, UnitValue.Stretch(), height, style);
            using (trigger.Enter())
            {
                PopupFieldInternal.ApplyState(trigger, paper, style, editable, subtle: false);
                PopupFieldInternal.DrawBody(paper, id, theme, style, caption, false, editable);
            }
        }
        else
        {
            float opacity = editable ? 1f : .5f;
            Color Tint(Color c) => Color.FromArgb((int)(c.A * opacity + .5f), c.R, c.G, c.B);
            trigger.BackgroundColor(Tint(theme.Field)).BorderColor(Tint(theme.BorderSoft)).BorderWidth(1)
                .Padding(4, 4, 0, 0).Rounded(theme.Metrics.SmallRounding);
            using (trigger.Enter())
            {
                if (theme.Font is { } font)
                    paper.Box($"{id}_lbl").Width(UnitValue.Stretch()).Height(height).IsNotInteractable()
                        .Text(caption, font).FontSize(theme.Metrics.FontSize).TextColor(Tint(theme.Ink.C500))
                        .Alignment(TextAlignment.MiddleLeft).TextTruncate();
                paper.Box($"{id}_chev").Size(12, 12).IsNotInteractable()
                    .Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
                    .Icon(paper, theme.Icons.ChevronDown, Tint(theme.Ink.C300), size: 12);
            }
        }
        return trigger;
    }
}
