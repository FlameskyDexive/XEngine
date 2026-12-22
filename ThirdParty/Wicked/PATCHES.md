# XEngine patches to Wicked (networking)

Baseline for diffing: Anthology tag `v2.8.6` (commit `b3ab895d`), path `Wicked/` — see `UPSTREAM.txt`.
Baseline retrieval note: XEngine renamed the project dirs, so map
`Wicked/Wicked/` → `ThirdParty/Wicked/XEngine.Wicked/`,
`Wicked/Wicked.Tests/` → `ThirdParty/Wicked/XEngine.Wicked.Tests/`,
`Wicked/Wicked.Weaver/` → `ThirdParty/Wicked/XEngine.Wicked.Weaver/`.

## Status

- Vendored at **v2.8.6 verbatim**; only mechanical rename (`Prowl.Wicked.*` → `XEngine.Wicked.*`,
  license header, project dir/csproj renamed).
- Upstream Anthology touched Wicked in **0 commits** between v2.8.6 and v3.3.0 → nothing to sync this round.
- **Not yet wired** into the engine (netcode runtime integration spec exists:
  `docs/superpowers/specs/2026-08-12-netcode-runtime-integration.md`).

## Patch log

No content patches. Verified 2026-08-31 by per-file CRLF-normalized diff against `v2.8.6`
(sample sources differ only by rename lines; all engine sources appear LOCAL-ONLY purely due to
the project directory rename — content identical).
