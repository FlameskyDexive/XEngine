# Changelog

## [0.1.1] - 2026-12-18

- Renamed the package and its API from Cinemachine to Camera Rig (third-party trademark
  hygiene, node IP-C1): package `com.xengine.camerarig`, namespace `XEngine.CameraRig`,
  assembly `XEngine.CameraRig.Runtime`, types `CameraRig*` (`CinemachineBrain` →
  `CameraRigBrain`, `CinemachineVirtualCamera` → `CameraRigVirtualCamera`, `CinemachineFreeLook` →
  `CameraRigFreeLook`, `CinemachineBasicMultiChannelPerlin` → `CameraRigNoise`, …), Add
  Component menu root "Camera Rig/".
- Echo `$type` aliases are registered for every renamed serialized type (assembly-qualified and
  bare full-name forms), so scenes, prefabs and ScriptableObject assets saved with the
  `XEngine.Cinemachine.*` names keep loading in current editors.
- First npm release as `@inxep/camerarig`.

## [0.1.0] - 2026-09-13

- Initial package release: CM2-style camera rig API subset for XEngine — Brain (priority
  selection + eased blends), virtual camera with Transposer/Composer pipeline, FreeLook 3-rig
  orbit camera, and Collider obstacle pull-in (zonezero M6).
