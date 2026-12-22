// Adapted for XEngine from MikkTSpaceSharp (Roman Shapiro, 2025).
// Original MikkTSpace: Morten S. Mikkelsen, 2011. See LICENSE-port and LICENSE-original.
// Altered: internal namespace, checked scratch sizes, recursion stack guards.
#nullable disable
using System;

namespace XEngine.Clay.Internal.MikkTSpace;
internal static class Utility
{
	public static double ToRadians(double angles)
	{
		return angles * Math.PI / 180.0;
	}

	public static bool NotZero(this float fX)
	{
		return Math.Abs(fX) > 1.1754943508222875E-38;
	}
}
