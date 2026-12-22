// Adapted for XEngine from MikkTSpaceSharp (Roman Shapiro, 2025).
// Original MikkTSpace: Morten S. Mikkelsen, 2011. See LICENSE-port and LICENSE-original.
// Altered: internal namespace, checked scratch sizes, recursion stack guards.
#nullable disable
namespace XEngine.Clay.Internal.MikkTSpace;
internal struct SVec2
{
	public float x;
	public float y;

	public SVec2(float xx, float yy)
	{
		x = xx;
		y = yy;
	}

	public override string ToString() => $"{x}, {y}";
}
