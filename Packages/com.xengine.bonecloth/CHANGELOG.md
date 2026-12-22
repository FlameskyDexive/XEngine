# Changelog

## [0.1.1] - 2026-12-18

- Package renamed to Bone Cloth (`com.xengine.bonecloth`): assembly `XEngine.BoneCloth.Runtime`,
  namespace `XEngine.BoneCloth`, component class `BoneCloth` renamed to `BoneClothComponent`
  (namespace collision with the package namespace), Add Component menu entry "Bone Cloth" (was
  "MagicaCloth2/Bone Cloth"). Helper type names (ClothParticle, ClothWindSettings, Cloth*Collider)
  are unchanged.
- Echo `$type` aliases (`XEngine.MagicaCloth2.*` for all seven public types, bare and
  `, XEngine.MagicaCloth2.Runtime`-qualified) keep scenes saved with 0.1.0 loading unchanged.
- First npm release as `@inxep/bonecloth` (successor of `@inxep/magicacloth2`).

## [0.1.0] - 2026-09-13

- Initial package release: minimal bone-cloth port for XEngine (zonezero M11 P0) —
  per-bone verlet chains with tether/distance constraints, sin-noise wind, sphere colliders, and
  world-rotation write-back after the Animator.
- First npm release as `@inxep/magicacloth2`.
