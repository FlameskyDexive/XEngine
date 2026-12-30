// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

// Host-only, little endian. Invoked by BatchGeometryHierarchyBuilder once for an
// import session. Keep the same compact vertices in every cluster representation.
#include <meshoptimizer.h>
#define CLUSTERLOD_IMPLEMENTATION
#include <clusterlod.h>
#include <algorithm>
#include <array>
#include <cfloat>
#include <cstring>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <stdexcept>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace
{
using Bytes = std::vector<unsigned char>;
using Packed = std::array<uint32_t, 4>;
using Triple = std::array<float, 3>;
using Attr = std::array<float, 5>;

void check(bool ok)
{
    if (!ok) throw std::runtime_error("Malformed cluster input or inconsistent simplification");
}

template<class T> void read(T* ptr, size_t count)
{
    check(fread(ptr, sizeof(T), count, stdin) == count);
}

template<class T> void append(Bytes& out, const T& data)
{
    size_t at = out.size();
    out.resize(at + sizeof(T));
    memcpy(out.data() + at, &data, sizeof(T));
}

struct Tile
{
    Triple center;
    float radius, count;
    int refined;
    std::vector<uint16_t> indices;
};

struct Region
{
    clodBounds bound;
    int depth;
    std::vector<Tile> tiles;
};

void writeRegion(Bytes& out, const Region& g)
{
    check(!g.tiles.empty());
    uint32_t count = 0;
    for (auto& t : g.tiles) count += uint32_t(t.indices.size());
    append(out, count);
    append(out, uint32_t(g.tiles.size()));
    append(out, g.bound.error);
    append(out, g.bound.center);
    append(out, g.bound.radius);
    append(out, g.depth);
    for (auto& t : g.tiles)
    {
        append(out, t.center);
        append(out, t.radius);
        append(out, t.count);
    }
    for (auto& t : g.tiles) append(out, t.refined);
    for (auto& t : g.tiles)
    {
        auto p = reinterpret_cast<const unsigned char*>(t.indices.data());
        out.insert(out.end(), p, p + t.indices.size() * sizeof(uint16_t));
    }
}

void bake(unsigned int nv)
{
    unsigned int ni;
    Triple low, extent;
    float rootError;
    read(&ni, 1);
    read(&rootError, 1);
    read(&low, 1);
    read(&extent, 1);
    check(nv <= 65536 && ni >= 3 && ni <= (1u << 25) && ni % 3 == 0);
    check(std::isfinite(rootError) && rootError > 0);
    std::vector<Packed> packed(nv);
    std::vector<uint32_t> indices(ni);
    Bytes locked(nv);
    read(packed.data(), nv);
    read(indices.data(), ni);
    read(locked.data(), nv);
    for (uint32_t i : indices) check(i < nv);

    std::vector<Triple> positions(nv);
    std::vector<Attr> attributes(nv);
    for (unsigned int i = 0; i < nv; ++i)
    {
        const Packed& src = packed[i];
        for (int a = 0; a < 3; ++a)
        {
            unsigned int v = (src[a / 2] >> ((a & 1) * 16)) & 65535;
            positions[i][a] = low[a] + extent[a] * (v / 65535.f);
            attributes[i][a] = float((src[3] >> (10 * a)) & 1023) * (2.f / 1023.f) - 1.f;
            check(std::isfinite(positions[i][a]));
        }
        attributes[i][3] = meshopt_dequantizeHalf(uint16_t(src[2]));
        attributes[i][4] = meshopt_dequantizeHalf(uint16_t(src[2] >> 16));
        check(std::isfinite(attributes[i][3]) && std::isfinite(attributes[i][4]));
        locked[i] = locked[i] ? meshopt_SimplifyVertex_Lock : 0;
    }

    const float weights[] = {0.16f, 0.16f, 0.16f, 0.15f, 0.15f};
    clodMesh mesh = {};
    mesh.indices = indices.data();
    mesh.index_count = ni;
    mesh.vertex_count = nv;
    mesh.vertex_positions = positions[0].data();
    mesh.vertex_positions_stride = sizeof(Triple);
    mesh.vertex_attributes = attributes[0].data();
    mesh.vertex_attributes_stride = sizeof(Attr);
    mesh.vertex_lock = locked.data();
    mesh.attribute_weights = weights;
    mesh.attribute_count = 5;
    // Use the combined error metric even if a texture chart is split at
    // every face. Shared part boundaries stay locked independently.
    clodConfig cfg = clodDefaultConfig(128);
    cfg.partition_size = 6;
    cfg.simplify_preserve_folds = true;
    cfg.simplify_error_clamped = false;
    cfg.simplify_fallback_sloppy = false;
    cfg.simplify_error_merge_previous = 1.06f;
    cfg.optimize_bounds = true;
    std::vector<Region> nodes;
    Region root = {};
    root.bound.error = FLT_MAX;

    // Kept groups are emitted child first. Above the maximum resident error,
    // retain exactly the frontier at the limit. A discarded tile cannot
    // suppress its descendants, even for a group with several parents.
    clodBuild(cfg, mesh, [&](clodGroup group, const clodCluster* clusters, size_t count) {
        bool terminal = group.simplified.error > rootError;
        int id = terminal ? -2 : int(nodes.size());
        if (!terminal) nodes.push_back({group.simplified, group.depth, {}});
        Region& destination = terminal ? root : nodes.back();
        destination.depth = std::max(destination.depth, group.depth);
        for (size_t i = 0; i < count; ++i)
        {
            const auto& c = clusters[i];
            if (c.refined == -2) { check(terminal); continue; }
            check(c.index_count && c.index_count <= 384 && c.index_count % 3 == 0);
            auto& t = destination.tiles.emplace_back();
            std::copy(c.bounds.center, c.bounds.center + 3, t.center.begin());
            t.radius = c.bounds.radius;
            t.count = float(c.index_count);
            t.refined = c.refined;
            t.indices.assign(c.indices, c.indices + c.index_count);
        }
        return id;
    });
    check(!root.tiles.empty());
    // Terminal frontiers may contain many thousands of triangles. The
    // meshlet bounds routine is limited to a single small meshlet.
    float radius2 = 0.f;
    for (int axis = 0; axis < 3; ++axis)
    {
        root.bound.center[axis] = low[axis] + extent[axis] * .5f;
        radius2 += extent[axis] * extent[axis] * .25f;
    }
    root.bound.radius = std::sqrt(radius2);

    Bytes out;
    append(out, uint32_t(nodes.size() + 1));
    for (auto& region : nodes) writeRegion(out, region);
    writeRegion(out, root);
    uint32_t bytes = uint32_t(out.size());
    check(bytes == out.size() && fwrite(&bytes, sizeof(bytes), 1, stdout) == 1);
    check(fwrite(out.data(), 1, bytes, stdout) == bytes && fflush(stdout) == 0);
}
}

int main()
{
#ifdef _WIN32
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);
#endif
    try
    {
        static_assert(sizeof(int) == 4 && sizeof(float) == 4);
        for (;;)
        {
            unsigned int nv;
            read(&nv, 1);
            if (nv == 0) break;
            bake(nv);
        }
        return 0;
    }
    catch (const std::exception& error)
    {
        fprintf(stderr, "xengine-clusters: %s\n", error.what());
        return 1;
    }
}
