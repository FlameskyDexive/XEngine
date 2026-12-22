using System;
using System.Drawing;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.OrigamiUI;

/// <summary>Shared opt-in closed field drawing; list behavior remains with DropdownInternal.</summary>
internal static class PopupFieldInternal
{
    private static readonly object BottomEdgeSource = new();

    internal static float ResolveHeight(OrigamiTheme theme, float current, bool explicitHeight)
        => !explicitHeight && theme.PopupFields.HasValue
            ? MathF.Max(16, theme.Metrics.Fields?.MinimumHeight ?? current) : current;

    internal static void ConfigureFrame(ElementBuilder trigger, UnitValue width, float height,
        OrigamiPopupFieldStyle style)
        => trigger.Width(width).Height(height).Rounded(style.CornerRadius).BorderWidth(1)
            .Padding(style.PaddingLeft,style.PaddingRight,0,1);

    internal static void ApplyState(ElementBuilder trigger, Paper paper, OrigamiPopupFieldStyle style,
        bool editable, bool subtle)
    {
        int id=trigger._handle.Data.ID;
        bool hovered=editable&&paper.IsElementHovered(id), focused=editable&&paper.IsElementFocused(id);
        bool active=editable&&paper.IsParentActive;
        float opacity=editable?1:Math.Clamp(style.DisabledOpacity,0,1);
        Color background=active?style.ActiveBackground:hovered?style.HoverBackground:style.Background;
        Color border=focused?style.FocusBorder:style.Border;
        if(subtle){background=Color.Transparent;if(!hovered&&!focused)border=Color.Transparent;}
        trigger.BackgroundColor(Fade(background,opacity)).BorderColor(Fade(border,opacity))
            .Cursor(PaperCursor.Default);
        if(!editable)trigger.IsNotFocusable();
        Color bottom=Fade(focused?style.FocusBorder:style.BottomBorder,opacity);
        if(subtle&&!hovered&&!focused)bottom=Color.Transparent;
        var handle=trigger._handle;
        float radius=style.CornerRadius;
        // Color-only command; text and image dependencies stay on their own children.
        paper.DrawVersioned(ref handle,"origami.popup.bottom",unchecked((uint)bottom.ToArgb()),
            unchecked((uint)BitConverter.SingleToInt32Bits(radius)),BottomEdgeSource,null,
            (canvas,rect)=>canvas.RectFilled((float)rect.Min.X+radius,(float)rect.Max.Y-1,
                MathF.Max(0,(float)rect.Size.X-2*radius),1,bottom));
    }

    internal static void DrawBody(Paper paper,string id,OrigamiTheme theme,OrigamiPopupFieldStyle style,
        string text,bool isEmpty,bool editable,string? prefix=null,bool hideArrow=false)
    {
        float opacity=editable?1:Math.Clamp(style.DisabledOpacity,0,1);
        float size=theme.Metrics.Fields?.FontSize??theme.Metrics.FontSize;
        var font=theme.Font;
        if(font!=null)
        {
            if(prefix!=null)
                paper.Box($"{id}_pfx").Width(UnitValue.Auto).Height(UnitValue.Stretch())
                    .Margin(0,theme.Metrics.SpacingMedium,0,0).IsNotInteractable()
                    .Text(prefix,font).FontSize(size).TextColor(Fade(style.PlaceholderText,opacity))
                    .Alignment(TextAlignment.MiddleLeft);
            paper.Box($"{id}_lbl").Width(UnitValue.Stretch()).Height(UnitValue.Stretch())
                .IsNotInteractable().Text(text,font).FontSize(size)
                .TextColor(Fade(isEmpty?style.PlaceholderText:style.Text,opacity))
                .Alignment(prefix!=null?TextAlignment.MiddleRight:TextAlignment.MiddleLeft).TextTruncate();
        }
        if(!hideArrow)
        {
            var icon=theme.PopupIcons?.GetArrow(paper.DpiScale);
            paper.Box($"{id}_chev").Size(style.ArrowSize,style.ArrowSize)
                .Margin(0,0,UnitValue.Stretch(),UnitValue.Stretch()).IsNotInteractable()
                .Icon(paper,icon??theme.Icons.ChevronDown,Fade(Color.White,opacity),size:style.ArrowSize);
        }
    }
    private static Color Fade(Color color,float opacity)
        =>Color.FromArgb((int)(color.A*opacity+.5f),color.R,color.G,color.B);
}
