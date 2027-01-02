// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#include "LayerGuard.h"

#include <cstdio>
#include <numeric>
#include <stdexcept>

namespace
{
using Vec = std::array<float, 3>;
using List = std::vector<unsigned>;
using Bytes = std::vector<unsigned char>;

void require(bool value, const char* detail)
{
    if (!value) throw std::runtime_error(detail);
}

// The reverse layer follows a shallow ridge. Collapsing the crest on the
// front alone would let the reverse layer protrude through the flat patch.
void checkShell(float scale, Vec offset)
{
    std::vector<Vec> p;
    for (float depth : {0.f, -.02f})
    {
        for (Vec v : { Vec{-1,-1,depth}, Vec{1,-1,depth}, Vec{1,1,depth}, Vec{-1,1,depth},
            Vec{0,0,depth+.08f} })
        {
            for (int i = 0; i < 3; ++i) v[i] = v[i]*scale+offset[i];
            p.push_back(v);
        }
    }
    List ids(p.size());
    std::iota(ids.begin(),ids.end(),0u);
    List fine = { 0,1,4, 1,2,4, 2,3,4, 3,0,4, 6,5,9, 7,6,9, 8,7,9, 5,8,9 };
    List crossed = { 0,1,2, 2,3,0, 6,5,9, 7,6,9, 8,7,9, 5,8,9 };
    List flat = { 0,1,2, 2,3,0, 7,6,5, 5,8,7 };
    Bytes locks(p.size());
    xengine_geometry::LayerGuard guard(p, ids);
    require(!guard.accept(fine, crossed, locks), "Missed a new thin shell crossing");
    for (unsigned i = 0; i < locks.size(); ++i)
        require(locks[i] == (i == 4 ? meshopt_SimplifyVertex_Lock : 0), "Imprecise retry constraint");
    require(!guard.accept(fine, crossed, locks), "An unchanged failed retry was accepted");
    locks.assign(locks.size(),0);
    require(guard.accept(fine, flat, locks), "A safe paired collapse was rejected");
    require(guard.accept(fine, fine, locks), "The source geometry was rejected");

    // A crossing present before this trial is not caused by a new collapse.
    List inherited = crossed;
    inherited.insert(inherited.end(), {1,4,2});
    require(guard.accept(inherited, crossed, locks), "An existing overlap forced a retry");
    require(std::all_of(locks.begin(),locks.end(),[](unsigned char x) { return x == 0; }),
        "Per-patch marks leaked between trials");

    // Swapping winding on the second sheet removes the opposing pair.
    for (size_t i = 6; i < crossed.size(); i += 3) std::swap(crossed[i],crossed[i+1]);
    require(guard.accept(fine, crossed, locks), "Unrelated surfaces forced a retry");
}
}

int main()
{
    try
    {
        checkShell(1.f, {});
        checkShell(.001f, {});
        checkShell(32.f, {1024,2048,-4096});
        std::puts("Layer ordering, unchanged patches and independent scales passed");
        return 0;
    }
    catch (const std::exception& e)
    {
        std::fprintf(stderr, "%s\n",e.what());
        return 1;
    }
}
