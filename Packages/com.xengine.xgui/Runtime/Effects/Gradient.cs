using XEngine.Echo;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Direction mode for <see cref="Gradient"/> vertex color interpolation.</summary>
public enum UIGradientDirection
{
    Vertical = 0,
    Horizontal = 1,
    FourCorners = 2,
}

/// <summary>Applies a smooth vertical, horizontal, or 4-corner color gradient across a Graphic or Text mesh.</summary>
[AddComponentMenu("UI/Effects/Gradient")]
public sealed class Gradient : BaseMeshEffect
{
    [SerializeField] private UIGradientDirection _direction = UIGradientDirection.Vertical;
    [SerializeField] private Color _topColor = Color.White;
    [SerializeField] private Color _bottomColor = new(0.6f, 0.8f, 1f, 1f);
    [SerializeField] private Color _topRightColor = Color.White;
    [SerializeField] private Color _bottomRightColor = new(0.6f, 0.8f, 1f, 1f);
    [SerializeField] private bool _multiplyVertexColor = true;

    public UIGradientDirection Direction { get => _direction; set => SetEffectField(ref _direction, value); }
    public Color TopColor { get => _topColor; set => SetEffectField(ref _topColor, value); }
    public Color BottomColor { get => _bottomColor; set => SetEffectField(ref _bottomColor, value); }
    public Color TopRightColor { get => _topRightColor; set => SetEffectField(ref _topRightColor, value); }
    public Color BottomRightColor { get => _bottomRightColor; set => SetEffectField(ref _bottomRightColor, value); }
    public bool MultiplyVertexColor { get => _multiplyVertexColor; set => SetEffectField(ref _multiplyVertexColor, value); }

    public override void ModifyMesh(VertexHelper vh)
    {
        int count = vh.currentVertCount;
        if (count <= 0) return;

        UIMeshBuilder builder = vh.Builder;
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            Float3 p = builder.GetPosition(i);
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        float invW = maxX > minX + 1e-5f ? 1f / (maxX - minX) : 0f;
        float invH = maxY > minY + 1e-5f ? 1f / (maxY - minY) : 0f;

        for (int i = 0; i < count; i++)
        {
            Float3 p = builder.GetPosition(i);
            float tx = Maths.Clamp((p.X - minX) * invW, 0f, 1f);
            float ty = Maths.Clamp((p.Y - minY) * invH, 0f, 1f);

            Color grad = _direction switch
            {
                UIGradientDirection.Horizontal => LerpColor(_bottomColor, _topColor, tx),
                UIGradientDirection.FourCorners => LerpColor(
                    LerpColor(_bottomColor, _bottomRightColor, tx),
                    LerpColor(_topColor, _topRightColor, tx),
                    ty),
                _ => LerpColor(_bottomColor, _topColor, ty),
            };

            if (_multiplyVertexColor)
            {
                Color orig = builder.GetColor(i);
                grad = new Color(orig.R * grad.R, orig.G * grad.G, orig.B * grad.B, orig.A * grad.A);
            }
            builder.SetVertexColor(i, (Color32)grad);
        }
    }

    private static Color LerpColor(in Color a, in Color b, float t)
        => new(
            a.R + (b.R - a.R) * t,
            a.G + (b.G - a.G) * t,
            a.B + (b.B - a.B) * t,
            a.A + (b.A - a.A) * t);
}
