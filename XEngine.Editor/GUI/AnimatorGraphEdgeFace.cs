using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using XEngine.Vector.Spatial;
using Color=System.Drawing.Color;

namespace XEngine.Editor.GUI;

internal sealed class AnimatorGraphEdgeFace : GraphEdgeFace
{
    private readonly record struct Context(AnimatorController.Transition? Transition,bool State);
    private readonly List<Context> _contexts=new();
    internal static readonly AnimatorGraphEdgeFace Preview=new();
    private static readonly Color Selected=Color.FromArgb(107,179,255),Selector=Color.FromArgb(128,128,128),Default=Color.FromArgb(153,102,0);
    internal int ContextCount=>_contexts.Count;
    internal int ArrowCount=>_contexts.Count>1?3:1;
    internal float LiveProgress { get; set; } = -1f;
    public override bool IgnoreAltAndDoubleClicks=>true;
    internal void Add(AnimatorController.Transition? transition,bool state)=>_contexts.Add(new(transition,state));

    internal Color LineColor(bool selected)
    {
        if(selected)return Selected;
        bool state=false;
        for(int i=0;i<_contexts.Count;i++)
        {
            if(_contexts[i].Transition==null)return Default;
            state|=_contexts[i].State;
        }
        return _contexts.Count>0&&!state?Selector:Color.White;
    }

    internal Color ArrowColor(int index,bool selected)
    {
        int muted=0,solo=0,state=0;
        for(int i=0;i<_contexts.Count;i++)
        {
            var c=_contexts[i];if(c.State)state++;
            if(c.Transition?.Mute==true)muted++;else if(c.Transition?.Solo==true)solo++;
        }
        Color color=LineColor(selected);int total=_contexts.Count;
        if(total>0&&muted==total)color=Color.Red;
        else if(total>0&&solo==total)color=Color.Lime;
        else if(index==0){if(muted>0)color=Color.Red;else if(solo>0)color=Color.Lime;}
        else if(index==2&&muted>0&&solo>0)color=Color.Lime;
        if(index==1&&state>0&&state<total)color=Selector;
        return color;
    }

    public override float Distance(Float2 from,Float2 to,Float2 pointer,float zoom)
        =>AnimatorGraphEdgeGeometry.Create(from,to,zoom).Distance(pointer);
    public override bool Intersects(Float2 from,Float2 to,Float2 min,Float2 max,float zoom)
        =>AnimatorGraphEdgeGeometry.Create(from,to,zoom).Intersects(min,max);

    public override void Draw(Canvas canvas,Float2 from,Float2 to,float zoom,bool selected,bool preview=false)
    {
        var geometry=AnimatorGraphEdgeGeometry.Create(from,to,zoom,preview,zoom);
        float multiplier=zoom/MathF.Max(.25f,zoom);
        if(!geometry.Self)Strip(canvas,geometry.From,geometry.To,10*multiplier,LineColor(selected));
        int count=preview?1:ArrowCount;
        for(int i=0;i<count;i++)
        {
            var arrow=geometry.Arrow(i,count,zoom,zoom);float size=5*multiplier;
            Float2 tip=arrow.center+arrow.direction*size;
            Float2 a=arrow.center-arrow.direction*size+arrow.cross*size;
            Float2 b=arrow.center-arrow.direction*size-arrow.cross*size;
            var color=preview?Color.White:ArrowColor(i,selected);
            canvas.SaveState();canvas.SetFillColor(Color32.FromArgb(color.A,color.R,color.G,color.B));
            canvas.BeginPath();canvas.MoveTo(tip.X,tip.Y);canvas.LineTo(a.X,a.Y);canvas.LineTo(b.X,b.Y);canvas.ClosePath();canvas.Fill();canvas.RestoreState();
            Strip(canvas,tip,a,2*multiplier,color);Strip(canvas,a,b,2*multiplier,color);Strip(canvas,b,tip,2*multiplier,color);
        }
        // Unity's live overload has no static connection texture. Keep it separate from
        // the transparent texture profile used by the ordinary line and arrow outlines.
        if (!preview && !geometry.Self && LiveProgress >= 0f)
        {
            Float2 end = geometry.From + (geometry.To - geometry.From) * Math.Clamp(LiveProgress,0,1);
            Float2 delta = end - geometry.From;
            float length = MathF.Sqrt(delta.X*delta.X+delta.Y*delta.Y);
            if (length > 0)
            {
                canvas.SaveState();canvas.TransformBy(Transform2D.CreateTranslation(geometry.From.X,geometry.From.Y));
                canvas.TransformBy(Transform2D.CreateRotationRadians(MathF.Atan2(delta.Y,delta.X)));
                // Quill's solid rasterization is an adaptation of the texture-free Handles line;
                // native OS antialiasing equivalence has not been measured.
                canvas.RectFilled(0,-5*multiplier,length,10*multiplier,Color32.FromArgb(255,107,179,255));
                canvas.RestoreState();
            }
        }
    }

    private static void Strip(Canvas canvas,Float2 from,Float2 to,float width,Color color)
    {
        Float2 delta=to-from;float length=MathF.Sqrt(delta.X*delta.X+delta.Y*delta.Y);if(length<=0)return;
        canvas.SaveState();canvas.TransformBy(Transform2D.CreateTranslation(from.X,from.Y));
        canvas.TransformBy(Transform2D.CreateRotationRadians(MathF.Atan2(delta.Y,delta.X)));
        // The replaced Connection bitmap carried a band in the middle quarter of its slot; paint
        // that band directly so the line weight and placement stay identical.
        canvas.RectFilled(0,-width*.125f,length,width*.25f,Color32.FromArgb(color.A,color.R,color.G,color.B));
        canvas.RestoreState();
    }
}
