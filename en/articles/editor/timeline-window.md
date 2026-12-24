# Timeline window

The Timeline window is a Director-style cutscene sequencing tool: it organizes animation, audio, cameras, particles, activation states, and signals along a time axis into a timeline asset driven by a [PlayableDirector](../scripting/timeline.md). Menu entry: `Window/Animation/Timeline` (provided by the `com.xengine.timeline` package).

## Opening and association

- Selecting an object in the scene that has a PlayableDirector component makes the window load the timeline asset it references;
- You can also select a Timeline asset directly to open it for editing;
- With nothing selected, an empty-state hint is shown.

## Window layout

```
┌──────────┬────────────────────────────────────┐
│ Tracks   │  Time ruler (draggable playhead)   │
│ (headers)├────────────────────────────────────┤
│ Animation│  ▂▂▂▂▂    Clip blocks (move/trim)  │
│ Audio    │        ▂▂▂▂▂▂▂                     │
│ Camera   │  ◆ Signal diamond                  │
├──────────┴────────────────────────────────────┤
│ Bottom inspector: selected track/clip fields  │
└───────────────────────────────────────────────┘
```

- **Left track headers**: track type color bar, type label, name, and bound target name;
- **Right time area**: the time ruler plus each track's clip blocks; the ruler supports **dragging the playhead** to preview (scrub);
- **Bottom inspector bar**: shows the selected track/clip's type, name, binding, and start/end times and other fields.

## Track types

Right-click the track area (or use the track header menu) to add tracks:

| Track | Purpose |
|---|---|
| **Animation** | Animation clip track: drives the object's Transform/property animation, supports multiple clips |
| **Audio** | Audio track: plays audio clips at time points |
| **Activation** | Activation track: toggles an object's active state over intervals |
| **Camera** | Camera track: switches the rendering camera over intervals (there is also a camera Shot track for framing) |
| **Particle** | Particle track: plays particle systems over intervals |
| **Signal** | Signal track: places signal markers that fire events when playback reaches them |

Each track header has a **Bind Selection** button — select the target object in the Hierarchy first, then click it to bind that object as the track's driven target.

## Clip operations

- **Move**: drag a clip block horizontally to change its start time;
- **Trim**: drag the clip block's left/right edges to adjust its start/end;
- **Blend**: overlap adjacent clip blocks partially to form a transition blend;
- With a clip selected, the bottom inspector bar lets you type start/end times, duration, and other values directly;
- Drag operations record Undo automatically.

## Preview and playback

- Dragging the ruler playhead previews the composed picture at the current time instantly;
- The tool strip's **Play** button plays the whole timeline from the playhead position, with the current time shown alongside (such as `1.75s`);
- In Play mode the scene's PlayableDirector drives it for real, and the window stays in sync with the running state.

## Typical workflow

1. Create an object with a PlayableDirector in the scene and create a new Timeline asset;
2. Add an Animation track → Bind Selection to bind the main character → pose the start and end frames and record keyframes;
3. Layer a Camera track to switch shots, an Audio track for music, and a Signal track for buried events;
4. Drag the playhead to fine-tune clip boundaries and blend regions, then Play to preview the whole sequence.

## Related pages

- PlayableDirector and custom Playables: [Timeline and Playables](../scripting/timeline.md)
- Keyframe animation basics: [Animation system](../guide/animation.md)
- State machine logic sequencing: [Animator window](animator-window.md)
