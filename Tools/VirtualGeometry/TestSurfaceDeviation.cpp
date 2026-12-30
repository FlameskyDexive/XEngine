// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#include "SurfaceDeviation.h"
#include <cmath>
#include <cstdio>
#include <stdexcept>

namespace
{
using Point = std::array<float, 3>;
using Attribute = std::array<float, 5>;
using Faces = std::vector<unsigned>;

void require(bool ok, const char* message)
{
    if (!ok) throw std::runtime_error(message);
}
}

int main()
{
    try
    {
        // A flat rectangle with a painted label. Removing the central vertex
        // has zero position cost, but can move text horizontally.
        std::vector<Point> p = {{0,0,0}, {2,0,0}, {2,2,0}, {0,2,0}, {1,1,0}};
        std::vector<Attribute> uv;
        for (auto v : p) uv.push_back({0,0,1,v[0]/2,v[1]/2});
        Faces fine = {0,1,4, 1,2,4, 2,3,4, 3,0,4};
        Faces coarse = {0,1,2, 2,3,0};
        xengine_geometry::SurfaceDeviation metric(p, uv);
        require(metric.measure(fine, coarse, 0) < 1e-6f, "An affine chart moved");
        // No positional changes. Losing an interpolated normal still moves a highlight.
        uv[4][0] = .12f;
        uv[4][2] = std::sqrt(1.f - .12f*.12f);
        float tilt = metric.measure(fine, coarse, 0);
        require(tilt > .1f && tilt < .11f, "Missed shading direction change");
        require(metric.measure(fine, fine, 0) < 1e-6f, "Unchanged normals moved");
        float combined = metric.measure(fine, coarse, .15f);
        require(std::abs(combined - std::hypot(.15f, tilt)) < 1e-6f, "Lost geometric error");
        auto textured = uv;
        for (auto& a : uv) a[3] = a[4] = 0;
        require(std::abs(metric.measure(fine, coarse, 0) - tilt) < 1e-6f, "Missing normal cost without UVs");
        for (auto& v : p) { v[0] *= 2; v[1] *= 2; }
        require(std::abs(metric.measure(fine, coarse, 0) - 2*tilt) < 1e-5f, "Incorrect normal error units");
        for (auto& v : p) { v[0] /= 2; v[1] /= 2; }
        uv = textured;
        uv[4][0] = 0;
        uv[4][2] = 1;
        uv[4][3] += .0625f;
        float drift = metric.measure(fine, coarse, 0);
        require(std::abs(drift - .109375f) < 1e-6f, "Missed projected motion on a flat surface");
        require(metric.measure(fine, fine, 0) < 1e-6f, "Unchanged triangles must be stable");
        require(metric.measure(fine, coarse, 0) == drift, "Stale adjacency between partitions");
        // Chart density and tile offsets do not change the physical drift.
        for (auto& a : uv)
        {
            a[3] = a[3]*4 - 17;
            a[4] = a[4]*4 + 33;
        }
        require(std::abs(metric.measure(fine, coarse, 0) - drift) < 1e-5f, "Wrong texture scale");
        // The chart can be narrow, sheared, or mirrored without moving its painted features.
        for (auto& a : uv)
        {
            a[3] = a[3] * .125f + a[4] * .25f;
            a[4] *= -4;
        }
        require(std::abs(metric.measure(fine, coarse, 0) - drift) < 1e-5f, "Chart aspect changed model units");
        for (auto& a : uv)
        {
            float u = a[3];
            a[3] = -a[4];
            a[4] = u;
        }
        require(std::abs(metric.measure(fine, coarse, 0) - drift) < 1e-5f, "Chart rotation changed model units");
        for (auto& v : p) { v[0] *= 3; v[1] *= 3; }
        require(std::abs(metric.measure(fine, coarse, 0) - drift*3) < 1e-5f, "Wrong model scale");
        require(metric.measure(fine, {2,1,0, 0,3,2}, 0) == 0, "Matched a back face");
        require(metric.measure(fine, {0,0,1}, 0) == 0, "Matched a degenerate patch");
        for (int i = 0; i < 4; ++i)
        {
            p.push_back(p[i]);
            uv.push_back(uv[i]);
        }
        xengine_geometry::SurfaceDeviation charts(p, uv);
        require(charts.measure(fine, {5,6,7, 7,8,5}, 0) == 0, "Crossed an unrelated sheet");
        for (auto& a : uv) a[4] = 0;
        require(charts.measure(fine, coarse, 0) == 0, "Collapsed UV chart");
        std::puts("PASS interpolated normals, texture drift, affine and degenerate charts, scale, seams and repeated measurements");
        return 0;
    }
    catch (const std::exception& e)
    {
        std::fprintf(stderr, "%s\n", e.what());
        return 1;
    }
}
