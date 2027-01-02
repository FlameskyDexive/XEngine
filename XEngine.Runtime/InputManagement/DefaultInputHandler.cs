// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.PaperUI;
using XEngine.Runtime.UI;
using XEngine.Vector;

using Silk.NET.Input;

namespace XEngine.Runtime;

public class DefaultInputHandler : IInputHandler, ITextInputService, IDisposable
{
    public IInputContext Context { get; internal set; }

    public IReadOnlyList<IKeyboard> Keyboards => Context.Keyboards;
    public IReadOnlyList<IMouse> Mice => Context.Mice;
    public IReadOnlyList<IJoystick> Joysticks => Context.Joysticks;

    /// <summary>System clipboard text. Empty when the clipboard holds no text (an image, a file
    /// list, or nothing) - GLFW reports that as FormatUnavailable, which must not escape into the
    /// frame loop: menus and text fields query the clipboard while they draw.</summary>
    public string Clipboard
    {
        get
        {
            try { return Context.Keyboards[0].ClipboardText ?? string.Empty; }
            catch (Silk.NET.GLFW.GlfwException) { return string.Empty; }
        }
        set
        {
            Context.Keyboards[0].ClipboardText = value;
        }
    }


    private Int2 _currentMousePos;
    private Int2 _prevMousePos;
    private bool _suppressNextMouseDelta;
    private Float2 _mouseScale = Float2.One;

    // GLFW reports window points. Convert before rounding or queuing a click so
    // Retina half-points survive and gameplay sees pixels like GameViewInputHandler.
    private void UpdateMouseScale()
    {
        if (!OperatingSystem.IsMacOS() || !Application.IsPlayerBuild || Window.InternalWindow == null)
            return;

        var size = Window.Size;
        var fb = Window.FramebufferSize;
        _mouseScale = new Float2(
            size.X > 0 && fb.X > 0 ? (float)fb.X / size.X : 1f,
            size.Y > 0 && fb.Y > 0 ? (float)fb.Y / size.Y : 1f);
    }

    internal Int2 WindowMousePosition => (Int2)((Float2)_currentMousePos / _mouseScale);
    internal Int2 ToPlayerPixels(Float2 point) => _mouseScale == Float2.One ? (Int2)point :
        new Int2((int)MathF.Round(point.X * _mouseScale.X), (int)MathF.Round(point.Y * _mouseScale.Y));

    public Int2 PrevMousePosition => _prevMousePos;
    public Int2 MousePosition
    {
        get => _currentMousePos;
        set
        {
            _prevMousePos = _currentMousePos = _polledMousePos = value;
            if (Mice.Count > 0)
            {
                Mice[0].Position = (Float2)value / _mouseScale;
                _eventMousePositions[Mice[0]] = value;
            }
        }
    }
    public Float2 MouseDelta => (Float2)(MousePosition - PrevMousePosition);
    private DesktopScroll _scroll;
    public float MouseWheelDelta { get; private set; }
    /// <inheritdoc/>
    public bool IsMouseWheelPrecise { get; private set; }

    internal void BeginScrollFrame()
        => (MouseWheelDelta, IsMouseWheelPrecise) = _scroll.Consume(Mice.Count > 0 ? Mice[0] : null);

    // Enum.GetValues allocates a fresh array per call; these tables are per-frame hot.
    private static readonly KeyCode[] s_allKeys = GetDistinctKeys();
    private static readonly MouseButton[] s_allMouseButtons = Enum.GetValues<MouseButton>();
    private static readonly GamepadButton[] s_allGamepadButtons = Enum.GetValues<GamepadButton>();

    private Dictionary<KeyCode, bool> wasKeyPressed = [];
    private Dictionary<KeyCode, bool> isKeyPressed = [];
    private Dictionary<MouseButton, bool> wasMousePressed = [];
    private Dictionary<MouseButton, bool> isMousePressed = [];

    // Preserve sub-frame taps just like mouse clicks. Key codes are sparse, so index
    // these fixed tables by their native value, rather than by the enum's item count.
    private readonly int[] _pendingKeyTransitions = new int[(int)s_allKeys[^1] + 1];
    private readonly bool[] _queuedKeys = new bool[(int)s_allKeys[^1] + 1];
    private readonly HashSet<IKeyboard> _subscribedKeyboards = new(ReferenceEqualityComparer.Instance);

    // Preserve callback positions as well as edges: polling after a coalesced press/move reads
    // the destination, which would turn a fast drag into a click there. Queues allocate only on
    // unusually large input bursts; drained queues retain at most 1024 entries per button.
    private readonly Queue<MouseTransition>[] _pendingMouseTransitions = CreateMouseTransitionQueues();
    private uint _queuedMouseButtons;
    private uint _pendingMouseTransitionButtons;
    private long _mouseTransitionSequence;
    private Int2 _polledMousePos;
    private readonly HashSet<IMouse> _subscribedMice = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IMouse, Int2> _eventMousePositions = new(ReferenceEqualityComparer.Instance);

    private readonly record struct MouseTransition(Int2 Position, long Sequence);

    private static Queue<MouseTransition>[] CreateMouseTransitionQueues()
    {
        var queues = new Queue<MouseTransition>[s_allMouseButtons.Length];
        for (int i = 0; i < queues.Length; i++) queues[i] = new Queue<MouseTransition>(4);
        return queues;
    }

    // Gamepad state tracking (per device)
    private Dictionary<int, Dictionary<GamepadButton, bool>> wasGamepadButtonPressed = [];
    private Dictionary<int, Dictionary<GamepadButton, bool>> isGamepadButtonPressed = [];

    private Queue<char> pressedChars { get; set; } = new();

    // Characters typed this frame, accumulated as KeyChar events arrive (during DoEvents) and cleared at
    // the frame boundary (LateUpdate). Unlike the pressedChars queue this is read non-destructively, so
    // any number of consumers - Paper, GameObject UI, user UI - can all see the same input each frame.
    private string _inputString = string.Empty;

    // Desktop ITextInputService state (supports Latin + Windows/CJK IME composition & commit).
    private TextInputState _textInputState = new(string.Empty, string.Empty, 0, 0, false);
    private char _pendingHighSurrogate;
    private bool _imeSecure;
    private TouchScreenKeyboardType _imeKeyboardType = TouchScreenKeyboardType.Default;

    public TextInputState TextInputState => _textInputState;
    public bool IsTextInputSupported => true;
    public event Action<TextInputState>? OnTextInput;

    public event Action<KeyCode, bool> OnKeyEvent;
    public event Action<MouseButton, float, float, bool, bool> OnMouseEvent;

    /// <summary>
    /// Hot-reload: remove every event subscription whose delegate is bound to the collectible script
    /// assembly context (a user <c>Input.OnKeyEvent += ...</c> made outside a component lifecycle
    /// would otherwise pin the whole ALC and force an editor restart). Delegates owned by the
    /// engine/editor are kept.
    /// </summary>
    internal void RemoveCollectibleBoundSubscribers()
    {
        OnKeyEvent = (Action<KeyCode, bool>?)Input.RemoveCollectibleBound(OnKeyEvent);
        OnMouseEvent = (Action<MouseButton, float, float, bool, bool>?)Input.RemoveCollectibleBound(OnMouseEvent);
        OnTextInput = (Action<TextInputState>?)Input.RemoveCollectibleBound(OnTextInput);
    }

    public bool IsAnyKeyDown => isKeyPressed.ContainsValue(true);

    public DefaultInputHandler(IInputContext context)
    {
        Context = context;
        UpdateMouseScale();
        _prevMousePos = _currentMousePos = ToPlayerPixels((Float2)Mice[0].Position);

        // initialize key states
        foreach (KeyCode key in s_allKeys)
        {
            if (key != KeyCode.Unknown)
            {
                wasKeyPressed[key] = false;
                isKeyPressed[key] = false;
            }
        }

        foreach (MouseButton button in s_allMouseButtons)
        {
            if (button != MouseButton.Unknown)
            {
                wasMousePressed[button] = false;
                isMousePressed[button] = false;
            }
        }

        // Initialize gamepad state for all connected gamepads
        for (int i = 0; i < Context.Gamepads.Count; i++)
        {
            InitializeGamepadState(i);
        }

        IReadOnlyList<IKeyboard> keyboards = Keyboards;
        for (int i = 0; i < keyboards.Count; i++)
            SubscribeKeyboard(keyboards[i]);

        IReadOnlyList<IMouse> mice = Mice;
        for (int i = 0; i < mice.Count; i++)
            SubscribeMouse(mice[i]);
        Context.ConnectionChanged += OnDeviceConnectionChanged;

        UpdateKeyStates();
    }

    private static KeyCode[] GetDistinctKeys()
    {
        KeyCode[] keys = Enum.GetValues<KeyCode>();
        int count = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            KeyCode key = keys[i];
            if (key == KeyCode.Unknown) continue;
            // Enum.GetValues sorts by unsigned value; aliases are adjacent. Updating
            // Number0 and D0 twice otherwise erases the same key's down/up edge.
            if (count == 0 || keys[count - 1] != key)
                keys[count++] = key;
        }
        Array.Resize(ref keys, count);
        return keys;
    }

    private void SubscribeKeyboard(IKeyboard keyboard)
    {
        if (!_subscribedKeyboards.Add(keyboard)) return;
        keyboard.KeyDown += OnKeyDown;
        keyboard.KeyUp += OnKeyUp;
        keyboard.KeyChar += OnKeyChar;
    }

    private void OnKeyDown(IKeyboard keyboard, Silk.NET.Input.Key key, int scanCode)
        => RecordDeviceKeyTransition(keyboard, key, true);

    private void OnKeyUp(IKeyboard keyboard, Silk.NET.Input.Key key, int scanCode)
        => RecordDeviceKeyTransition(keyboard, key, false);

    private void OnKeyChar(IKeyboard keyboard, char c)
    {
        pressedChars.Enqueue(c);
        _inputString += c;
        HandleDesktopTextChar(c);
    }

    public void SetTextInputEnabled(bool enabled)
    {
        _pendingHighSurrogate = '\0';
        string nextComp = enabled ? _textInputState.Composition : string.Empty;
        if (_textInputState.IsActive == enabled && _textInputState.Composition == nextComp)
            return;
        _textInputState = _textInputState with { IsActive = enabled, Composition = nextComp };
        OnTextInput?.Invoke(_textInputState);
    }

    public void SetTextInputState(string text, int selectionStart, int selectionLength)
    {
        text ??= string.Empty;
        int start = Math.Clamp(selectionStart, 0, text.Length);
        int end = Math.Clamp(start + Math.Max(0, selectionLength), start, text.Length);
        _textInputState = new TextInputState(text, string.Empty, start, end - start, _textInputState.IsActive);
    }

    public void SetTextInputOptions(TouchScreenKeyboardType keyboardType, bool secure)
    {
        _imeKeyboardType = keyboardType;
        _imeSecure = secure;
    }

    /// <summary>Commits committed Unicode text (including CJK IME commits) into the active text session.</summary>
    public void CommitText(string text)
    {
        if (string.IsNullOrEmpty(text) || !_textInputState.IsActive) return;
        string current = _textInputState.Text ?? string.Empty;
        int start = Math.Clamp(_textInputState.SelectionStart, 0, current.Length);
        int length = Math.Clamp(_textInputState.SelectionLength, 0, current.Length - start);
        string updated = current.Remove(start, length).Insert(start, text);
        int caret = start + text.Length;
        _textInputState = new TextInputState(updated, string.Empty, caret, 0, IsActive: true);
        OnTextInput?.Invoke(_textInputState);
    }

    /// <summary>Updates the pre-commit IME composition string for the active desktop text session.</summary>
    public void SetComposition(string? composition)
    {
        if (!_textInputState.IsActive) return;
        string next = composition ?? string.Empty;
        if (string.Equals(_textInputState.Composition, next, StringComparison.Ordinal)) return;
        _textInputState = _textInputState with { Composition = next };
        OnTextInput?.Invoke(_textInputState);
    }

    private void HandleDesktopTextChar(char c)
    {
        if (!_textInputState.IsActive || char.IsControl(c))
            return;

        if (char.IsHighSurrogate(c))
        {
            _pendingHighSurrogate = c;
            return;
        }

        if (char.IsLowSurrogate(c) && _pendingHighSurrogate != '\0')
        {
            string pair = new string([_pendingHighSurrogate, c]);
            _pendingHighSurrogate = '\0';
            CommitText(pair);
            return;
        }

        _pendingHighSurrogate = '\0';
        CommitText(c.ToString());
    }

    private void PollWindowsImeComposition()
    {
        if (!_textInputState.IsActive || _imeSecure || !OperatingSystem.IsWindows())
            return;
        if (Window.InternalWindow?.Native?.Win32 is not { Hwnd: nint hwnd } || hwnd == 0)
            return;

        nint hImc = ImmGetContext(hwnd);
        if (hImc == 0) return;
        try
        {
            int byteLen = ImmGetCompositionStringW(hImc, GcsCompStr, null, 0);
            if (byteLen <= 0)
            {
                if (_textInputState.Composition.Length != 0)
                    SetComposition(string.Empty);
                return;
            }
            int charLen = byteLen / 2;
            char[] buffer = charLen <= 64 ? _imeBuffer : new char[charLen];
            int readBytes = ImmGetCompositionStringW(hImc, GcsCompStr, buffer, byteLen);
            if (readBytes > 0)
                SetComposition(new string(buffer, 0, readBytes / 2));
        }
        finally
        {
            ImmReleaseContext(hwnd, hImc);
        }
    }

    private const uint GcsCompStr = 0x0008;
    private readonly char[] _imeBuffer = new char[64];

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(nint hWnd, nint hImc);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionStringW(nint hImc, uint dwIndex, [Out] char[]? lpBuf, int dwBufLen);

    private void RecordDeviceKeyTransition(IKeyboard keyboard, Silk.NET.Input.Key key, bool pressed)
    {
        IReadOnlyList<IKeyboard> keyboards = Keyboards;
        for (int i = 0; !pressed && i < keyboards.Count; i++)
        {
            if (!ReferenceEquals(keyboards[i], keyboard) && keyboards[i].IsKeyPressed(key))
                pressed = true;
        }
        RecordKeyTransition((KeyCode)key, pressed);
    }

    private void RecordKeyTransition(KeyCode key, bool pressed)
    {
        int index = (int)key;
        if ((uint)index >= (uint)_queuedKeys.Length || !isKeyPressed.ContainsKey(key)) return;
        if (_queuedKeys[index] == pressed) return;
        _queuedKeys[index] = pressed;
        _pendingKeyTransitions[index]++;
    }

    private void SubscribeMouse(IMouse mouse)
    {
        if (!_subscribedMice.Add(mouse)) return;
        _eventMousePositions[mouse] = ToPlayerPixels((Float2)mouse.Position);
        mouse.MouseDown += OnMouseDown;
        mouse.MouseUp += OnMouseUp;
        mouse.MouseMove += OnMouseMove;
        mouse.Scroll += OnScroll;
    }

    private void OnDeviceConnectionChanged(IInputDevice device, bool connected)
    {
        if (device is IKeyboard keyboard)
        {
            if (connected)
                SubscribeKeyboard(keyboard);
            else if (_subscribedKeyboards.Remove(keyboard))
            {
                keyboard.KeyDown -= OnKeyDown;
                keyboard.KeyUp -= OnKeyUp;
                keyboard.KeyChar -= OnKeyChar;
            }
        }
        if (device is not IMouse mouse) return;
        if (connected)
            SubscribeMouse(mouse);
        else if (_subscribedMice.Remove(mouse))
        {
            mouse.MouseDown -= OnMouseDown;
            mouse.MouseUp -= OnMouseUp;
            mouse.MouseMove -= OnMouseMove;
            mouse.Scroll -= OnScroll;
            _eventMousePositions.Remove(mouse);
        }
    }

    private void OnMouseDown(IMouse mouse, Silk.NET.Input.MouseButton button)
        => RecordDeviceMouseTransition(mouse, button, true);

    private void OnMouseUp(IMouse mouse, Silk.NET.Input.MouseButton button)
        => RecordDeviceMouseTransition(mouse, button, false);

    private void OnMouseMove(IMouse mouse, System.Numerics.Vector2 position)
        => _eventMousePositions[mouse] = ToPlayerPixels((Float2)position);

    private void OnScroll(IMouse mouse, ScrollWheel wheel) => _scroll.Add(wheel.Y);

    private void RecordDeviceMouseTransition(IMouse mouse, Silk.NET.Input.MouseButton button, bool pressed)
    {
        if ((uint)(int)button > (uint)MouseButton.Button12) return;
        // A release on one device must not release a button still held by another device.
        IReadOnlyList<IMouse> mice = Mice;
        for (int i = 0; !pressed && i < mice.Count; i++)
        {
            if (!ReferenceEquals(mice[i], mouse) && mice[i].IsButtonPressed(button))
                pressed = true;
        }
        // mouse.Position may already report a later queued move. MouseMove callbacks give us
        // the position preceding this button callback in the device's ordered event stream.
        RecordMouseTransition((MouseButton)button, pressed,
            _eventMousePositions.TryGetValue(mouse, out Int2 position) ? position : ToPlayerPixels((Float2)mouse.Position));
    }

    private void RecordMouseTransition(MouseButton button, bool pressed, Int2 position)
    {
        int index = (int)button;
        if ((uint)index > (uint)MouseButton.Button12) return;
        uint bit = 1u << index;
        if (((_queuedMouseButtons & bit) != 0) == pressed) return;
        _queuedMouseButtons ^= bit;
        _pendingMouseTransitions[index].Enqueue(new MouseTransition(position, _mouseTransitionSequence++));
        _pendingMouseTransitionButtons |= bit;
    }

    private void InitializeGamepadState(int gamepadIndex)
    {
        wasGamepadButtonPressed[gamepadIndex] = [];
        isGamepadButtonPressed[gamepadIndex] = [];

        foreach (GamepadButton button in s_allGamepadButtons)
        {
            if (button != GamepadButton.Unknown)
            {
                wasGamepadButtonPressed[gamepadIndex][button] = false;
                isGamepadButtonPressed[gamepadIndex][button] = false;
            }
        }
    }

    internal void LateUpdate()
    {
        // Typed characters live for exactly one frame: they arrive during DoEvents, are read (non
        // destructively) by every consumer during Update, and are cleared here at the frame boundary.
        _inputString = string.Empty;
        pressedChars.Clear();

        UpdateMouseScale();
        _prevMousePos = _currentMousePos;
        _polledMousePos = Mice.Count > 0 ? ToPlayerPixels((Float2)Mice[0].Position) : _currentMousePos;
        _currentMousePos = _polledMousePos;
        bool suppressed = _suppressNextMouseDelta;
        if (suppressed)
        {
            _suppressNextMouseDelta = false;
            _prevMousePos = _currentMousePos;
            if (Mice.Count > 0)
                _eventMousePositions[Mice[0]] = _currentMousePos;
        }
        else
        {
            long firstSequence = long.MaxValue;
            uint pendingButtons = _pendingMouseTransitionButtons;
            while (pendingButtons != 0)
            {
                int i = System.Numerics.BitOperations.TrailingZeroCount(pendingButtons);
                pendingButtons &= pendingButtons - 1;
                MouseTransition pending = _pendingMouseTransitions[i].Peek();
                if (pending.Sequence < firstSequence)
                {
                    firstSequence = pending.Sequence;
                    _currentMousePos = pending.Position;
                }
            }
        }
        if (!_prevMousePos.Equals(_currentMousePos))
        {
            if (isMousePressed[MouseButton.Left])
                OnMouseEvent?.Invoke(MouseButton.Left, MousePosition.X, MousePosition.Y, false, true);
            else if (isMousePressed[MouseButton.Right])
                OnMouseEvent?.Invoke(MouseButton.Right, MousePosition.X, MousePosition.Y, false, true);
            else if (isMousePressed[MouseButton.Middle])
                OnMouseEvent?.Invoke(MouseButton.Middle, MousePosition.X, MousePosition.Y, false, true);
            else
                OnMouseEvent?.Invoke(MouseButton.Unknown, MousePosition.X, MousePosition.Y, false, true);
        }
        UpdateKeyStates();
        PollWindowsImeComposition();
    }

    // Update the state of each key
    private void UpdateKeyStates()
    {
        // Hoisted out of the per-key scans: Silk.NET's device collections walk a class enumerator,
        // so nesting foreach over Keyboards/Mice inside the ~140-key/button loops allocated per
        // tick — even when the editor renders nothing (one overnight heap dump held 923k dead
        // IKeyboard enumerators from this path).
        IReadOnlyList<IKeyboard> keyboards = Keyboards;
        int keyboardCount = keyboards.Count;
        foreach (KeyCode key in s_allKeys)
        {
            if (key == KeyCode.Unknown)
                continue;

            wasKeyPressed[key] = isKeyPressed[key];
            bool physicallyPressed = false;
            for (int i = 0; i < keyboardCount; i++)
            {
                if (keyboards[i].IsKeyPressed((Silk.NET.Input.Key)key))
                {
                    physicallyPressed = true;
                    break;
                }
            }

            RecordKeyTransition(key, physicallyPressed);
            int index = (int)key;
            if (_pendingKeyTransitions[index] > 0)
            {
                _pendingKeyTransitions[index]--;
                isKeyPressed[key] = !wasKeyPressed[key];
            }
            else
                isKeyPressed[key] = physicallyPressed;

            if (wasKeyPressed[key] != isKeyPressed[key])
                OnKeyEvent?.Invoke(key, isKeyPressed[key]);
        }

        IReadOnlyList<IMouse> mice = Mice;
        int mouseCount = mice.Count;
        foreach (MouseButton button in s_allMouseButtons)
        {
            if (button == MouseButton.Unknown)
                continue;

            wasMousePressed[button] = isMousePressed[button];
            bool physicallyPressed = false;
            for (int i = 0; i < mouseCount; i++)
            {
                if (mice[i].IsButtonPressed((Silk.NET.Input.MouseButton)button))
                {
                    physicallyPressed = true;
                    break;
                }
            }
            // Polling remains a fallback for devices without callbacks and disconnect releases.
            // It reconciles the final physical state, but never erases the intervening edges.
            RecordMouseTransition(button, physicallyPressed, _polledMousePos);
            int index = (int)button;
            uint bit = 1u << index;
            if ((_pendingMouseTransitionButtons & bit) != 0)
            {
                Queue<MouseTransition> pending = _pendingMouseTransitions[index];
                // Present the final held movement before releasing. Paper needs a held frame
                // to dispatch dragging even when press, move and release arrived in one pump.
                bool moveBeforeRelease = wasMousePressed[button] && !_currentMousePos.Equals(_prevMousePos);
                if (!moveBeforeRelease && pending.Peek().Position.Equals(_currentMousePos))
                {
                    pending.Dequeue();
                    isMousePressed[button] = !wasMousePressed[button];
                    if (pending.Count == 0)
                    {
                        _pendingMouseTransitionButtons &= ~bit;
                        if (pending.Capacity > 1024)
                        {
                            pending.TrimExcess();
                            pending.EnsureCapacity(4);
                        }
                    }
                }
            }
            else
                isMousePressed[button] = physicallyPressed;
            if (wasMousePressed[button] != isMousePressed[button])
                OnMouseEvent?.Invoke(button, MousePosition.X, MousePosition.Y, isMousePressed[button], false);
        }

        // Update gamepad button states
        for (int gamepadIndex = 0; gamepadIndex < Context.Gamepads.Count; gamepadIndex++)
        {
            if (!Context.Gamepads[gamepadIndex].IsConnected)
                continue;

            // Initialize if needed
            if (!isGamepadButtonPressed.ContainsKey(gamepadIndex))
                InitializeGamepadState(gamepadIndex);

            IGamepad gamepad = Context.Gamepads[gamepadIndex];
            foreach (GamepadButton button in s_allGamepadButtons)
            {
                if (button != GamepadButton.Unknown)
                {
                    wasGamepadButtonPressed[gamepadIndex][button] = isGamepadButtonPressed[gamepadIndex][button];
                    isGamepadButtonPressed[gamepadIndex][button] = false;

                    // Check if button is pressed
                    int buttonIndex = (int)button;
                    if (buttonIndex < gamepad.Buttons.Count && gamepad.Buttons[buttonIndex].Pressed)
                    {
                        isGamepadButtonPressed[gamepadIndex][button] = true;
                    }
                }
            }
        }
    }

    public char? GetPressedChar()
    {
        if (pressedChars.TryDequeue(out char c))
            return c;
        return null;
    }

    public string InputString => _inputString;

    // TryGetValue (not the indexer) so an unmapped key/button - e.g. KeyCode.Unknown, which isn't in
    // the dictionaries - returns false instead of throwing KeyNotFoundException.
    private static bool Down(Dictionary<KeyCode, bool> map, KeyCode key) => map.TryGetValue(key, out var v) && v;
    private static bool Down(Dictionary<MouseButton, bool> map, MouseButton btn) => map.TryGetValue(btn, out var v) && v;

    public bool GetKey(KeyCode key) => Down(isKeyPressed, key);

    public bool GetKeyDown(KeyCode key) => Down(isKeyPressed, key) && !Down(wasKeyPressed, key);

    public bool GetKeyUp(KeyCode key) => !Down(isKeyPressed, key) && Down(wasKeyPressed, key);

    public bool GetMouseButton(int button) => Down(isMousePressed, (MouseButton)button);

    public bool GetMouseButtonDown(int button) => Down(isMousePressed, (MouseButton)button) && !Down(wasMousePressed, (MouseButton)button);

    public bool GetMouseButtonUp(int button) => !Down(isMousePressed, (MouseButton)button) && Down(wasMousePressed, (MouseButton)button);

    public void SetCursorVisible(bool visible, int miceIndex = 0)
    {
        if ((uint)miceIndex >= (uint)Mice.Count)
            return;
        IMouse mouse = Mice[miceIndex];
        ICursor cursor = mouse.Cursor;
        CursorMode desired = visible
            ? CursorMode.Normal
            : (cursor.IsSupported(CursorMode.Raw) ? CursorMode.Raw : CursorMode.Disabled);
        if (cursor.CursorMode == desired)
            return;
        cursor.CursorMode = desired;
        Int2 synced = ToPlayerPixels((Float2)mouse.Position);
        _prevMousePos = synced;
        _currentMousePos = synced;
        _polledMousePos = synced;
        _eventMousePositions[mouse] = synced;
        _suppressNextMouseDelta = true;
    }

    public void SetCursorShape(PaperCursor shape, int miceIndex = 0)
    {
        ICursor cursor = Mice[miceIndex].Cursor;
        // Only relevant while the cursor is visible; don't fight a locked/hidden cursor (FPS mode).
        if (cursor.CursorMode != CursorMode.Normal)
            return;

        // Silk.NET has no grab/help shapes, so those fall back to the hand or the arrow.
        cursor.StandardCursor = shape switch
        {
            PaperCursor.Pointer or PaperCursor.Grab or PaperCursor.Grabbing => StandardCursor.Hand,
            PaperCursor.Text => StandardCursor.IBeam,
            PaperCursor.Crosshair => StandardCursor.Crosshair,
            PaperCursor.ResizeHorizontal => StandardCursor.HResize,
            PaperCursor.ResizeVertical => StandardCursor.VResize,
            PaperCursor.ResizeNWSE => StandardCursor.NwseResize,
            PaperCursor.ResizeNESW => StandardCursor.NeswResize,
            PaperCursor.ResizeAll => StandardCursor.ResizeAll,
            PaperCursor.NotAllowed => StandardCursor.NotAllowed,
            PaperCursor.Wait => StandardCursor.Wait,
            _ => StandardCursor.Default,
        };
    }

    // Gamepad methods implementation
    public int GetGamepadCount() => Context.Gamepads.Count;

    public bool IsGamepadConnected(int gamepadIndex)
    {
        return gamepadIndex >= 0 && gamepadIndex < Context.Gamepads.Count && Context.Gamepads[gamepadIndex].IsConnected;
    }

    public bool GetGamepadButton(int gamepadIndex, GamepadButton button)
    {
        if (!IsGamepadConnected(gamepadIndex) || !isGamepadButtonPressed.ContainsKey(gamepadIndex))
            return false;
        return isGamepadButtonPressed[gamepadIndex].GetValueOrDefault(button, false);
    }

    public bool GetGamepadButtonDown(int gamepadIndex, GamepadButton button)
    {
        if (!IsGamepadConnected(gamepadIndex) || !isGamepadButtonPressed.ContainsKey(gamepadIndex))
            return false;
        return isGamepadButtonPressed[gamepadIndex].GetValueOrDefault(button, false) &&
               !wasGamepadButtonPressed[gamepadIndex].GetValueOrDefault(button, false);
    }

    public bool GetGamepadButtonUp(int gamepadIndex, GamepadButton button)
    {
        if (!IsGamepadConnected(gamepadIndex) || !isGamepadButtonPressed.ContainsKey(gamepadIndex))
            return false;
        return !isGamepadButtonPressed[gamepadIndex].GetValueOrDefault(button, false) &&
               wasGamepadButtonPressed[gamepadIndex].GetValueOrDefault(button, false);
    }

    public Float2 GetGamepadAxis(int gamepadIndex, int axisIndex)
    {
        if (!IsGamepadConnected(gamepadIndex))
            return Float2.Zero;

        IGamepad gamepad = Context.Gamepads[gamepadIndex];
        if (axisIndex < 0 || axisIndex >= gamepad.Thumbsticks.Count)
            return Float2.Zero;

        Thumbstick thumbstick = gamepad.Thumbsticks[axisIndex];
        return new Float2(thumbstick.X, thumbstick.Y); // We flip y to make UP on the stick positive
    }

    public float GetGamepadTrigger(int gamepadIndex, int triggerIndex)
    {
        if (!IsGamepadConnected(gamepadIndex))
            return 0.0f;

        IGamepad gamepad = Context.Gamepads[gamepadIndex];
        if (triggerIndex < 0 || triggerIndex >= gamepad.Triggers.Count)
            return 0.0f;

        return gamepad.Triggers[triggerIndex].Position;
    }

    public void SetGamepadVibration(int gamepadIndex, float leftMotor, float rightMotor)
    {
        if (!IsGamepadConnected(gamepadIndex))
            return;

        IGamepad gamepad = Context.Gamepads[gamepadIndex];
        if (gamepad.VibrationMotors.Count >= 2)
        {
            gamepad.VibrationMotors[0].Speed = (float)leftMotor;
            gamepad.VibrationMotors[1].Speed = (float)rightMotor;
        }
    }

    public void Dispose()
    {
        Context.ConnectionChanged -= OnDeviceConnectionChanged;
        foreach (IKeyboard keyboard in _subscribedKeyboards)
        {
            keyboard.KeyDown -= OnKeyDown;
            keyboard.KeyUp -= OnKeyUp;
            keyboard.KeyChar -= OnKeyChar;
        }
        _subscribedKeyboards.Clear();
        foreach (IMouse mouse in _subscribedMice)
        {
            mouse.MouseDown -= OnMouseDown;
            mouse.MouseUp -= OnMouseUp;
            mouse.MouseMove -= OnMouseMove;
            mouse.Scroll -= OnScroll;
        }
        _subscribedMice.Clear();
        _eventMousePositions.Clear();
        Context.Dispose();
    }
}
