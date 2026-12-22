using XEngine.Echo;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Places four edge copies behind a Graphic or Text mesh for an inexpensive outline.</summary>
[AddComponentMenu("UI/Effects/Outline")]
public sealed class Outline : BaseMeshEffect
{
    [SerializeField] private Float2 _effectDistance = new(1f, -1f);
    [SerializeField] private Color _effectColor = Color.Black;
    [SerializeField] private bool _useGraphicAlpha = true;

    public Float2 EffectDistance { get => _effectDistance; set => SetEffectField(ref _effectDistance, value); }
    public Color EffectColor { get => _effectColor; set => SetEffectField(ref _effectColor, value); }
    public bool UseGraphicAlpha { get => _useGraphicAlpha; set => SetEffectField(ref _useGraphicAlpha, value); }

    public override void ModifyMesh(VertexHelper vh) => vh.AddOutline(_effectDistance, _effectColor, _useGraphicAlpha);
}
