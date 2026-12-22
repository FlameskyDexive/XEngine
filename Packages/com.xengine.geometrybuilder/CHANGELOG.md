# Changelog

## [0.1.1] - 2026-12-18

- Package renamed to Geometry Builder (`com.xengine.geometrybuilder`): assembly
  `XEngine.GeometryBuilder.Runtime`, namespace `XEngine.GeometryBuilder`, component
  `GeometryBuilderMesh` (was `ProBuilderMesh`), enum `GeometryBuilderShape` (was
  `ProBuilderShape`). Add Component menu entry is now "Geometry Builder / Geometry Builder Mesh".
- Echo `$type` aliases (`XEngine.ProBuilder.ProBuilderMesh` / `...ProBuilderShape`, bare and
  `, XEngine.ProBuilder.Runtime`-qualified) keep scenes saved with 0.1.0 loading unchanged.
- First npm release as `@inxep/geometrybuilder` (successor of `@inxep/probuilder`).

## [0.1.0] - 2026-09-13

- Initial package release: minimal procedural-geometry authoring for XEngine in the style of
  classic mesh-builder tools — parametric shapes (grid plane / cube / stairs / ramp) as engine
  meshes with automatic MeshRenderer + static MeshCollider wiring (zonezero M5 arena).
- First npm release as `@inxep/probuilder`.
