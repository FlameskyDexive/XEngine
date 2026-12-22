using XEngine.Echo;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Places a translated colored shadow copy behind a Graphic or Text mesh.</summary>
[AddComponentMenu("UI/Effects/Shadow")]
public class Shadow : BaseMeshEffect
{
    [SerializeField] private Float2 _effectDistance = new(1f, -1f);
    [SerializeField] private Color _effectColor = new(0f, 0f, 0f, 0.5f);
    [SerializeField] private bool _useGraphicAlpha = true;

    public Float2 EffectDistance { get => _effectDistance; set => SetEffectField(ref _effectDistance, value); }
    public Color EffectColor { get => _effectColor; set => SetEffectField(ref _effectColor, value); }
    public bool UseGraphicAlpha { get => _useGraphicAlpha; set => SetEffectField(ref _useGraphicAlpha, value); }

    public override void ModifyMesh(VertexHelper vh) => vh.AddShadow(_effectDistance, _effectColor, _useGraphicAlpha);
}
