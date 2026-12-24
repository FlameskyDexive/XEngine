# NodePlay behavior graphs

NodePlay is the official optional package `com.xengine.nodeplay`: a visual behavior-graph
suite — **reactive behavior trees**, **hierarchical state machines**, and **multi-character
dialogue trees** — sharing one node-graph core (blackboard, tasks, subgraph nesting, runtime
debug visualization). Graph assets (`.nodeplay`) are Echo text, directly diffable and
text-editable (namespace `XEngine.NodePlay`, full type listing in
[Package docs · NodePlay](../packages/gameplay-tools.md)).

## Installation and getting started

1. Package Manager → NodePlay → Install (or add `com.xengine.nodeplay` to
   `Packages/manifest.json`).
2. Create a `.nodeplay` asset via **Assets → Create → NodePlay →** Behaviour Tree / State
   Machine / Dialogue Tree.
3. Double-click the asset to open the graph editor: toolbar **+ Node** (category/favorites/
   preferred-node browser), **Wizard** (scaffolds new tasks), and the **Live** toggle (four-color
   back-tinting of node states on the running Runner).
4. Attach `NPRunner` to a scene object (use `NPBehaviourTreeOwner` for behavior trees) and call
   `StartBehaviour()` to start the graph.

The package ships with sample graphs (a reactive-chase behavior tree, a door state machine, and
a multi-character dialogue); import them from the Package Manager's built-in samples into the
project's `Assets/` to open and study them directly.

## The three graph types

| Module | Asset/base classes | Highlights |
|---|---|---|
| Behavior tree | `NPBehaviourTreeAsset` (BT node family) | Dynamic reactive rescans, Parallel policies, utility-first PrioritySelector, decorators for condition gates/interrupts/guards/filters/iterators, SubTree nesting |
| State machine | `NPFSMAsset` (FSM node family) | Three transition invocation modes (including Stacked push/pop restore), AnyState, OnEnter/Update/Exit pseudo-states, concurrent subgraphs, nested FSM/BT/dialogue |
| Dialogue tree | `NPDialogueAsset` (DT node family) | Request events decouple any UI (AutoPump auto-advances without UI), blackboard interpolation `[var]`, SELF actor, SubDialogue |

## Blackboard and parameters

- **Three scope levels**: graph-local → GameObject Runner → global blackboard; reference with
  the `Scope/var` slash syntax.
- **Three parameter states**: inline value, bound blackboard variable, or dynamic self-built
  (`NPParameter`).
- **Scene data binding**: `Type.Member` syntax binds node parameters two-way to fields/properties
  of scene components; a built-in type conversion table is extendable via registration.
- Renaming a variable **cascades** to all parameter bindings, so renames never break links.

## Extending with tasks

About 40 built-in task nodes cover seven categories: Transform / GameObject / Blackboard /
Time / Math / Debug / Flow. Scaffold custom tasks into `Assets/Scripts/NodePlay/` in one click
with the **Task Wizard**; after compiling they appear in the node browser. Frequently used types
can be pinned to the top in the NodePlay page of Project Settings.

## Running and debugging

- `NPRunner` drives graph evaluation; with the editor's **Live** toggle on, running node states
  are back-tinted onto the graph in four colors, so you can watch execution paths without
  interrupting anything.
- Graph events output through `NPEvents` and the in-graph console (`NPGraphConsole`), handy for
  tracking down task failures and blackboard values in Play mode.
- Graphs are plain text: have an AI agent inspect and modify them offline with `xengine-cli`'s
  `nodeplay_graph_inspect / _patch / _compile` (with drift guards and an operation journal;
  compile is validation-only and writes nothing to disk), or open the editor window directly in
  `--serve` live mode — see [xengine-cli & MCP](../getting-started/cli-and-mcp.md).

## Behavior graphs vs C# scripts

Behavior graphs suit decision and flow logic that designers tweak frequently (AI, level events,
dialogue flows); C# scripts (see [C# scripting & hot reload](csharp.md)) suit performance-
sensitive and algorithmic logic. The two mix freely: node tasks are ordinary `MonoBehaviour`
project code, and the blackboard can bind to any scene component.

## Dependencies and platforms

NodePlay is a pure runtime package with no dependency on optional native libraries; it supports
desktop and mobile player targets. Graph assets are collected by the normal AssetBundle packing
rules (see [AssetBundle & build collection](../guide/assetbundles.md)), and scene components
bound to the blackboard serialize as ordinary components.
