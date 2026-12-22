// Adapted for XEngine from MikkTSpaceSharp (Roman Shapiro, 2025).
// Original MikkTSpace: Morten S. Mikkelsen, 2011. See LICENSE-port and LICENSE-original.
// Altered: internal namespace, checked scratch sizes, recursion stack guards.
#nullable disable
using System.Runtime.InteropServices;

namespace XEngine.Clay.Internal.MikkTSpace;
internal static partial class MikkTSpace
{
	public struct SEdgeInternal
	{
		public int i0, i1, f;
	}


	[StructLayout(LayoutKind.Explicit)]
	public unsafe struct SEdge
	{
		[FieldOffset(0)]
		public SEdgeInternal i;

		[FieldOffset(0)]
		public fixed int array[3];
	}
}
