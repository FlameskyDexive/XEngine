using XEngine.Quill;
using XEngine.Vector;

namespace XEngine.OrigamiUI;

/// <summary>Optional host-owned edge rendering and hit geometry. Draw endpoints are screen-space
/// logical node centers; hit endpoints and pointer are graph-space. Other edges retain port routing.</summary>
public abstract class GraphEdgeFace
{
    public virtual float HitDistance => 10;
    public virtual bool IgnoreAltAndDoubleClicks => false;
    public abstract float Distance(Float2 from, Float2 to, Float2 pointer, float zoom);
    public abstract bool Intersects(Float2 from, Float2 to, Float2 min, Float2 max, float zoom);
    public abstract void Draw(Canvas canvas, Float2 from, Float2 to, float zoom, bool selected, bool preview = false);
}
