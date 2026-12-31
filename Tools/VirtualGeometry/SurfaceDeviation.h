// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <vector>

namespace xengine_geometry
{
// Estimate the displacement of surface detail on a simplified patch. Even a
// coplanar collapse can move a painted line or alter a curved highlight.
// Only test triangles sharing a render vertex. This avoids matching opposite
// sheets, unrelated geometry and UV seams merely because positions overlap.
class SurfaceDeviation
{
    using Vec = std::array<float, 3>;
    using Attribute = std::array<float, 5>;
    const std::vector<Vec>& p;
    // Three normal components followed by the primary texture coordinates.
    const std::vector<Attribute>& attr;

    static Vec sub(const Vec& a, const Vec& b) { return {a[0]-b[0], a[1]-b[1], a[2]-b[2]}; }
    static float dot(const Vec& a, const Vec& b) { return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]; }
    static Vec cross(const Vec& a, const Vec& b)
    {
        return {a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0]};
    }

    struct Face
    {
        unsigned a, b, c;
        Vec u, v, normal;
        float area, det, du, dv, eu, ev; // doubled area and UV Jacobian
        int last;
    };
    // Reuse per-mesh scratch and clear just the touched vertex range.
    std::vector<int> head, next;
    std::vector<Face> faces;

    Face make(unsigned a, unsigned b, unsigned c) const
    {
        Vec u = sub(p[b], p[a]), v = sub(p[c], p[a]);
        Vec n = cross(u, v);
        float area = std::sqrt(dot(n, n));
        if (area > 0)
            for (auto& x : n) x /= area;
        float du = attr[b][3]-attr[a][3], dv = attr[b][4]-attr[a][4];
        float eu = attr[c][3]-attr[a][3], ev = attr[c][4]-attr[a][4];
        return {a, b, c, u, v, n, area, du*ev-dv*eu, du, dv, eu, ev, -1};
    }

    // Invert the local UV map. Measuring in its surface basis makes
    // this independent of texel density and chart aspect.
    static float textureDistanceSq(const Face& g, float x, float y)
    {
        float r = (x*g.ev - y*g.eu) / g.det;
        float q = (y*g.du - x*g.dv) / g.det;
        Vec offset;
        for (int k = 0; k < 3; ++k) offset[k] = r*g.u[k] + q*g.v[k];
        return dot(offset, offset);
    }

    Vec normalAt(const Face& f, float a, float b) const
    {
        Vec n;
        for (int k = 0; k < 3; ++k)
        {
            float base = attr[f.a][k];
            n[k] = base + a*(attr[f.b][k] - base) + b*(attr[f.c][k] - base);
        }
        float length = std::sqrt(dot(n, n));
        if (length < .001f) return f.normal;
        for (float& x : n) x /= length;
        return n;
    }

public:
    SurfaceDeviation(const std::vector<Vec>& positions, const std::vector<Attribute>& attributes)
        : p(positions), attr(attributes), head(positions.size(), -1) {}

    float measure(const std::vector<unsigned>& fine, const std::vector<unsigned>& coarse, float geometricError)
    {
        faces.clear();
        next.resize(coarse.size());
        for (size_t i = 0; i < coarse.size(); i += 3)
        {
            faces.push_back(make(coarse[i], coarse[i+1], coarse[i+2]));
            for (size_t j = i; j < i+3; ++j)
            {
                next[j] = head[coarse[j]];
                head[coarse[j]] = int(j);
            }
        }
        double sum = 0, shading = 0, area = 0;
        for (size_t i = 0; i < fine.size(); i += 3)
        {
            const Face f = make(fine[i], fine[i+1], fine[i+2]);
            if (!(f.area > 0)) continue;
            area += f.area;
            // A collapse can preserve the centre of a label but shift its
            // edges. Sample inside each corner as well, away from ambiguous
            // boundaries. Keep the nearest aligned surface for each sample.
            constexpr float samples[4][2] = {
                {1.f/3,1.f/3}, {.0625f,.0625f}, {.875f,.0625f}, {.0625f,.875f}
            };
            struct Match
            {
                float best = std::numeric_limits<float>::infinity();
                float error = 0, normal = 0;
            };
            Match match[4];
            for (unsigned corner : {f.a, f.b, f.c})
            {
                for (int link = head[corner]; link >= 0; link = next[link])
                {
                    Face& g = faces[link / 3];
                    if (g.last == int(i)) continue;
                    g.last = int(i);
                    if (dot(f.normal, g.normal) < .9f) continue;
                    bool chart = std::abs(f.det) >= 1e-14f && std::abs(g.det) >= 1e-14f;
                    if (chart && f.det * g.det < 0) continue;
                    // Use local differences to cancel large pivots and UV tile offsets.
                    Vec h = sub(p[f.a], p[g.a]);
                    float x0 = attr[f.a][3] - attr[g.a][3], y0 = attr[f.a][4] - attr[g.a][4];
                    for (int sample = 0; sample < 4; ++sample)
                    {
                        auto& m = match[sample];
                        float a = samples[sample][0], b = samples[sample][1];
                        Vec d;
                        for (int k = 0; k < 3; ++k) d[k] = h[k] + a*f.u[k] + b*f.v[k];
                        float depth = std::abs(dot(d, g.normal));
                        if (depth > m.best || depth > geometricError * 1.25f + 1e-6f) continue;
                        float s = dot(cross(d, g.v), g.normal) / g.area;
                        float t = dot(cross(g.u, d), g.normal) / g.area;
                        if (s < -.0001f || t < -.0001f || s+t > 1.0001f) continue;
                        float x = x0 + a*f.du + b*f.eu - s*g.du - t*g.eu;
                        float y = y0 + a*f.dv + b*f.ev - s*g.dv - t*g.ev;
                        float sq = chart ? textureDistanceSq(g, x, y) : 0;
                        // Project the difference in shading direction across half
                        // the coarse face's characteristic length. This term is
                        // meaningful even on an untextured mesh.
                        Vec delta = sub(normalAt(f, a, b), normalAt(g, s, t));
                        float direction = .25f * g.area * dot(delta, delta);
                        if (depth < m.best || (depth == m.best && sq + direction < m.error + m.normal))
                        {
                            m.best = depth;
                            m.error = sq;
                            m.normal = direction;
                        }
                    }
                }
            }
            float error = 0, normal = 0;
            for (const auto& m : match)
            {
                error = std::max(error, m.error);
                normal = std::max(normal, m.normal);
            }
            // Cap the displacement at a quarter of the triangle's characteristic
            // length and weight by area. A sliver cannot dominate a whole patch.
            sum += double(f.area) * std::min(error, .0625f*f.area);
            shading += double(f.area) * std::min(normal, .0625f*f.area);
        }
        for (unsigned id : coarse) head[id] = -1;
        if (area == 0) return geometricError;
        // Position error and variation in shading direction are independent
        // contributors. Texture drift is also a lower bound on detail.
        double squared = std::max(sum / area, double(geometricError) * geometricError + shading / area);
        return float(std::sqrt(squared));
    }
};
}
