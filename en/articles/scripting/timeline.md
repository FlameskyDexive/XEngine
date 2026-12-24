# Timeline

Timeline provides timeline authoring on top of XEngine's programmable playback graph in
`XEngine.Playables` (full type listing in
[API reference · XEngine.Playables](xref:XEngine.Playables)): organize animation, audio, and
custom behavior into a time-scheduled track graph.

## PlayableGraph basics

The playback graph's nodes (Playables) and outputs (PlayableOutputs) can nest and blend, driven
on demand by the engine's frame loop through: prepare → play/pause → destroy. Animation-type
Playable outputs connect to an `Animator`, enabling clip-level dynamic sequencing.

General gameplay does not manipulate the graph directly — author `.timeline` assets instead;
only when writing custom playable behavior (script tracks, custom blending) do you use the
`XEngine.Playables` types directly.

## Tracks and clips

- **Animation tracks**: clip-level sequencing bound to an Animator, with blending and
  overrides.
- **Audio tracks**: played in cooperation with the audio system.
- **Event/custom tracks**: extend behavior through Playables.

## Window workflow

Timeline editing (track binding, clip dragging, previewing and scrubbing) happens in the
**Timeline window** — see the "Timeline window" chapter of the editor manual.

## Working with the Animator and audio

At runtime, animation tracks take over clip blending on the corresponding Animator; audio
tracks are played by the audio system. Both advance uniformly under the graph's evaluation,
keeping timing aligned.
