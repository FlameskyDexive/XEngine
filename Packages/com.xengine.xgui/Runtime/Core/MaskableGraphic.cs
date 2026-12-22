using XEngine.Echo;
using XEngine.Runtime.UI;

namespace XEngine.Runtime.UI;

/// <summary>Graphic base that participates in the parent RectMask and Stencil Mask clip chain.</summary>
public abstract class MaskableGraphic : Graphic
{
    [SerializeField] private bool _maskable = true;

    public bool Maskable
    {
        get => _maskable;
        set => SetField(ref _maskable, value, UIDirtyFlags.Hierarchy | UIDirtyFlags.Clip);
    }

    public override bool IsMaskable => _maskable;

    public RectMask? GetRectMask()
        => _maskable ? GameObject.GetComponentInParent<RectMask>(includeSelf: false) : null;
}
