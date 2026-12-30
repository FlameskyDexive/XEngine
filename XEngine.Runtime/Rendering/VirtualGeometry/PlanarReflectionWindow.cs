// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>Bounds of a horizontal, one-sided reflector or an opening above
/// it. Bounds are in world space. A default or empty window has no area.</summary>
public readonly record struct PlanarReflectionWindow(float Height, float MinX, float MaxX, float MinZ, float MaxZ)
{
    public bool HasArea => MaxX > MinX && MaxZ > MinZ;

    /// <summary>
    /// Widen this receiver at the reference eye so a single visibility pass
    /// also includes reflections cast from the other sampled eye positions.
    /// Supply real eyes above the one-sided surface. This changes only the
    /// visibility bounds, not the part of the surface shaded as a mirror.
    /// </summary>
    public PlanarReflectionWindow EncloseMotion(Float3 referenceEye, ReadOnlySpan<Float3> eyes)
    {
        float height = referenceEye.Y - Height;
        if (!(height > 0) || !HasArea) return default;
        float x0 = MinX, x1 = MaxX, z0 = MinZ, z1 = MaxZ;
        foreach (ref readonly var eye in eyes)
        {
            float h = eye.Y - Height;
            if (!(h > 0)) continue;
            // For a ray bouncing at p, project its point at altitude k back
            // through the reference eye. Its footprint is a convex combination
            // of p and referenceEye + (p - eye) * height / h, with coefficient
            // k / (k + height). Both endpoints suffice for every altitude.
            float ratio = height / h;
            x0 = MathF.Min(x0, referenceEye.X + (MinX-eye.X)*ratio);
            x1 = MathF.Max(x1, referenceEye.X + (MaxX-eye.X)*ratio);
            z0 = MathF.Min(z0, referenceEye.Z + (MinZ-eye.Z)*ratio);
            z1 = MathF.Max(z1, referenceEye.Z + (MaxZ-eye.Z)*ratio);
        }
        return new(Height, x0, x1, z0, z1);
    }

    /// <summary>Project the edges of a horizontal opening onto the reflector.
    /// Use a conservative opening that includes all holes in the intervening
    /// surface. A camera below the opening can see the entire receiver.</summary>
    public PlanarReflectionWindow Through(Float3 eye, PlanarReflectionWindow opening)
    {
        if (eye.Y <= Height || !HasArea) return default;
        if (opening.Height >= eye.Y || opening.Height < Height) return this;
        if (!opening.HasArea) return default;
        float ratio = (eye.Y - Height) / (eye.Y - opening.Height);
        return new(Height, MathF.Max(MinX, eye.X + (opening.MinX-eye.X)*ratio),
            MathF.Min(MaxX, eye.X + (opening.MaxX-eye.X)*ratio),
            MathF.Max(MinZ, eye.Z + (opening.MinZ-eye.Z)*ratio),
            MathF.Min(MaxZ, eye.Z + (opening.MaxZ-eye.Z)*ratio));
    }

    /// <summary>Clip the actual surface against a perspective frustum. Use the
    /// real camera and normalized forward, right and up directions. Pass
    /// guarded half-angle tangents for sampling distortion or delayed culling.
    /// Returns an enclosing rectangle including parts with no visible corners.</summary>
    public PlanarReflectionWindow Visible(Float3 eye, Float3 forward, Float3 right, Float3 up,
        float tanX, float tanY, float far, float margin = 0f)
    {
        if (!HasArea || !(eye.Y > Height) || !(far > 0)) return default;
        margin = MathF.Max(0, margin);
        // Each clipping plane adds at most one vertex to a convex polygon.
        // Work relative to the eye to preserve detail at large world offsets.
        Span<Float3> p = stackalloc Float3[12], q = stackalloc Float3[12];
        p[0] = new Float3(MinX, Height, MinZ) - eye;
        p[1] = new Float3(MaxX, Height, MinZ) - eye;
        p[2] = new Float3(MaxX, Height, MaxZ) - eye;
        p[3] = new Float3(MinX, Height, MaxZ) - eye;
        int count = Clip(p, 4, q, forward, margin);
        count = Clip(q, count, p, forward * -1f, far + margin);
        float xPad = margin * MathF.Sqrt(1 + tanX*tanX);
        float yPad = margin * MathF.Sqrt(1 + tanY*tanY);
        count = Clip(p, count, q, forward*tanX + right, xPad);
        count = Clip(q, count, p, forward*tanX - right, xPad);
        count = Clip(p, count, q, forward*tanY + up, yPad);
        count = Clip(q, count, p, forward*tanY - up, yPad);
        if (count == 0) return default;
        float x0 = p[0].X, x1 = x0, z0 = p[0].Z, z1 = z0;
        for (int i = 1; i < count; ++i)
        {
            x0 = MathF.Min(x0,p[i].X);
            x1 = MathF.Max(x1,p[i].X);
            z0 = MathF.Min(z0,p[i].Z);
            z1 = MathF.Max(z1,p[i].Z);
        }
        return new(Height, x0+eye.X, x1+eye.X, z0+eye.Z, z1+eye.Z);
    }

    private static int Clip(ReadOnlySpan<Float3> source, int count, Span<Float3> target, Float3 normal, float offset)
    {
        if (count == 0) return 0;
        int written = 0;
        Float3 a = source[count-1];
        float da = Float3.Dot(a,normal) + offset;
        for (int i = 0; i < count; ++i)
        {
            Float3 b = source[i];
            float db = Float3.Dot(b,normal) + offset;
            // Endpoints on the plane already belong to the output.
            if ((da < 0 && db > 0) || (da > 0 && db < 0))
                target[written++] = a + (b-a)*(da/(da-db));
            if (db >= 0) target[written++] = b;
            a = b;
            da = db;
        }
        return written;
    }
}

/// <summary>The rays from the reflected eye through the window. Build once
/// per view. Test spheres in the original world, before reflecting instances.</summary>
public readonly struct PlanarReflectionVolume
{
    private readonly Float3 _eye, _left, _right, _front, _back;
    private readonly float _height;
    public bool Valid { get; }

    public PlanarReflectionVolume(Float3 eye, PlanarReflectionWindow window, float padX = 0, float padZ = 0)
    {
        float h = eye.Y - window.Height;
        if (!(h > 0) || !window.HasArea) return;
        padX = MathF.Max(0, padX);
        padZ = MathF.Max(0, padZ);
        Valid = true;
        _height = window.Height;
        _eye = new Float3(eye.X,window.Height-h,eye.Z);
        _left = Unit(h, eye.X-window.MinX+padX, 0);
        _right = Unit(-h, window.MaxX-eye.X+padX, 0);
        _front = Unit(0, eye.Z-window.MinZ+padZ, h);
        _back = Unit(0, window.MaxZ-eye.Z+padZ, -h);
    }

    private static Float3 Unit(float x, float y, float z) => new Float3(x,y,z) * (1f / MathF.Sqrt(x*x+y*y+z*z));

    /// <summary>Whether the sphere might contribute to this reflector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(Float3 center, float radius) => Test(center, radius);

    /// <summary>Whether the entire sphere fits. A fully enclosed instance
    /// does not need a per-cluster aperture test.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(Float3 center, float radius) => Test(center, -radius);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Test(Float3 center, float radius)
    {
        if (!Valid || center.Y + radius < _height) return false;
        Float3 delta = center - _eye;
        return Float3.Dot(_left,delta) >= -radius && Float3.Dot(_right,delta) >= -radius &&
            Float3.Dot(_front,delta) >= -radius && Float3.Dot(_back,delta) >= -radius;
    }
}
