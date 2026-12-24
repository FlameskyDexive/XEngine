# XUI (XML UI Layer)

XUI (`com.xengine.xui`) is a UI application layer built on top of [XGUI](ui-xgui.md):
screens are written as compact `.xui` XML documents and assembled at runtime into an XGUI
hierarchy; logic and structure are strictly separated, and the whole document can be
validated offline. The typical workflow this layer targets is "a human or AI agent writes
the document, scaffolding generates the bindings, and a controller carries the logic."

## The `.xui` Document Language

A `.xui` file carries only structure, layout, and color—no event handlers, no binding
expressions; all behavior lives in C#, accessing elements through the `id`s declared here.
The document root element is `<XUI version="1">`, which allows exactly four element types:

| Element | Purpose |
|---|---|
| `<Import src="..." as="ui"/>` | Imports templates from another document, referenced as `ui.TemplateName` |
| `<Theme name="dark">` | A named palette; children are `<Color name="..." value="#..."/>`, and `base` can be inherited |
| `<Screen name="Login">` | One Canvas per screen, opened by name; `name` is also the controller type name |
| `<Template name="TitledPanel">` | A reusable subtree whose body contains exactly one root element |

Common `<Screen>` attributes: `reference="1920x1080"` (design resolution; without it no
scaling is applied), `scale-mode="auto|pixel"` (`pixel` aligns to integer physical pixels,
suited to pixel art), `layer="Normal|Fixed|PopUp|Other"` (determines whether the router can
close it), `canvas="overlay|camera|world"`.

## Elements and id Prefixes

The element set covers common controls: `Frame`, `Image`, `RawImage`, `Text`, `VStack`,
`HStack`, `Grid`, `Btn`, `Toggle`, `Slider`, `InputField`, `ScrollList`, `SafeArea`, `Show`,
`Progress`, `TabBar`/`Tab`, plus `<Anim>` transition tags attached to a parent element that
produce no nodes. The child hierarchies assembled by `Slider`, `InputField`, and
`ScrollList` are identical to the XGUI control templates and behave the same.

An `id` is "the seed of a C# property name": the prefix encodes the component type
(`Btn`→`XBtn`, `Text`→`XTxt`), and `XBtnLogin` is scaffolded into the property `BtnLogin`.
Short ids get their prefix auto-completed; ids must be unique within a screen. Common
attributes (`anchor`, `size`, `pos`, `color`, `padding`, `spacing`, `mask`, `sprite`,
`font`, etc.) have strict syntax: in `size="400x_"` the `_` means that axis is left to
layout, booleans accept only `true`/`false`, and colors can be literals, CSS color names,
or theme tokens.

Transitions are written as:

```xml
<Image id="XImgCard" anchor="center" size="400x200" color="accent">
  <Anim on="show" move="0,-120:0,0" fade="0:1" duration="0.25" ease="out-quad"/>
  <Anim on="hide" move=":0,-120" fade=":0" duration="0.15"/>
</Image>
```

## Logic / Rendering Separation

A screen is three files, each with different authors, lifecycles, and reasons to change:

| File | Written by | When rewritten | Carries |
|---|---|---|---|
| `Assets/UI/{feature}/{Name}.xui` | Human or agent | Hand-maintained | Structure, anchors, colors, hierarchy |
| `{Name}View.g.cs` | Scaffolding | Every generation | One strongly typed property per `id` |
| `{Name}.cs` | Human or agent | Never auto-rewritten | Lifecycle, events, business data |

Bindings are **generated real code**, not reflection: behind `View.BtnLogin` is a
`Require<T>()` lookup by id. Rename an id and re-scaffold, and every stale reference becomes
a compile error instead of an untraceable runtime null; the generated files are grep-able,
diff-able, reflection-free, and work as-is under NativeAOT.

Controller lifecycle:

```
OnInitCoreData → (assemble IR → XGUI hierarchy) → OnBuildView
             → OnRegisterEvents (exactly once per controller)
             → OnShow(context) ⇄ OnHide → BeforeUnload
```

Event subscriptions belong in `OnRegisterEvents` (it runs once); putting them in `OnShow`
stacks duplicate handlers on every re-show—the symptom (an action firing N times) usually
appears far away from the cause.

The `Runtime/App` layer also provides `Xui`, `XuiView`, `XuiController`, a router, modals,
and Toast; screens on layers above `PopUp` have their opening and closing managed by the
router according to layer.

## Translation (i18n)

**Source strings are the keys**: `<Text>Sign in</Text>` looks up the entry by `"Sign in"`;
when it is missing, the original text is displayed directly. A project that has never run
the extractor still displays correctly; a language translated to 40% shows 40% translated
text plus 60% original text, rather than a screen full of `MENU_TITLE_1`. Only labels with
display text and the `InputField`'s `placeholder`/`text` are translatable;
`translate="false"` exempts a subtree inheritably, and child nodes can opt back in
individually. Catalogs use the `.po` format; code queries with `Xui.Tr("Saved")`.

## Pixel Art and `.pxl`

`.pxl` is a text-grid pixel sprite language: it describes a small image with character rows
(including UI assets such as two-state nine-slice skins) and is imported by the package's
parser. The package's built-in **Pixel Button** sample shows a two-state nine-slice button
skin written in `.pxl`.

## Validation, Tooling, and Examples

- `Runtime/Core` (IR, parser, lint rules, `.pxl`/`.po` parsing) is pure BCL code: documents
  can be validated offline outside the engine process—syntax errors are caught before the
  editor even opens.
- In-editor MCP tools (`runtime_xui_*`) inspect and operate on screens in a running editor.
- The agent skills `authoring-xui-xml`, `scripting-xui-csharp`, `authoring-xui-pxl`, and
  `run-xui-live` provide step-by-step authoring guidance (see `xengine_capabilities` and
  cli/skills).
- Convert layered design files (PSD) directly into screens: after installing the PSD
  Importer, `xengine-cli xui-from-psd` generates `.xui` following naming conventions
  (`btn_*`/`txt_*`/`input_*`/`img_*`); see [2D Suite](2d-suite.md).
- Package Manager → **XUI** → built-in samples page provides three official samples: Login
  Screen (theme tokens, content-fitting stacks, template reuse), Settings Flow (tabs,
  transitions, controllers, modals, Toast, translation), and Pixel Button (`.pxl` skins).

## Installation

`com.xengine.xui` is an official optional package: click Install when it is listed in the
Package Manager, or declare it directly in `Packages/manifest.json`. It hard-depends on
`com.xengine.xgui`, which is installed along with it (see
[Package Overview](../packages/index.md)).
