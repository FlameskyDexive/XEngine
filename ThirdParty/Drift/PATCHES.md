# XEngine patches to Drift (2D physics)

Baseline for diffing: Anthology tag `v2.8.6` (commit `b3ab895d`), path `Drift/` — see `UPSTREAM.txt`.
Retrieve any baseline file with `git show v2.8.6:Drift/<path>`.

## Status

- Vendored at **v2.8.6 verbatim**; only mechanical rename applied (`Prowl.Drift` → `XEngine.Drift`,
  license header), sln renamed to `XEngine.Drift.sln`.
- Upstream Anthology touched Drift in **0 commits** between v2.8.6 and v3.3.0 → nothing to sync this round.
- **Not referenced** by engine projects — XEngine 2D physics uses the vendored [Box2D.NET](../Box2D.NET/PATCHES.md) kernel.
  Drift stays vendored as a reference implementation.

## Patch log

No content patches. Verified 2026-08-31 by per-file CRLF-normalized diff against `v2.8.6`
(all source files differ only by rename lines).
