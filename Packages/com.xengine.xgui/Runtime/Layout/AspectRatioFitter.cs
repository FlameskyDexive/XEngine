using XEngine.Echo;
using XEngine.Runtime.UI;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Runtime.UI;

/// <summary>Constrains a RectTransform to an aspect ratio during the layout calculation stage.</summary>
[AddComponentMenu("UI/Layout/Aspect Ratio Fitter")]
public sealed class AspectRatioFitter : UIBehaviour, ILayoutSelfController
{
    public enum AspectMode { None, WidthControlsHeight, HeightControlsWidth, FitInParent, EnvelopeParent }

    [SerializeField] private AspectMode _aspectMode;
    [SerializeField] private float _aspectRatio = 1f;

    public AspectMode Mode { get => _aspectMode; set => SetField(ref _aspectMode, value, UIDirtyFlags.Layout); }
    public float AspectRatio
    {
        get => _aspectRatio;
        set => SetField(ref _aspectRatio, Maths.Max(0.0001f, value), UIDirtyFlags.Layout);
    }

    public override void OnDirtyFlagsChanged(UIDirtyFlags flags)
        => CanvasUpdateRegistry.Register(this, flags);

    public override void OnCanvasRebuildCompleted(UIDirtyFlags processedFlags)
        => CanvasUpdateRegistry.Unregister(this, processedFlags);

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void ApplyLayout(in Rect parentRect)
    {
        RectTransform? rt = GameObject.RectTransform;
        if (rt == null || Mode == AspectMode.None) return;

        float parentW = Maths.Max(0f, parentRect.Size.X);
        float parentH = Maths.Max(0f, parentRect.Size.Y);
        float anchorSpanX = parentW * (rt.AnchorMax.X - rt.AnchorMin.X);
        float anchorSpanY = parentH * (rt.AnchorMax.Y - rt.AnchorMin.Y);

        Float2 size = rt.SizeDelta;
        float ratio = Maths.Max(0.0001f, AspectRatio);
        switch (Mode)
        {
            case AspectMode.WidthControlsHeight:
            {
                float currentW = anchorSpanX + size.X;
                size.Y = (currentW / ratio) - anchorSpanY;
                break;
            }
            case AspectMode.HeightControlsWidth:
            {
                float currentH = anchorSpanY + size.Y;
                size.X = (currentH * ratio) - anchorSpanX;
                break;
            }
            case AspectMode.FitInParent:
            case AspectMode.EnvelopeParent:
            {
                float width = Mode == AspectMode.FitInParent
                    ? Maths.Min(parentW, parentH * ratio)
                    : Maths.Max(parentW, parentH * ratio);
                float height = width / ratio;
                size = new Float2(width - anchorSpanX, height - anchorSpanY);
                break;
            }
        }
        rt.SizeDelta = size;
    }
}
