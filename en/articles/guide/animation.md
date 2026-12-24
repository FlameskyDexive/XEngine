# Animation System

XEngine's animation runtime lives in the `XEngine.Animation` namespace (full type list in [API Reference · XEngine.Animation](xref:XEngine.Animation)); it covers skinned skeletal animation, the Animator state machine, humanoid retargeting, and sprite bone deformation (`Animation2D`).

## Animation Clips and Curves

Animation clips (`.anim` assets) carry curves: position/rotation/scale curves (Euler or quaternion), float and color curves, and event markers. Clips can be inspected and their keyframes edited directly in the Inspector (see the editor manual's "Inspector" chapter).

## Animator State Machine

The `Animator` component drives a state machine (a `.controller` asset):

- **States and transitions**: conditional transitions (float/int/bool/trigger parameters), exit times, transition offsets.
- **Layers and Avatar Masks**: layered overrides (e.g. independent upper-body animation).
- **Blend trees**: 1D / 2D (Freeform, Direct) blending, smoothly transitioning between motions by parameters.

Edit the state machine in the **Animator window** (see the editor manual's "Animator Window" chapter).

## Retargeting and Avatar Masks

Humanoid animation retargets across skeletons through the Avatar and muscle-space definitions: the same set of animation clips can be applied to humanoid characters with different skeletons. Avatar Masks control which humanoid body parts each animation layer affects.

## 2D Skeletal Animation

Sprite bone deformation is provided by `Animation2D` (Bone2D / SpriteSkin): bind bones to a sprite, skin the vertices, then drive the bones with ordinary animation clips. Spine skeletal animation is provided by separate packages (`com.xengine.spine` / `com.xengine.spine38`).

## Programmatic Playback

When animation must be orchestrated dynamically at runtime (clip-level mixing, timing-driven playback), use the programmable playback graph of `XEngine.Playables` — which is also what Timeline is built on (see the "Timeline" chapter).
