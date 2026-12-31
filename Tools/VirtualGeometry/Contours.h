// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#pragma once

#include <algorithm>
#include <array>
#include <cstdint>
#include <vector>
#include <meshoptimizer.h>

namespace xengine_geometry
{
// Track the directed boundary of each proposed local replacement. Allow
// edges to slide along their own physical open contour. A new edge cannot
// bridge separate contours or expose a formerly interior vertex.
struct Contours
{
    using Id = unsigned;
    using Edge = uint64_t;
    std::vector<Id> point;
    std::vector<int> loop;

    int root(int p)
    {
        // -1 marks interior points. All others are in a disjoint set
        // of original connected border vertices.
        if (loop[p] < 0) return -1;
        while (loop[p] != p) { loop[p] = loop[loop[p]]; p = loop[p]; }
        return p;
    }

    void add(std::vector<Edge>& edges, const std::vector<Id>& triangles, int flip) const
    {
        // Two 16-bit local position indices plus one direction bit.
        // Reversing the coarse patch cancels all preserved edges.
        for (size_t i = 0; i < triangles.size(); i += 3)
            for (unsigned j = 0; j < 3; ++j)
            {
                Id a = point[triangles[i + j]], b = point[triangles[i + (j + 1) % 3]];
                if (a != b)
                    edges.push_back((Edge(std::min(a, b)) << 17) | (Edge(std::max(a, b)) << 1) | ((a < b) ^ flip));
            }
    }

    template<typename F> void boundary(std::vector<Edge>& edges, F callback)
    {
        std::sort(edges.begin(), edges.end());
        for (size_t i = 0; i < edges.size();)
        {
            Edge key = edges[i] >> 1;
            int n = 0;
            do { n += (edges[i++] & 1) ? 1 : -1; } while (i < edges.size() && (edges[i] >> 1) == key);
            if (n != 0) callback(int(key >> 16), int(key & 65535));
        }
    }

    Contours(const std::vector<std::array<uint32_t, 4>>& v, const std::vector<Id>& src, const std::vector<unsigned char>& seams)
        : point(v.size()), loop(v.size(), -1)
    {
        // Remap with exact integer positions to match the cooked vertex stream.
        std::vector<Edge> ids;
        for (size_t i = 0; i < v.size(); ++i)
            ids.push_back((Edge(v[i][0]) << 32) | ((v[i][1] & 65535ull) << 16) | i);
        std::sort(ids.begin(), ids.end());
        for (size_t i = 0; i < ids.size();)
        {
            Edge first = ids[i];
            do { point[ids[i] & 65535] = Id(first & 65535); i++; }
            while (i < ids.size() && (ids[i] >> 16) == (first >> 16));
        }
        ids.clear();
        add(ids, src, 0);
        boundary(ids, [&](int a, int b) {
            // An edge that only looks open because the adjacent material
            // (or the next 16-bit address range) is absent cannot slide.
            if (seams[a] && seams[b]) return;
            if (loop[a] < 0) loop[a] = a;
            if (loop[b] < 0) loop[b] = b;
            loop[root(a)] = root(b);
        });
    }

    // Restrict a new boundary edge to the source contour that contains
    // both of its vertices. Keep all wedges locked at a failing position.
    std::vector<Edge> delta;
    std::vector<Id> conflicts;
    bool accept(const std::vector<Id>& detailed, const std::vector<Id>& coarse, std::vector<unsigned char>& locks)
    {
        delta.clear();
        conflicts.clear();
        add(delta, detailed, 0);
        add(delta, coarse, 1);
        boundary(delta, [&](int a, int b) {
            int left = root(a);
            if (left >= 0 && left == root(b)) return;
            conflicts.push_back(a);
            conflicts.push_back(b);
        });
        if (conflicts.empty()) return true;
        std::sort(conflicts.begin(), conflicts.end());
        for (Id id : detailed)
            if (std::binary_search(conflicts.begin(), conflicts.end(), point[id]))
                locks[id] |= meshopt_SimplifyVertex_Lock;
        return false;
    }
};
}
