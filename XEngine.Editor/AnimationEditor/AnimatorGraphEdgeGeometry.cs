using System;
using XEngine.Vector;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Installed Animator EdgeGUI formulas, kept shared by paint and hit testing.</summary>
internal readonly record struct AnimatorGraphEdgeGeometry(Float2 From, Float2 To, Float2 Cross, bool Self)
{
    internal static AnimatorGraphEdgeGeometry Create(Float2 from, Float2 to, float zoom, bool preview = false, float scale = 1)
    {
        Float2 delta=to-from;float length=MathF.Sqrt(delta.X*delta.X+delta.Y*delta.Y);
        Float2 cross=length>0 ? new Float2(-delta.Y/length,delta.X/length) : Float2.Zero;
        Float2 offset=cross*(5/MathF.Max(.33f,zoom)*scale);
        return new(from+offset,preview?to:to+offset,cross,from==to);
    }

    internal float Distance(Float2 point)
    {
        if(Self)return Length(point-(From+new Float2(0,30)));
        Float2 d=To-From;float squared=d.X*d.X+d.Y*d.Y;
        float t=squared>0?Math.Clamp(((point.X-From.X)*d.X+(point.Y-From.Y)*d.Y)/squared,0,1):0;
        return Length(point-(From+d*t));
    }

    internal bool Intersects(Float2 min,Float2 max)
    {
        if(Self){var p=From+new Float2(0,30);return p.X>=min.X&&p.X<=max.X&&p.Y>=min.Y&&p.Y<=max.Y;}
        float lo=0,hi=1;Float2 d=To-From;
        return Clip(From.X,d.X,min.X,max.X,ref lo,ref hi)&&Clip(From.Y,d.Y,min.Y,max.Y,ref lo,ref hi);
    }

    private static bool Clip(float origin,float direction,float min,float max,ref float lo,ref float hi)
    {
        if(direction==0)return origin>=min&&origin<=max;
        float a=(min-origin)/direction,b=(max-origin)/direction;if(a>b)(a,b)=(b,a);
        lo=MathF.Max(lo,a);hi=MathF.Min(hi,b);return lo<=hi;
    }

    internal (Float2 center,Float2 direction,Float2 cross) Arrow(int index,int count,float zoom,float scale=1)
    {
        Float2 a=From,b=To,cross=Cross;
        if(Self){a+=new Float2(0,31)*scale;b+=new Float2(0,30)*scale;cross=new Float2(-1,0);}
        Float2 delta=b-a;float length=Length(delta);Float2 direction=length>0?delta/length:Float2.Zero;
        Float2 mid=(a+b)*.5f-cross*(.5f*scale);
        float spacing=MathF.Min(13/MathF.Max(.25f,zoom)*scale*1.5f,Length(mid-a))*.66f;
        return(mid+(Self?cross:direction)*((count>1?index-1:index)*spacing),direction,cross);
    }

    private static float Length(Float2 p)=>MathF.Sqrt(p.X*p.X+p.Y*p.Y);
}
