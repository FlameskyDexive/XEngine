# Input System

Input has two layers: the **platform layer** (`XEngine.Runtime.InputManagement`, built
into the engine) abstracts keyboard/mouse, gamepads, touch, and text input behind a
unified interface; the **action layer** is provided by the `com.xengine.inputsystem`
package (InputActionAsset, multiple action maps, control schemes, interactive rebinding).
The two layers can be used independently or together.

## Platform Layer: the Input Facade

[Input](xref:XEngine.Runtime.Input) is a static facade that polls the current platform
state directly:

- Keyboard: `GetKey` / `GetKeyDown` / `GetKeyUp`; text input uses `InputString` /
  `GetPressedChar` (IME composition text is managed via `TextInputState` and
  `SetTextInputEnabled`, with soft keyboard types and secure input options).
- Mouse: `GetMouseButton(Down/Up)`, `MousePosition`, `MouseDelta`, `MouseWheelDelta`;
  delta values remain available while the cursor is locked.
- Gamepads: `GetGamepadButton(Down/Up)(gamepadIndex, button)`, multiple pads distinguished
  by index.
- Touch: `HasTouchSupport` / `TouchCount` / `GetTouch(i)`; touch history sampling
  (`GetTouchHistory`) provides trajectory data for gesture recognition.
- Event-style callbacks: `OnKeyEvent`, `OnMouseEvent`, `OnTextInput`.
- `Clipboard` reads and writes the clipboard.

### Handler Stack

Platform backends implement `IInputHandler` and push onto the `Input.PushHandler` stack:
UI overlays, pause menus, and input fields can temporarily push their own handler to
intercept input and call `PopHandler` to restore after closing; XGUI's
[EventSystem](ui-xgui.md) also consumes input from this chain. `InputInjector` supports
programmatic injection of input events; `InputReplay` records input streams as replayable
data (the infrastructure for automated tests and demo modes).

## Action Layer: InputAction

The engine Runtime ships a lightweight action abstraction
([InputAction](xref:XEngine.Runtime.InputAction) /
[InputActionMap](xref:XEngine.Runtime.InputActionMap) /
[InputBinding](xref:XEngine.Runtime.InputBinding)):

```csharp
var jump = new InputAction("Jump", InputActionType.Button);
jump.AddBinding(KeyCode.Space);
jump.AddBinding(GamepadButton.A);
jump.Performed += ctx => DoJump();
jump.Enable();

// Polling: pressed this frame only
if (jump.WasPressedThisFrame()) ...
```

Key points:

- Three event phases: `Started` / `Performed` / `Canceled`; `ReadValue<T>()` also reads
  axis-type values (InputActionType.Value/Axis).
- Bindings can attach keyboard keys, mouse buttons, gamepad buttons, or **composite
  bindings** (`InputCompositeBinding`, e.g. a WASD combination for 2D vectors); the
  interaction style is configured via `InputInteractionType`: `Default`, `Press`,
  `Release`, `Hold` (long press), `MultiTap` (rapid taps), `PressAndRelease`.
- Actions are grouped by `InputActionMap` ("Player"/"UI"), enabled and disabled as a whole
  group at runtime.

## The Input System Package

`com.xengine.inputsystem` productizes the action layer into an asset workflow (optional
install; see [Package Overview](../packages/index.md)):

- **InputActionAsset**: a single asset of multiple action maps + control schemes
  (distinguishing keyboard/mouse, gamepad, touch), managed visually in the editor.
- **Import `.inputactions` JSON**: imports action map files in that JSON format directly,
  translating existing action configurations in.
- **The PlayerInput component**: attaches to a player object, specifying the asset and
  default action map, automatically enabling and routing events; `FindAction(name)`
  queries actions, `SwitchCurrentActionMap(map)` switches action maps.
- **Interactive rebinding**: at runtime, listens for the next pressed key to complete a
  rebind (the key remapping UI); overrides persist as JSON.
- **The `.triggered` polling extension**: a syntactic-sugar-style polling interface on
  actions.

## Cross-Platform Differences

| Input | Desktop | Mobile/HarmonyOS | Web |
|---|---|---|---|
| Keyboard/mouse | Fully supported | Supported when peripherals are available | Bridged to browser events |
| Touch | Device-dependent | First-class citizen (with touch history) | Gestures supported |
| Gamepad | Plug and play | Platform gamepad APIs | Depends on browser APIs |
| IME text | System input method | Soft keyboard type selection | Browser IME events |

Mobile text input works with the XGUI `InputField`: the soft keyboard type is selected
when an input field gains focus, and the soft keyboard restarts on focus changes (see
[XGUI](ui-xgui.md)).

## Practical Advice

- Use the action layer for gameplay checks (`WasPressedThisFrame` / `Performed`); do not
  scatter `GetKey` hardcoding through Update—remapping keys or swapping controllers then
  costs the least.
- Push a handler to intercept input when UI opens, instead of checking `if (!uiOpen)`
  everywhere.
- Record a stretch of real input for regression tests: `InputReplay` playback + frame
  consistency assertions.
