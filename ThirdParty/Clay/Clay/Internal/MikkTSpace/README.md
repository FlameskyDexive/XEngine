# MikkTSpace managed reference port

Source: rds1983/MikkTSpaceSharp at b8e44530659f5e98b45eedb3ddd225d759776e68.
Original C: mmikk/MikkTSpace at 3e895b49d05ea07e4c2133156cfa94369e19e409.
Both use the zlib license. The unchanged notices are in LICENSE-port and
LICENSE-original. This is an altered source distribution.

XEngine changes the namespace/accessibility, makes the hash-cell count constant,
checks allocation expressions, and guards recursive entry against unrecoverable
stack overflow. CRuntime is replaced with checked, invocation-owned scratch:
normal frees release immediately and scope disposal releases leftovers after
exceptions. Thread-local scopes nest and calls on independent threads are isolated.
Only TangentSpaceGenerator invokes the internal algorithm with validated triangle
streams. Native scratch is bounded by the input and has no persistent mesh cache.

The algorithm and float precision are retained. Tests compare **per-corner**
outputs with independently compiled original C, including degenerate and mirrored
cases. The original implementation is only a test oracle, never a runtime DLL.

Do not use the upstream README's per-vertex last-write example: shared vertices
with conflicting tangent directions or handedness must split, preserving every
other attribute. Clay uses cross(N,T)*W; XEngine adapts W for cross(T,N)*W at bake.
