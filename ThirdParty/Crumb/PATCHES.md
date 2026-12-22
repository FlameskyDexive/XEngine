# XEngine patches to Crumb (tokenizer)

Baseline for diffing: Anthology tag `v2.8.6` (commit `b3ab895d`), path `Crumb/` — see `UPSTREAM.txt`.
Retrieve any baseline file with `git show v2.8.6:Crumb/<path>` (the `anthology` remote is wired into this repo).

## Status

- Vendored at **v2.8.6 verbatim**; only mechanical rename applied (`Prowl.Crumb` → `XEngine.Crumb`,
  license header "Prowl Game Engine" → "XEngine Game Engine"), csproj/sln renamed to `XEngine.*`.
- Upstream Anthology touched Crumb in **0 commits** between v2.8.6 and v3.3.0 → nothing to sync this round.
- **Not referenced** by any engine project (tokenizer kept vendored for tooling use).

## Patch log

No content patches. Verified 2026-08-31 by per-file CRLF-normalized diff against `v2.8.6`
(all source files differ only by the 4 rename lines).
