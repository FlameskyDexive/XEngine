// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <vector>
#include <meshoptimizer.h>

namespace xengine_geometry
{
// A subpixel collapse can put the back of a thin sheet in front of its
// artwork. Screen-space distance alone cannot bound the resulting change
// in coverage. Test for new transverse crossings of opposing surfaces in
// the trial patch. A conflict pins removed neighbours for the next trial.
class LayerGuard
{
    using Vec = std::array<float, 3>;
    using Id = unsigned;
    using List = std::vector<Id>;
    using Bytes = std::vector<unsigned char>;

    static Vec sub(Vec a, Vec b) { return {a[0]-b[0], a[1]-b[1], a[2]-b[2]}; }
    static float dot(Vec a, Vec b) { return a[0]*b[0]+a[1]*b[1]+a[2]*b[2]; }
    static Vec cross(Vec a, Vec b)
    {
        return {a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0]};
    }

    struct Triangle
    {
        Vec p[3], lo, hi, normal;
        float tolerance, spanSq;
        Id offset;
    };

    // Both triangles must pass through the opposite plane. Touching an
    // edge, using coincident front and back faces, or sharing a vertex is
    // not an inversion. Use local differences for large model pivots.
    static bool section(const Triangle& a, const Triangle& plane,
        Vec origin, int axis, float& lo, float& hi)
    {
        float d[3];
        for (int i = 0; i < 3; ++i)
            d[i] = dot(plane.normal, sub(a.p[i], plane.p[0]));
        if (std::min({d[0], d[1], d[2]}) >= -a.tolerance ||
            std::max({d[0], d[1], d[2]}) <=  a.tolerance) return false;
        float u[2];
        int n = 0;
        for (int i = 0; i < 3; ++i)
        {
            int j = (i + 1) % 3;
            if ((d[i] < 0) == (d[j] < 0)) continue;
            float t = d[i] / (d[i] - d[j]);
            u[n++] = (a.p[i][axis] - origin[axis]) + t * (a.p[j][axis] - a.p[i][axis]);
        }
        if (n != 2) return false;
        lo = std::min(u[0], u[1]);
        hi = std::max(u[0], u[1]);
        return true;
    }

    static int largest(Vec x)
    {
        return x[0] >= x[1] && x[0] >= x[2] ? 0 : x[1] >= x[2] ? 1 : 2;
    }

    // Intersecting foliage and overlapping sheets can already be present
    // in the source. Only treat the pair as a shell if two retained corners
    // are opposite one another across a small, positive thickness.
    static bool pairedCorners(const Triangle& a, const Triangle& b)
    {
        float limit = .01f * std::min(a.spanSq, b.spanSq);
        for (Vec u : a.p)
            for (Vec v : b.p)
            {
                Vec gap = sub(u,v);
                float d2 = dot(gap,gap);
                if (d2 >= limit) continue;
                float thickness = std::min(dot(gap,a.normal), -dot(gap,b.normal));
                if (thickness > 0 && thickness*thickness > .8f*d2) return true;
            }
        return false;
    }

    static bool crosses(const Triangle& a, const Triangle& b)
    {
        for (int k = 0; k < 3; ++k)
            if (a.hi[k] < b.lo[k] || b.hi[k] < a.lo[k]) return false;
        if (dot(a.normal, b.normal) > -.98f) return false;
        for (auto& u : a.p)
            for (auto& v : b.p)
                if (u == v) return false;

        Vec line = cross(a.normal, b.normal);
        int axis = largest({std::abs(line[0]), std::abs(line[1]), std::abs(line[2])});
        float a0, a1, b0, b1;
        return section(a, b, a.p[0], axis, a0, a1) && section(b, a, a.p[0], axis, b0, b1) &&
            std::min(a1, b1) - std::max(a0, b0) > std::max(a.tolerance, b.tolerance) && pairedCorners(a,b);
    }

    const std::vector<Vec>& vertices;
    const List& point;
    std::vector<Triangle> faces;

    bool retained(const List& fine, const List& coarse, Id offset) const
    {
        // Called only after detecting an intersection. Existing overlaps
        // must not freeze a neighbouring, unrelated simplification.
        Id a = point[coarse[offset]], b = point[coarse[offset+1]], c = point[coarse[offset+2]];
        for (size_t i = 0; i < fine.size(); i += 3)
        {
            Id x = point[fine[i]], y = point[fine[i+1]], z = point[fine[i+2]];
            if ((x == a && y == b && z == c) || (y == a && z == b && x == c) ||
                (z == a && x == b && y == c)) return true;
        }
        return false;
    }

    Bytes marks;
    // Three flags per physical vertex: surviving points, then points incident
    // to a crossing, then their disappearing one-ring neighbours.
    enum { Survives = 1, Conflict = 2, Restore = 4 };

public:
    LayerGuard(const std::vector<Vec>& vertices, const List& point)
        : vertices(vertices), point(point), marks(vertices.size()) {}

    bool accept(const List& fine, const List& coarse, Bytes& locks)
    {
        if (coarse.size() < 6 || coarse.size() >= fine.size()) return true;
        faces.clear();
        Vec low = vertices[coarse[0]], high = low;
        for (Id i = 0; i < coarse.size(); i += 3)
        {
            auto& f = faces.emplace_back();
            f.offset = i;
            for (int j = 0; j < 3; ++j)
                f.p[j] = vertices[coarse[i + j]];
            for (int j = 0; j < 3; ++j)
            {
                f.lo[j] = std::min({f.p[0][j], f.p[1][j], f.p[2][j]});
                f.hi[j] = std::max({f.p[0][j], f.p[1][j], f.p[2][j]});
                low[j] = std::min(low[j], f.lo[j]);
                high[j] = std::max(high[j], f.hi[j]);
            }
            f.normal = cross(sub(f.p[1], f.p[0]), sub(f.p[2], f.p[0]));
            float length = std::sqrt(dot(f.normal, f.normal));
            if (!(length > 0)) { faces.pop_back(); continue; }
            for (float& v : f.normal) v /= length;
            Vec span = sub(f.hi, f.lo);
            f.spanSq = dot(span, span);
            f.tolerance = 1e-5f * std::sqrt(f.spanSq);
        }

        int axis = largest(sub(high, low));
        std::sort(faces.begin(), faces.end(), [axis](const Triangle& a, const Triangle& b)
            { return a.lo[axis] < b.lo[axis]; });
        bool hit = false;
        for (size_t i = 0; i < faces.size(); ++i)
        {
            const Triangle& a = faces[i];
            for (size_t j = i + 1; j < faces.size() && faces[j].lo[axis] <= a.hi[axis]; ++j)
            {
                const Triangle& b = faces[j];
                if (!crosses(a, b)) continue;
                for (Id offset : {a.offset, b.offset})
                {
                    if (retained(fine, coarse, offset)) continue;
                    for (int k = 0; k < 3; ++k)
                        marks[point[coarse[offset + k]]] |= Conflict;
                    hit = true;
                }
            }
        }
        if (!hit) return true;
        for (Id v : coarse) marks[point[v]] |= Survives;
        for (size_t i = 0; i < fine.size(); i += 3)
        {
            Id a = point[fine[i]], b = point[fine[i+1]], c = point[fine[i+2]];
            if ((marks[a] | marks[b] | marks[c]) & Conflict)
            {
                marks[a] |= Restore;
                marks[b] |= Restore;
                marks[c] |= Restore;
            }
        }
        for (Id v : fine)
            if (marks[point[v]] == Restore)
                locks[v] |= meshopt_SimplifyVertex_Lock;
        for (Id v : fine) marks[point[v]] = 0;
        // Always reject a new crossing, even if all its neighbours are
        // already locked. The caller bounds retries and keeps the fine cut.
        return false;
    }
};
}
