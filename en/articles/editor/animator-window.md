# Animator window

The Animator window is the visual editor for animation state machines: a node-graph canvas arranges an [AnimatorController](xref:XEngine.Animation.AnimatorController)'s states, transitions, and blend trees, and a state/transition selected on the graph shows its details in the shared Inspector. Menu entry: `Window/Animation/Animator`.

## Opening and association

- Selecting a `.controller` asset (AnimatorController) in the Project window makes the window load it automatically;
- The window header has a **Lock** button: when locked it no longer follows selection changes (keeping the current graph while other assets are edited); unlocking restores following;
- The canvas centers on three special nodes by default: **Entry**, **Any State**, and **Exit**; after entering a sub-state machine, an **(Up) parent state machine** return node also appears. A state/transition selected on the graph shows its editing panel in the shared Inspector.

## Left sidebar: Layers and Parameters

The sidebar switches between the **Layers** / **Parameters** tabs; its width is drag-adjustable (80–420px).

**Layers**:

- Lists the controller's animation layers, with add (+ button), rename, and drag-to-reorder;
- Each layer can set a mask (Avatar Mask), weight, and other properties; the layer settings panel is embedded in the sidebar.

**Parameters**:

- Parameters are the inputs that drive state machine transitions and blend trees;
- Four types: **Float / Int / Bool / Trigger**;
- The parameter list supports add, rename, and drag-to-reorder; transition conditions reference these parameters.

## Canvas operations

- **Creating states**: right-click empty canvas space → Create State, choosing **Empty** (an empty state), **From Selected Clip** (created from the currently selected animation clip), or **From New Blend Tree** (creates a blend tree state directly);
- **Sub-state machines**: created via right-click → Create Sub-State Machine; double-click to enter (Drill Into), with the breadcrumb and (Up) node handling the way back; existing states can also be dragged into a sub-state machine;
- **Wiring**: node right-click → Make Transition, then pick the target state (or drag directly between ports); new transitions default to 0.25 seconds in fixed-duration mode; the node context menu also offers **Set as Default** to set the default state, **Edit Blend Tree / Create new BlendTree in State** to edit or create a blend tree, and Copy / Duplicate / Delete;
- **Copy and paste**: graph selections support Copy / Paste (the clipboard copies states and connections as a group);
- **Canvas shortcuts** (Graph Editor group): Ctrl+S save, Delete delete, Ctrl+C/V copy/paste, Ctrl+A select all, F frame selected nodes, Space recenter, Ctrl+G group.

## Inspecting states and transitions

Once selected on the graph, the Inspector shows the corresponding editing panel:

- **State**: Motion (the motion clip, assignable from the asset slot) and the list of outgoing transitions (each shows its target state with Solo / Mute checkboxes);
- **State Behaviours**: the list of behaviours attached to the state, with a picker;
- **Transition**: Duration, Offset, Exit Time (with the Has Exit Time toggle), fixed/proportional duration (Has Fixed Duration), interruption sources (Ordered Interruption), and the list of parameter-comparison conditions; newly created transitions default to a 0.25-second fixed duration;
- The inspection panel can be **pinned**, so switching canvas selections doesn't lose the panel.

## Blend Tree

After creating a blend tree state you enter blend tree editing: the sub-animations of 1D/2D blending are positioned by parameter, and a **parameter preview** numeric field below the canvas — drag the parameter value to preview each sub-animation's weights and blended pose in real time.

## Runtime integration

In Play mode, the window shows an **active state** highlight: the currently playing state, the transition in progress, and actual parameter values are visible in real time; combined with pause (Ctrl+Shift+P) you can debug state machine logic frame by frame.

## Related pages

- State machine runtime and code-driven control: [Animation system](../guide/animation.md)
- Clip authoring happens in the Animation window (`Window/Animation/Animation`)
- Sequencing cutscenes with the timeline: [Timeline window](timeline-window.md)
