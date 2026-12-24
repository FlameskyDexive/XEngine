// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Programmatic input injection for automated playtests / agent-driven QA (runtime_eval,
/// headless runs). Held keys/buttons are OR-composed into the <see cref="Input"/> facade reads,
/// so gameplay actions cannot distinguish an injected press from a physical one. Zero cost when
/// nothing is injected (empty-set checks). Not persisted across scene loads by design.
/// </summary>
public static class InputInjector
{
    private static readonly HashSet<KeyCode> _held = [];
    private static readonly HashSet<KeyCode> _pressedThisFrame = [];
    private static readonly HashSet<KeyCode> _releasedThisFrame = [];
    private static readonly HashSet<KeyCode> _pendingTaps = [];
    private static readonly HashSet<KeyCode> _activeTaps = [];

    /// <summary>Queues a one-sample hold for UI events occurring after input sampling.</summary>
    public static void Tap(KeyCode key) => _pendingTaps.Add(key);
    private static readonly HashSet<int> _mouseHeld = [];
    private static readonly HashSet<int> _mousePressedThisFrame = [];
    private static readonly HashSet<int> _mouseReleasedThisFrame = [];
    private static readonly HashSet<(int Index, GamepadButton Button)> _gamepadHeld = [];
    private static readonly HashSet<(int Index, GamepadButton Button)> _gamepadPressedThisFrame = [];
    private static readonly HashSet<(int Index, GamepadButton Button)> _gamepadReleasedThisFrame = [];
    private static readonly Dictionary<(int Index, int Axis), Float2> _gamepadAxes = [];
    private static readonly Dictionary<(int Index, int Trigger), float> _gamepadTriggers = [];
    private static Int2 _mousePosition;
    private static Int2 _previousMousePosition;
    private static bool _hasMousePosition;
    private static readonly HashSet<KeyCode> _queuedPresses = [];
    private static readonly HashSet<KeyCode> _queuedReleases = [];
    private static readonly HashSet<KeyCode> _queuedTaps = [];
    private static readonly HashSet<(int Button, bool Down)> _queuedMouse = [];
    private static readonly HashSet<(int Index, GamepadButton Button, bool Down)> _queuedGamepadButtons = [];
    private static readonly Dictionary<(int Index, int Axis), Float2> _queuedGamepadAxes = [];
    private static readonly Dictionary<(int Index, int Trigger), float> _queuedGamepadTriggers = [];
    private static Int2? _queuedMousePosition;

    // Editor chrome and gameplay share the Input facade. A playtest may leave a
    // pointer or button held across requests, even while the client is idle.
    private static bool VisibleToInput => !Application.IsEditor || Application.IsGameplayExecuting;

    internal static bool HasAny => VisibleToInput && (_held.Count > 0 || _pressedThisFrame.Count > 0 ||
                                   _releasedThisFrame.Count > 0 || _mouseHeld.Count > 0 ||
                                   _mousePressedThisFrame.Count > 0 || _mouseReleasedThisFrame.Count > 0 ||
                                   _gamepadHeld.Count > 0 || _gamepadPressedThisFrame.Count > 0 ||
                                   _gamepadReleasedThisFrame.Count > 0 || _gamepadAxes.Count > 0 ||
                                   _gamepadTriggers.Count > 0 || _hasMousePosition);

    /// <summary>Clears all injected keyboard, mouse and gamepad state.</summary>
    public static void Reset()
    {
        _held.Clear(); _pressedThisFrame.Clear(); _releasedThisFrame.Clear();
        _pendingTaps.Clear(); _activeTaps.Clear();
        _mouseHeld.Clear(); _mousePressedThisFrame.Clear(); _mouseReleasedThisFrame.Clear();
        _gamepadHeld.Clear(); _gamepadPressedThisFrame.Clear(); _gamepadReleasedThisFrame.Clear();
        _gamepadAxes.Clear(); _gamepadTriggers.Clear();
        _mousePosition = default; _previousMousePosition = default; _hasMousePosition = false;
        _queuedMousePosition = null;
        _queuedPresses.Clear(); _queuedReleases.Clear(); _queuedTaps.Clear(); _queuedMouse.Clear();
        _queuedGamepadButtons.Clear(); _queuedGamepadAxes.Clear(); _queuedGamepadTriggers.Clear();
    }

    /// <summary>Marks <paramref name="key"/> as held (repeats every frame) until Release.</summary>
    public static void Press(KeyCode key)
    {
        if (_held.Add(key))
            _pressedThisFrame.Add(key);
    }

    /// <summary>Releases a previously pressed key and marks the release edge.</summary>
    public static void Release(KeyCode key)
    {
        _pendingTaps.Remove(key);
        _activeTaps.Remove(key);
        if (_held.Remove(key))
            _releasedThisFrame.Add(key);
    }

    /// <summary>Holds/clears an injected mouse button (0 = left).</summary>
    public static void SetMouseButton(int button, bool down)
    {
        if (down)
        {
            if (_mouseHeld.Add(button))
                _mousePressedThisFrame.Add(button);
        }
        else if (_mouseHeld.Remove(button))
        {
            _mouseReleasedThisFrame.Add(button);
        }
    }

    /// <summary>Sets the injected cursor position for deterministic look/input replay.</summary>
    public static void SetMousePosition(Int2 position)
    {
        _previousMousePosition = _mousePosition;
        _mousePosition = position;
        _hasMousePosition = true;
    }

    /// <summary>Sets an injected gamepad button state. Button edges are exposed through Input.</summary>
    public static void SetGamepadButton(int gamepadIndex, GamepadButton button, bool down)
    {
        var key = (gamepadIndex, button);
        if (down)
        {
            if (_gamepadHeld.Add(key)) _gamepadPressedThisFrame.Add(key);
        }
        else if (_gamepadHeld.Remove(key))
        {
            _gamepadReleasedThisFrame.Add(key);
        }
    }

    /// <summary>Sets an injected gamepad stick axis value.</summary>
    public static void SetGamepadAxis(int gamepadIndex, int axisIndex, Float2 value) => _gamepadAxes[(gamepadIndex, axisIndex)] = value;

    /// <summary>Sets an injected gamepad trigger value.</summary>
    public static void SetGamepadTrigger(int gamepadIndex, int triggerIndex, float value) => _gamepadTriggers[(gamepadIndex, triggerIndex)] = value;

    internal static void QueuePress(KeyCode key) => _queuedPresses.Add(key);
    internal static void QueueRelease(KeyCode key) => _queuedReleases.Add(key);
    internal static void QueueTap(KeyCode key) => _queuedTaps.Add(key);
    internal static void QueueMouseButton(int button, bool down) => _queuedMouse.Add((button, down));
    internal static void QueueMousePosition(Int2 position) => _queuedMousePosition = position;
    internal static void QueueGamepadButton(int index, GamepadButton button, bool down) => _queuedGamepadButtons.Add((index, button, down));
    internal static void QueueGamepadAxis(int index, int axis, Float2 value) => _queuedGamepadAxes[(index, axis)] = value;
    internal static void QueueGamepadTrigger(int index, int trigger, float value) => _queuedGamepadTriggers[(index, trigger)] = value;

    /// <summary>Clears everything and advances the edge buffers (called once per frame).</summary>
    internal static void NewFrame()
    {
        _pressedThisFrame.Clear();
        _releasedThisFrame.Clear();
        _mousePressedThisFrame.Clear();
        _mouseReleasedThisFrame.Clear();
        _gamepadPressedThisFrame.Clear();
        _gamepadReleasedThisFrame.Clear();
        foreach (KeyCode key in _activeTaps)
        {
            if (_held.Remove(key)) _releasedThisFrame.Add(key);
        }
        _activeTaps.Clear();

        // Apply frame-scripted events before activating pending taps. This keeps a replay tap on
        // its declared frame while preserving the one-frame lifetime of taps injected directly by
        // a live editor tool.
        foreach (KeyCode key in _queuedPresses) Press(key);
        foreach (KeyCode key in _queuedReleases) Release(key);
        foreach (KeyCode key in _queuedTaps) Tap(key);
        foreach ((int button, bool down) in _queuedMouse) SetMouseButton(button, down);
        if (_queuedMousePosition is Int2 mousePosition) SetMousePosition(mousePosition);
        foreach ((int index, GamepadButton button, bool down) in _queuedGamepadButtons)
            SetGamepadButton(index, button, down);
        foreach (var pair in _queuedGamepadAxes) SetGamepadAxis(pair.Key.Index, pair.Key.Axis, pair.Value);
        foreach (var pair in _queuedGamepadTriggers) SetGamepadTrigger(pair.Key.Index, pair.Key.Trigger, pair.Value);
        _queuedPresses.Clear(); _queuedReleases.Clear(); _queuedTaps.Clear(); _queuedMouse.Clear();
        _queuedGamepadButtons.Clear(); _queuedGamepadAxes.Clear(); _queuedGamepadTriggers.Clear();
        _queuedMousePosition = null;

        foreach (KeyCode key in _pendingTaps)
        {
            if (_held.Add(key))
            {
                _pressedThisFrame.Add(key);
                _activeTaps.Add(key);
            }
        }
        _pendingTaps.Clear();
    }

    internal static bool IsHeld(KeyCode key) => _held.Contains(key);
    internal static bool ConsumePressedEdge(KeyCode key) => _pressedThisFrame.Contains(key);
    internal static bool ConsumeReleasedEdge(KeyCode key) => _releasedThisFrame.Contains(key);
    internal static bool IsMouseHeld(int b) => _mouseHeld.Contains(b);
    internal static bool HasMousePosition => _hasMousePosition && VisibleToInput;
    internal static Int2 MousePosition => _mousePosition;
    internal static Int2 PreviousMousePosition => _previousMousePosition;
    internal static bool ConsumeMousePressed(int b) => _mousePressedThisFrame.Contains(b);
    internal static bool ConsumeMouseReleased(int b) => _mouseReleasedThisFrame.Contains(b);
    internal static bool IsGamepadHeld(int index, GamepadButton button) => _gamepadHeld.Contains((index, button));
    internal static bool ConsumeGamepadPressed(int index, GamepadButton button) => _gamepadPressedThisFrame.Contains((index, button));
    internal static bool ConsumeGamepadReleased(int index, GamepadButton button) => _gamepadReleasedThisFrame.Contains((index, button));
    internal static Float2 GetGamepadAxis(int index, int axis) => VisibleToInput && _gamepadAxes.TryGetValue((index, axis), out Float2 value) ? value : Float2.Zero;
    internal static float GetGamepadTrigger(int index, int trigger) => VisibleToInput && _gamepadTriggers.TryGetValue((index, trigger), out float value) ? value : 0f;
}
