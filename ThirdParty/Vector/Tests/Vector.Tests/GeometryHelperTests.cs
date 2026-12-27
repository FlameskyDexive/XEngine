// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using Xunit;

namespace XEngine.Vector.Tests;

public class GeometryHelperTests
{
    [Fact]
    public void DirectionsAndAngleConversions_MatchExpectedValues()
    {
        Assert.Equal(new Float3(0f, 1f, 0f), Maths.Up());
        Assert.Equal(new Float3(0f, -1f, 0f), Maths.Down());
        Assert.Equal(new Float3(0f, 0f, 1f), Maths.Forward());
        Assert.Equal(new Float3(0f, 0f, -1f), Maths.Back());
        Assert.Equal(new Float3(1f, 0f, 0f), Maths.Right());
        Assert.Equal(new Float3(-1f, 0f, 0f), Maths.Left());

        Assert.Equal(MathF.PI, Maths.Radians(180f), precision: 5);
        Assert.Equal(180f, Maths.Degrees(MathF.PI), precision: 4);
        Assert.Equal(Math.PI * 0.5, Maths.Radians(90.0), precision: 10);
        Assert.Equal(90.0, Maths.Degrees(Math.PI * 0.5), precision: 10);
    }

    [Fact]
    public void VectorMetricAndRotationHelpers_MatchUnderlyingTypes()
    {
        var a = new Float3(1f, 2f, 3f);
        var b = new Float3(4f, 6f, 3f);

        Assert.Equal(5f, Maths.Distance(a, b), precision: 5);
        Assert.Equal(25f, Maths.DistanceSq(a, b), precision: 5);
        Assert.Equal(5f, Maths.Length(b - a), precision: 5);
        Assert.Equal(25f, Maths.LengthSq(b - a), precision: 5);
        Assert.Equal(Float3.Dot(a, b), Maths.Dot(a, b), precision: 5);
        Assert.Equal(Float3.Cross(a, b), Maths.Cross(a, b));

        var n = Maths.Normalize(new Float3(0f, 3f, 4f));
        Assert.Equal(1f, Maths.Length(n), precision: 5);
        Assert.Equal(Maths.Forward(), Maths.NormalizeSafe(Float3.Zero, Maths.Forward()));

        var rot90Y = Quaternion.FromEulerRadians(0f, Maths.Radians(90f), 0f);
        var rotated = Maths.Mul(rot90Y, Maths.Forward());
        Assert.Equal(1f, rotated.X, precision: 4);
        Assert.Equal(0f, rotated.Y, precision: 4);
        Assert.Equal(0f, rotated.Z, precision: 4);

        var mid = Maths.Slerp(Quaternion.Identity, rot90Y, 0.5f);
        var midForward = Maths.Mul(mid, Maths.Forward());
        Assert.Equal(MathF.Sin(Maths.Radians(45f)), midForward.X, precision: 4);
        Assert.Equal(MathF.Cos(Maths.Radians(45f)), midForward.Z, precision: 4);

        Assert.Equal(Quaternion.Identity, Quaternion.LookRotationSafe(Float3.Zero, Maths.Up()));
    }
}
