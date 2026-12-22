// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using FairyGUI.Utils;

using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Root container of the FairyGUI display tree. Drives per-frame input polling/dispatch,
    /// focus &amp; keyboard navigation, <see cref="UpdateContext"/> traversal, cursor shapes,
    /// one-shot UI audio, and texture lifetime monitoring.
    /// </summary>
    public class Stage : Container
    {
        public int stageHeight { get; private set; }
        public int stageWidth { get; private set; }
        public float soundVolume { get; set; } = 1f;

        public float contentScaleFactor
        {
            get => FairyRuntimeSettings.contentScaleFactor;
            set => FairyRuntimeSettings.contentScaleFactor = value;
        }

        public event Action? beforeUpdate;
        public event Action? afterUpdate;

        private DisplayObject? _touchTarget;
        private DisplayObject? _focused;
        private InputTextField? _lastInput;
        private readonly UpdateContext _updateContext;
        private readonly List<DisplayObject> _rollOutChain = new();
        private readonly List<DisplayObject> _rollOverChain = new();
        private readonly TouchInfo[] _touches;
        private int _touchCount;
        private Vector2 _touchPosition;
        private int _frameGotHitTarget = -1;
        private int _frameGotTouchPosition = -1;
        private bool _customInput;
        private Vector2 _customInputPos;
        private bool _customInputButtonDown;
        private AudioSource? _audio;
        private readonly List<NTexture> _toCollectTextures = new();
        private EventListener? _onStageResized;
        private EventListener? _onFocusChanged;
        private readonly List<DisplayObject> _focusOutChain = new();
        private readonly List<DisplayObject> _focusInChain = new();
        private readonly List<Container> _focusHistory = new();
        private Container? _nextFocus;

        private sealed class CursorDef
        {
            public Texture2D? texture;
            public Vector2 hotspot;
            public PaperCursor shape = PaperCursor.Default;
        }

        private readonly Dictionary<string, CursorDef> _cursors = new(StringComparer.OrdinalIgnoreCase);
        private string? _currentCursor;

        // Buffered key events received via XEngine's Input.OnKeyEvent during the frame.
        private readonly Queue<(KeyCode key, bool pressed)> _pendingKeyEvents = new();
        private bool _keyEventHooked;

        private static bool _touchScreen;
        private static bool _keyboardInput;
        internal static int _clickTestThreshold = 10;
        private static IKeyboard? _keyboard;
        private static bool _keyboardOpened;

        public static float devicePixelRatio { get; set; } = 1f;
        public static float mouseWheelScale { get; set; } = 1f;

        internal static Action<Stage>? OnStageInstantiated;

        private static Stage? _inst;

        public static bool HasInstance => _inst != null;

        public static Stage inst
        {
            get
            {
                if (_inst == null)
                    Instantiate();
                return _inst!;
            }
        }

        public static void Instantiate()
        {
            if (_inst == null)
            {
                _inst = new Stage();
                OnStageInstantiated?.Invoke(_inst);
            }
        }

        public static bool touchScreen
        {
            get => _touchScreen;
            set
            {
                _touchScreen = value;
                if (_touchScreen)
                {
                    _clickTestThreshold = 50;
                }
                else
                {
                    keyboardInput = false;
                    _keyboardOpened = false;
                    _inst?.ResetInputState();
                    _clickTestThreshold = 10;
                }
            }
        }

        public static bool keyboardInput
        {
            get => _keyboardInput;
            set
            {
                _keyboardInput = value;
                if (value && _keyboard == null)
                    _keyboard = new TouchScreenKeyboard();
            }
        }

        public static IKeyboard? keyboard
        {
            get => _keyboard;
            set => _keyboard = value;
        }

        public static bool isTouchOnUI => _inst != null && _inst.touchTarget != null;

        public Stage() : base("Stage")
        {
            _inst = this;
            soundVolume = 1f;
            _updateContext = new UpdateContext();
            _frameGotHitTarget = -1;

            _touches = new TouchInfo[5];
            for (int i = 0; i < _touches.Length; i++)
                _touches[i] = new TouchInfo();

            _touchScreen = Input.HasTouchSupport
                && Application.RuntimePlatform != ApplicationRuntimePlatform.Windows
                && Application.RuntimePlatform != ApplicationRuntimePlatform.MacOS
                && Application.RuntimePlatform != ApplicationRuntimePlatform.Linux;
            _clickTestThreshold = _touchScreen ? 50 : 10;
            if (!_touchScreen)
                _touches[0].touchId = 0;

            stageWidth = FairyScreen.width;
            stageHeight = FairyScreen.height;
            SetSize(stageWidth, stageHeight);

            gameObject.Enabled = true;
            if (gameObject.GetComponent<StageEngine>() == null)
                gameObject.AddComponent<StageEngine>();

            RegisterDefaultCursors();
            EnableSound();
            HookInputEvents();

            Timers.inst.Add(5f, 0, RunTextureCollector);
        }

        private void RegisterDefaultCursors()
        {
            _cursors["text-ibeam"] = new CursorDef { shape = PaperCursor.Text };
            _cursors["text-link"] = new CursorDef { shape = PaperCursor.Pointer };
            _cursors["pointer"] = new CursorDef { shape = PaperCursor.Pointer };
            _cursors["hand"] = new CursorDef { shape = PaperCursor.Pointer };
            _cursors["resize-h"] = new CursorDef { shape = PaperCursor.ResizeHorizontal };
            _cursors["resize-v"] = new CursorDef { shape = PaperCursor.ResizeVertical };
            _cursors["resize-nwse"] = new CursorDef { shape = PaperCursor.ResizeNWSE };
            _cursors["resize-nesw"] = new CursorDef { shape = PaperCursor.ResizeNESW };
            _cursors["resize-all"] = new CursorDef { shape = PaperCursor.ResizeAll };
            _cursors["move"] = new CursorDef { shape = PaperCursor.ResizeAll };
            _cursors["crosshair"] = new CursorDef { shape = PaperCursor.Crosshair };
            _cursors["not-allowed"] = new CursorDef { shape = PaperCursor.NotAllowed };
            _cursors["wait"] = new CursorDef { shape = PaperCursor.Wait };
        }

        private void HookInputEvents()
        {
            if (_keyEventHooked)
                return;
            Input.OnKeyEvent += OnNativeKeyEvent;
            _keyEventHooked = true;
        }

        private void UnhookInputEvents()
        {
            if (!_keyEventHooked)
                return;
            Input.OnKeyEvent -= OnNativeKeyEvent;
            _keyEventHooked = false;
        }

        private void OnNativeKeyEvent(KeyCode key, bool pressed)
        {
            _pendingKeyEvents.Enqueue((key, pressed));
        }

        public EventListener onStageResized => _onStageResized ??= new EventListener(this, "onStageResized");
        public EventListener onFocusChanged => _onFocusChanged ??= new EventListener(this, "onFocusChanged");

        public DisplayObject? touchTarget
        {
            get
            {
                if (_frameGotHitTarget != FairyTime.frameCount)
                    GetHitTarget();

                return _touchTarget == this ? null : _touchTarget;
            }
        }

        public DisplayObject? focus
        {
            get
            {
                if (_focused != null && _focused.isDisposed)
                    _focused = null;
                return _focused;
            }
            set => SetFocus(value, false);
        }

        public void SetFocus(DisplayObject? newFocus, bool byKey = false)
        {
            if (newFocus == this)
                newFocus = null;

            _nextFocus = null;

            if (_focused == newFocus)
                return;

            Container? navRoot = null;
            DisplayObject? element = newFocus;
            while (element != null)
            {
                if (!element.focusable)
                    return;
                if (element is Container c && c.tabStopChildren && navRoot == null)
                    navRoot = c;
                element = element.parent;
            }

            DisplayObject? oldFocus = _focused;
            _focused = newFocus;

            if (navRoot != null)
            {
                navRoot._lastFocus = _focused;
                int pos = _focusHistory.IndexOf(navRoot);
                if (pos != -1)
                {
                    if (pos < _focusHistory.Count - 1)
                        _focusHistory.RemoveRange(pos + 1, _focusHistory.Count - pos - 1);
                }
                else
                {
                    _focusHistory.Add(navRoot);
                    if (_focusHistory.Count > 10)
                        _focusHistory.RemoveAt(0);
                }
            }

            _focusInChain.Clear();
            _focusOutChain.Clear();

            element = oldFocus;
            while (element != null)
            {
                if (element.focusable)
                    _focusOutChain.Add(element);
                element = element.parent;
            }

            element = _focused;
            while (element != null)
            {
                int idx = _focusOutChain.IndexOf(element);
                if (idx != -1)
                {
                    _focusOutChain.RemoveRange(idx, _focusOutChain.Count - idx);
                    break;
                }
                if (element.focusable)
                    _focusInChain.Add(element);
                element = element.parent;
            }

            for (int i = 0; i < _focusOutChain.Count; i++)
            {
                element = _focusOutChain[i];
                if (element.stage != null)
                {
                    element.DispatchEvent("onFocusOut", null);
                    if (_focused != newFocus)
                        return;
                }
            }
            _focusOutChain.Clear();

            for (int i = 0; i < _focusInChain.Count; i++)
            {
                element = _focusInChain[i];
                if (element.stage != null)
                {
                    element.DispatchEvent("onFocusIn", byKey ? "key" : null);
                    if (_focused != newFocus)
                        return;
                }
            }
            _focusInChain.Clear();

            if (_focused is InputTextField itf)
                _lastInput = itf;

            DispatchEvent("onFocusChanged", oldFocus);
        }

        internal void _OnFocusRemoving(Container sender)
        {
            _nextFocus = sender;
            if (_focusHistory.Count > 0)
            {
                int i = _focusHistory.Count - 1;
                DisplayObject test = _focusHistory[i];
                DisplayObject? element = _focused;
                while (element != null && element != sender)
                {
                    if (element is Container c && c.tabStopChildren && element == test)
                    {
                        i--;
                        if (i < 0)
                            break;
                        test = _focusHistory[i];
                    }
                    element = element.parent;
                }

                if (i != _focusHistory.Count - 1)
                {
                    _focusHistory.RemoveRange(i + 1, _focusHistory.Count - i - 1);
                    if (_focusHistory.Count > 0)
                        _nextFocus = _focusHistory[_focusHistory.Count - 1];
                }
            }

            if (_focused is InputTextField)
                _lastInput = null;
            _focused = null;
        }

        public void DoKeyNavigate(bool backward)
        {
            Container? navBase = null;
            DisplayObject? element = _focused;
            while (element != null)
            {
                if (element is Container c && c.tabStopChildren)
                {
                    navBase = c;
                    break;
                }
                element = element.parent;
            }

            navBase ??= this;

            IEnumerator<DisplayObject> it = navBase.GetDescendants(backward);
            bool started = _focused == null;
            DisplayObject? test2 = _focused?.parent;

            while (it.MoveNext())
            {
                DisplayObject dobj = it.Current;
                if (started)
                {
                    if (dobj == test2)
                        test2 = test2.parent;
                    else if (dobj._AcceptTab())
                        return;
                }
                else if (dobj == _focused)
                {
                    started = true;
                }
            }

            if (started)
            {
                it.Reset();
                while (it.MoveNext())
                {
                    DisplayObject dobj = it.Current;
                    if (dobj == _focused)
                        break;

                    if (dobj == test2)
                        test2 = test2.parent;
                    else if (dobj._AcceptTab())
                        return;
                }
            }
        }

        public Vector2 touchPosition
        {
            get
            {
                UpdateTouchPosition();
                return _touchPosition;
            }
        }

        public Vector2 GetTouchPosition(int touchId)
        {
            UpdateTouchPosition();
            if (touchId < 0)
                return _touchPosition;

            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo touch = _touches[j];
                if (touch.touchId == touchId)
                    return new Vector2(touch.x, touch.y);
            }

            return _touchPosition;
        }

        public DisplayObject? GetTouchTarget(int touchId)
        {
            if (_frameGotHitTarget != FairyTime.frameCount)
                GetHitTarget();

            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo touch = _touches[j];
                if (touch.touchId == touchId)
                    return touch.target != this ? touch.target : null;
            }

            return null;
        }

        public int touchCount => _touchCount;

        public int[] GetAllTouch(int[]? result)
        {
            result ??= new int[_touchCount];
            int i = 0;
            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo touch = _touches[j];
                if (touch.touchId != -1)
                {
                    if (i >= result.Length)
                        break;
                    result[i++] = touch.touchId;
                }
            }
            return result;
        }

        public void ResetInputState()
        {
            for (int j = 0; j < _touches.Length; j++)
                _touches[j].Reset();

            if (!_touchScreen)
                _touches[0].touchId = 0;

            _touchCount = 0;
            _pendingKeyEvents.Clear();
        }

        public void CancelClick(int touchId)
        {
            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo touch = _touches[j];
                if (touch.touchId == touchId)
                    touch.clickCancelled = true;
            }
        }

        public void EnableSound()
        {
            if (_audio == null && !gameObject.IsDisposed)
            {
                _audio = gameObject.GetComponent<AudioSource>() ?? gameObject.AddComponent<AudioSource>();
                _audio.Spatial = false;
            }
        }

        public void DisableSound()
        {
            if (_audio != null)
            {
                _audio.Enabled = false;
                _audio = null;
            }
        }

        public void PlayOneShotSound(AudioClip? clip, float volumeScale = 1f)
        {
            if (clip == null || _audio == null || soundVolume <= 0f)
                return;

            _audio.PlayOneShot(clip, volumeScale * soundVolume);
        }

        public void OpenKeyboard(string text, bool autocorrection, bool multiline, bool secure,
            bool alert, string? textPlaceholder, int keyboardType, bool hideInput)
        {
            if (_keyboard != null)
            {
                _keyboard.Open(text, autocorrection, multiline, secure, alert, textPlaceholder, keyboardType, hideInput);
                _keyboardOpened = true;
            }
        }

        public void CloseKeyboard()
        {
            if (_keyboard != null)
            {
                _keyboard.Close();
                _keyboardOpened = false;
            }
        }

        public void InputString(string value)
        {
            _lastInput?.ReplaceSelection(value);
        }

        public void SetCustomInput(Vector2 screenPos, bool buttonDown)
        {
            _customInput = true;
            _customInputButtonDown = buttonDown;
            _customInputPos = screenPos;
            _frameGotHitTarget = -1;
        }

        public void SetCustomInput(Vector2 screenPos, bool buttonDown, bool buttonUp)
        {
            _customInput = true;
            if (buttonDown)
                _customInputButtonDown = true;
            else if (buttonUp)
                _customInputButtonDown = false;
            _customInputPos = screenPos;
            _frameGotHitTarget = -1;
        }

        #region Programmatic Input Injection (headless tests & custom input drivers)

        public void InjectPointerMove(Vector2 stagePos)
        {
            TouchInfo touch = _touches[0];
            touch.touchId = 0;
            _touchPosition = stagePos;
            _frameGotTouchPosition = FairyTime.frameCount;

            _touchTarget = HitTest(stagePos, true) ?? this;
            touch.target = _touchTarget;
            _frameGotHitTarget = FairyTime.frameCount;

            if (touch.x != stagePos.x || touch.y != stagePos.y)
            {
                touch.x = stagePos.x;
                touch.y = stagePos.y;
                touch.Move();
            }

            if (touch.lastRollOver != touch.target)
                HandleRollOver(touch);
        }

        public void InjectPointerDown(Vector2 stagePos, int button = 0)
        {
            InjectPointerMove(stagePos);
            TouchInfo touch = _touches[0];
            if (!touch.began)
            {
                _touchCount = 1;
                touch.Begin();
                touch.button = button;
                touch.touchId = 0;
                SetFocus(touch.target);

                touch.UpdateEvent();
                (touch.target ?? this).BubbleEvent("onTouchBegin", touch.evt);
            }
        }

        public void InjectPointerUp(Vector2 stagePos, int button = 0)
        {
            InjectPointerMove(stagePos);
            TouchInfo touch = _touches[0];
            if (touch.began)
            {
                _touchCount = 0;
                touch.End();

                DisplayObject? clickTarget = touch.ClickTest();
                if (clickTarget != null)
                {
                    touch.UpdateEvent();
                    if (button == 1 || button == 2)
                        clickTarget.BubbleEvent("onRightClick", touch.evt);
                    else
                        clickTarget.BubbleEvent("onClick", touch.evt);
                }

                touch.button = -1;
            }
        }

        public void InjectMouseWheel(Vector2 stagePos, float delta)
        {
            InjectPointerMove(stagePos);
            if (_touchTarget != null)
            {
                TouchInfo touch = _touches[0];
                touch.mouseWheelDelta = delta * mouseWheelScale;
                touch.UpdateEvent();
                _touchTarget.BubbleEvent("onMouseWheel", touch.evt);
                touch.mouseWheelDelta = 0f;
            }
        }

        public void InjectKeyDown(KeyCode keyCode, char character = '\0', EventModifiers modifiers = EventModifiers.None)
        {
            TouchInfo touch = _touches[0];
            touch.keyCode = keyCode;
            touch.character = character;
            touch.modifiers = modifiers;
            touch.UpdateEvent();

            DisplayObject? f = focus;
            if (f != null)
                f.BubbleEvent("onKeyDown", touch.evt);
            else
                DispatchEvent("onKeyDown", touch.evt);

            touch.character = '\0';
        }

        public void InjectKeyUp(KeyCode keyCode, EventModifiers modifiers = EventModifiers.None)
        {
            TouchInfo touch = _touches[0];
            touch.keyCode = keyCode;
            touch.character = '\0';
            touch.modifiers = modifiers;
            touch.UpdateEvent();

            DisplayObject? f = focus;
            if (f != null)
                f.BubbleEvent("onKeyUp", touch.evt);
            else
                DispatchEvent("onKeyUp", touch.evt);
        }

        public void InjectTextInput(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            if (focus is InputTextField itf)
            {
                for (int i = 0; i < text.Length; i++)
                    itf.HandleTextInput(text[i]);
            }
            else
            {
                for (int i = 0; i < text.Length; i++)
                    InjectKeyDown(KeyCode.Unknown, text[i]);
            }
        }

        #endregion

        public void AddTouchMonitor(int touchId, EventDispatcher target)
        {
            TouchInfo? touch = null;
            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo candidate = _touches[j];
                if ((touchId == -1 && candidate.touchId != -1) || (touchId != -1 && candidate.touchId == touchId))
                {
                    touch = candidate;
                    break;
                }
            }
            touch ??= _touches[0];
            if (!touch.touchMonitors.Contains(target))
                touch.touchMonitors.Add(target);
        }

        public void RemoveTouchMonitor(EventDispatcher target)
        {
            for (int j = 0; j < _touches.Length; j++)
            {
                TouchInfo touch = _touches[j];
                int i = touch.touchMonitors.IndexOf(target);
                if (i != -1)
                    touch.touchMonitors[i] = null;
            }
        }

        public bool IsTouchMonitoring(EventDispatcher target)
        {
            for (int j = 0; j < _touches.Length; j++)
            {
                if (_touches[j].touchMonitors.Contains(target))
                    return true;
            }
            return false;
        }

        internal Transform CreatePoolManager(string poolName)
        {
            GameObject go = new GameObject("[" + poolName + "]");
            go.Enabled = false;
            Transform t = go.Transform;
            FairyTransformHelpers.SetParent(t, cachedTransform);
            return t;
        }

        public void RegisterCursor(string cursorName, Texture2D? texture, Vector2 hotspot)
        {
            _cursors[cursorName] = new CursorDef { texture = texture, hotspot = hotspot, shape = PaperCursor.Default };
        }

        public void RegisterCursorShape(string cursorName, PaperCursor shape)
        {
            _cursors[cursorName] = new CursorDef { shape = shape };
        }

        public string? activeCursor => _currentCursor;

        internal void _ChangeCursor(string? cursorName)
        {
            if (cursorName != null && _cursors.TryGetValue(cursorName, out CursorDef? cursorDef))
            {
                _currentCursor = cursorName;
                Input.SetCursorShape(cursorDef.shape);
            }
            else
            {
                _currentCursor = null;
                Input.SetCursorShape(PaperCursor.Default);
            }
        }

        public void MonitorTexture(NTexture texture)
        {
            if (!_toCollectTextures.Contains(texture))
                _toCollectTextures.Add(texture);
        }

        private void RunTextureCollector(object? param)
        {
            int cnt = _toCollectTextures.Count;
            float curTime = FairyTime.time;
            int i = 0;
            while (i < cnt)
            {
                NTexture texture = _toCollectTextures[i];
                if (texture.disposed)
                {
                    _toCollectTextures.RemoveAt(i);
                    cnt--;
                }
                else if (curTime - texture.lastActive > 5f)
                {
                    texture.Dispose();
                    _toCollectTextures.RemoveAt(i);
                    cnt--;
                }
                else
                {
                    i++;
                }
            }
        }

        public void SetStageSize(int width, int height)
        {
            if (width <= 0 || height <= 0)
                return;

            if (stageWidth != width || stageHeight != height)
            {
                stageWidth = width;
                stageHeight = height;
                SetSize(width, height);
                DispatchEvent("onStageResized", null);
            }
        }

        public void HandleScreenSizeChanged(int screenWidth, int screenHeight, float unitsPerPixel)
        {
            SetStageSize(screenWidth, screenHeight);
        }

        public void ApplyPanelOrder(Container target)
        {
            if (target == null)
                return;

            int sortingOrder = target._panelOrder;
            int count = numChildren;
            int i = 0;
            for (; i < count; i++)
            {
                DisplayObject obj = GetChildAt(i);
                if (obj == target)
                    continue;
                if (obj is Container c && c._panelOrder > sortingOrder)
                    break;
            }

            if (target.parent == this)
            {
                int curIndex = GetChildIndex(target);
                if (curIndex < i)
                    i--;
                SetChildIndex(target, i);
            }
            else
            {
                AddChildAt(target, i);
            }
        }

        public void SortWorldSpacePanelsByZOrder(int panelSortingOrder)
        {
            int count = numChildren;
            List<Container> panels = new();
            for (int i = 0; i < count; i++)
            {
                if (GetChildAt(i) is Container c && c.renderMode == RenderMode.WorldSpace && c._panelOrder == panelSortingOrder)
                    panels.Add(c);
            }

            if (panels.Count <= 1)
                return;

            Camera? cam = HitTestContext.cachedMainCamera;
            panels.Sort((a, b) =>
            {
                float az = cam != null ? Float3.LengthSquared(a.cachedTransform.Position - cam.Transform.Position) : a.cachedTransform.Position.Z;
                float bz = cam != null ? Float3.LengthSquared(b.cachedTransform.Position - cam.Transform.Position) : b.cachedTransform.Position.Z;
                return bz.CompareTo(az);
            });

            int firstIndex = GetChildIndex(panels[0]);
            for (int i = 1; i < panels.Count; i++)
            {
                int idx = GetChildIndex(panels[i]);
                if (idx < firstIndex)
                    firstIndex = idx;
            }

            for (int i = 0; i < panels.Count; i++)
                SetChildIndex(panels[i], firstIndex + i);
        }

        public void ForceUpdate()
        {
            _updateContext.Begin();
            Update(_updateContext);
            _updateContext.End();
        }

        public void InternalUpdate() => InternalUpdate(null, null);

        internal void InternalUpdate(int? overrideWidth, int? overrideHeight)
        {
            int curW = overrideWidth ?? FairyScreen.width;
            int curH = overrideHeight ?? FairyScreen.height;
            if (curW > 0 && curH > 0 && (curW != stageWidth || curH != stageHeight))
                SetStageSize(curW, curH);

            HandleEvents();

            if (_nextFocus != null)
            {
                if (_nextFocus.stage != null)
                {
                    if (_nextFocus.tabStopChildren && _nextFocus._lastFocus != null && _nextFocus.IsAncestorOf(_nextFocus._lastFocus))
                        SetFocus(_nextFocus._lastFocus);
                    else
                        SetFocus(_nextFocus);
                }
                _nextFocus = null;
            }

            beforeUpdate?.Invoke();

            _updateContext.Begin();
            Update(_updateContext);
            _updateContext.End();

            if (BaseFont.textRebuildFlag)
            {
                _updateContext.Begin();
                Update(_updateContext);
                _updateContext.End();
                BaseFont.textRebuildFlag = false;
            }

            afterUpdate?.Invoke();
        }

        private void GetHitTarget()
        {
            if (_frameGotHitTarget == FairyTime.frameCount)
                return;

            _frameGotHitTarget = FairyTime.frameCount;

            if (_customInput)
            {
                TouchInfo touch = _touches[0];
                _touchTarget = HitTest(_customInputPos, true) ?? this;
                touch.target = _touchTarget;
            }
            else if (_touchScreen && Input.HasTouchSupport)
            {
                _touchTarget = null;
                int count = Input.TouchCount;
                for (int i = 0; i < count; i++)
                {
                    TouchPoint uTouch = Input.GetTouch(i);
                    Vector2 pos = new Vector2(uTouch.Position.X, uTouch.Position.Y);
                    int touchId = uTouch.PointerId;

                    TouchInfo? touch = null;
                    TouchInfo? free = null;
                    for (int j = 0; j < _touches.Length; j++)
                    {
                        if (_touches[j].touchId == touchId)
                        {
                            touch = _touches[j];
                            break;
                        }
                        if (_touches[j].touchId == -1 && free == null)
                            free = _touches[j];
                    }

                    if (touch == null)
                    {
                        touch = free;
                        if (touch == null || uTouch.Phase != TouchPhase.Began)
                            continue;
                        touch.touchId = touchId;
                    }

                    if (uTouch.Phase == TouchPhase.Stationary)
                    {
                        _touchTarget = touch.target;
                    }
                    else
                    {
                        _touchTarget = HitTest(pos, true) ?? this;
                        touch.target = _touchTarget;
                    }
                }
            }
            else
            {
                Int2 mp = Input.MousePosition;
                Vector2 pos = new Vector2(mp.X, mp.Y);
                TouchInfo touch = _touches[0];
                if (pos.x < 0f || pos.y < 0f || pos.x > _contentRect.width || pos.y > _contentRect.height)
                    _touchTarget = this;
                else
                    _touchTarget = HitTest(pos, true) ?? this;
                touch.target = _touchTarget;
            }

            HitTestContext.ClearRaycastHitCache();
        }

        private void UpdateTouchPosition()
        {
            if (_frameGotTouchPosition == FairyTime.frameCount)
                return;

            _frameGotTouchPosition = FairyTime.frameCount;
            if (_customInput)
            {
                _touchPosition = _customInputPos;
            }
            else if (_touchScreen && Input.HasTouchSupport)
            {
                int count = Input.TouchCount;
                if (count > 0)
                {
                    Float2 p = Input.GetTouch(count - 1).Position;
                    _touchPosition = new Vector2(p.X, p.Y);
                }
            }
            else
            {
                Int2 mp = Input.MousePosition;
                if (mp.X >= 0 && mp.Y >= 0)
                    _touchPosition = new Vector2(mp.X, mp.Y);
            }
        }

        private void HandleEvents()
        {
            GetHitTarget();
            UpdateTouchPosition();

            if (_customInput)
            {
                HandleCustomInput();
                _customInput = false;
            }
            else if (_touchScreen && Input.HasTouchSupport)
            {
                HandleTouchEvents();
            }
            else
            {
                HandleMouseEvents();
            }

            HandleKeyboardAndTextEvents();

            if (_keyboardOpened)
                HandleSoftKeyboardInput();
        }

        private void HandleCustomInput()
        {
            Vector2 pos = _customInputPos;
            TouchInfo touch = _touches[0];

            if (touch.x != pos.x || touch.y != pos.y)
            {
                touch.x = pos.x;
                touch.y = pos.y;
                touch.Move();
            }

            if (touch.lastRollOver != touch.target)
                HandleRollOver(touch);

            if (_customInputButtonDown)
            {
                if (!touch.began)
                {
                    _touchCount = 1;
                    touch.Begin();
                    touch.button = 0;
                    touch.touchId = 0;
                    SetFocus(touch.target);

                    touch.UpdateEvent();
                    (touch.target ?? this).BubbleEvent("onTouchBegin", touch.evt);
                }
            }
            else if (touch.began)
            {
                _touchCount = 0;
                touch.End();

                DisplayObject? clickTarget = touch.ClickTest();
                if (clickTarget != null)
                {
                    touch.UpdateEvent();
                    clickTarget.BubbleEvent("onClick", touch.evt);
                }

                touch.button = -1;
            }
        }

        private void HandleMouseEvents()
        {
            TouchInfo touch = _touches[0];
            if (touch.x != _touchPosition.x || touch.y != _touchPosition.y)
            {
                touch.x = _touchPosition.x;
                touch.y = _touchPosition.y;
                touch.Move();
            }

            if (touch.lastRollOver != touch.target)
                HandleRollOver(touch);

            float wheelDelta = Input.MouseWheelDelta;
            if (wheelDelta != 0f && _touchTarget != null)
            {
                touch.mouseWheelDelta = -wheelDelta * mouseWheelScale;
                touch.UpdateEvent();
                _touchTarget.BubbleEvent("onMouseWheel", touch.evt);
                touch.mouseWheelDelta = 0f;
            }

            bool down0 = Input.GetMouseButtonDown(0);
            bool down1 = Input.GetMouseButtonDown(1);
            bool down2 = Input.GetMouseButtonDown(2);
            if (down0 || down1 || down2)
            {
                if (!touch.began)
                {
                    _touchCount = 1;
                    touch.Begin();
                    touch.button = down2 ? 2 : (down1 ? 1 : 0);
                    SetFocus(touch.target);

                    touch.UpdateEvent();
                    (touch.target ?? this).BubbleEvent("onTouchBegin", touch.evt);
                }
            }

            bool up0 = Input.GetMouseButtonUp(0);
            bool up1 = Input.GetMouseButtonUp(1);
            bool up2 = Input.GetMouseButtonUp(2);
            if (up0 || up1 || up2)
            {
                if (touch.began)
                {
                    _touchCount = 0;
                    touch.End();

                    DisplayObject? clickTarget = touch.ClickTest();
                    if (clickTarget != null)
                    {
                        touch.UpdateEvent();
                        if (up1 || up2)
                            clickTarget.BubbleEvent("onRightClick", touch.evt);
                        else
                            clickTarget.BubbleEvent("onClick", touch.evt);
                    }

                    touch.button = -1;
                }
            }

            if (up0 && _currentCursor != null)
                _ChangeCursor(_currentCursor);
        }

        private void HandleTouchEvents()
        {
            int count = Input.TouchCount;
            for (int i = 0; i < count; i++)
            {
                TouchPoint uTouch = Input.GetTouch(i);
                if (uTouch.Phase == TouchPhase.Stationary)
                    continue;

                Vector2 pos = new Vector2(uTouch.Position.X, uTouch.Position.Y);
                TouchInfo? touch = null;
                for (int j = 0; j < _touches.Length; j++)
                {
                    if (_touches[j].touchId == uTouch.PointerId)
                    {
                        touch = _touches[j];
                        break;
                    }
                }
                if (touch == null)
                    continue;

                if (touch.x != pos.x || touch.y != pos.y)
                {
                    touch.x = pos.x;
                    touch.y = pos.y;
                    if (touch.began)
                        touch.Move();
                }

                if (touch.lastRollOver != touch.target)
                    HandleRollOver(touch);

                if (uTouch.Phase == TouchPhase.Began)
                {
                    if (!touch.began)
                    {
                        _touchCount++;
                        touch.Begin();
                        touch.button = 0;
                        SetFocus(touch.target);

                        touch.UpdateEvent();
                        (touch.target ?? this).BubbleEvent("onTouchBegin", touch.evt);
                    }
                }
                else if (uTouch.Phase == TouchPhase.Canceled || uTouch.Phase == TouchPhase.Ended)
                {
                    if (touch.began)
                    {
                        _touchCount = Math.Max(0, _touchCount - 1);
                        touch.End();

                        if (uTouch.Phase != TouchPhase.Canceled)
                        {
                            DisplayObject? clickTarget = touch.ClickTest();
                            if (clickTarget != null)
                            {
                                touch.UpdateEvent();
                                clickTarget.BubbleEvent("onClick", touch.evt);
                            }
                        }

                        touch.target = null;
                        HandleRollOver(touch);
                        touch.touchId = -1;
                    }
                }
            }
        }

        private void HandleKeyboardAndTextEvents()
        {
            EventModifiers modifiers = ReadCurrentModifiers();

            while (_pendingKeyEvents.Count > 0)
            {
                (KeyCode key, bool pressed) = _pendingKeyEvents.Dequeue();
                if (pressed)
                    InjectKeyDown(key, '\0', modifiers);
                else
                    InjectKeyUp(key, modifiers);
            }

            string typed = Input.InputString;
            if (!string.IsNullOrEmpty(typed))
            {
                bool ctrlOrCmd = (modifiers & (EventModifiers.Control | EventModifiers.Command)) != 0;
                if (!ctrlOrCmd)
                {
                    for (int i = 0; i < typed.Length; i++)
                    {
                        char c = typed[i];
                        if (c < 32 && c != '\n' && c != '\r' && c != '\t')
                            continue;

                        if (focus is InputTextField itf)
                            itf.HandleTextInput(c);
                        else
                            InjectKeyDown(KeyCode.Unknown, c, modifiers);
                    }
                }
            }
        }

        private static EventModifiers ReadCurrentModifiers()
        {
            EventModifiers mods = EventModifiers.None;
            if (Input.GetKey(KeyCode.ShiftLeft) || Input.GetKey(KeyCode.ShiftRight))
                mods |= EventModifiers.Shift;
            if (Input.GetKey(KeyCode.ControlLeft) || Input.GetKey(KeyCode.ControlRight))
                mods |= EventModifiers.Control;
            if (Input.GetKey(KeyCode.AltLeft) || Input.GetKey(KeyCode.AltRight))
                mods |= EventModifiers.Alt;
            if (Application.RuntimePlatform == ApplicationRuntimePlatform.MacOS
                && (Input.GetKey(KeyCode.SuperLeft) || Input.GetKey(KeyCode.SuperRight)))
                mods |= EventModifiers.Command;
            return mods;
        }

        private void HandleSoftKeyboardInput()
        {
            if (_keyboard == null)
                return;

            string? s = _keyboard.GetInput();
            if (s != null && _focused is InputTextField textField)
            {
                if (_keyboard.supportsCaret)
                    textField.ReplaceSelection(s);
                else
                    textField.ReplaceText(s);
            }

            if (_keyboard.done)
            {
                SetFocus(null);
                _keyboardOpened = false;
            }
        }

        private void HandleRollOver(TouchInfo touch)
        {
            _rollOverChain.Clear();
            _rollOutChain.Clear();

            DisplayObject? element = touch.lastRollOver;
            while (element != null)
            {
                _rollOutChain.Add(element);
                element = element.parent;
            }

            touch.lastRollOver = touch.target;

            string? cursorName = cursor;
            if (cursorName == null)
            {
                element = touch.target;
                while (element != null)
                {
                    if (element.cursor != null)
                    {
                        cursorName = element.cursor;
                        break;
                    }
                    element = element.parent;
                }
            }

            element = touch.target;
            while (element != null)
            {
                int idx = _rollOutChain.IndexOf(element);
                if (idx != -1)
                {
                    _rollOutChain.RemoveRange(idx, _rollOutChain.Count - idx);
                    break;
                }
                _rollOverChain.Add(element);
                element = element.parent;
            }

            for (int i = 0; i < _rollOutChain.Count; i++)
            {
                element = _rollOutChain[i];
                if (element.stage != null)
                    element.DispatchEvent("onRollOut", null);
            }
            _rollOutChain.Clear();

            for (int i = 0; i < _rollOverChain.Count; i++)
            {
                element = _rollOverChain[i];
                if (element.stage != null)
                    element.DispatchEvent("onRollOver", null);
            }
            _rollOverChain.Clear();

            if (cursorName != _currentCursor)
                _ChangeCursor(cursorName);
        }

        public override void Dispose()
        {
            UnhookInputEvents();
            Timers.inst.Remove(RunTextureCollector);
            base.Dispose();
            _toCollectTextures.Clear();
            ResetInputState();
            if (_inst == this)
                _inst = null;
        }

        /// <summary>Resets singleton and static pools between tests.</summary>
        internal static void ResetForTests()
        {
            if (_inst != null)
            {
                Stage old = _inst;
                _inst = null;
                if (!old.isDisposed)
                    old.Dispose();
            }
            Timers.ResetStatics();
            TweenManager.ResetStatics();
            FontManager.Clear();
            HtmlPageContext.ResetStatics();
            StageEngine.ResetStatics();
            StageCamera.ResetStatics();
            CaptureCamera.ResetForTests();
            FairyOverlayLayer.ResetForTests();
            UIPackage.ResetStatics();
            UIObjectFactory.Clear();
            UIContentScaler.ResetStatics();
            UIConfig.ClearResourceRefs();
            GRoot.ResetStatics();
            NTexture.DisposeEmpty();
            UpdateContext.ResetStatics();
            EventContext.ResetPool();
            HitTestContext.ResetForTests();
            FairyScreen.ClearOverride();
            FairyTime.ClearOverrideForTests();
            DisplayObject._gInstanceCounter = 0;
            _keyboard = null;
            _keyboardOpened = false;
            _keyboardInput = false;
            _touchScreen = false;
            _clickTestThreshold = 10;
            BaseFont.textRebuildFlag = false;
        }
    }

    internal sealed class TouchInfo
    {
        public float x;
        public float y;
        public int touchId;
        public int clickCount;
        public KeyCode keyCode;
        public char character;
        public EventModifiers modifiers;
        public float mouseWheelDelta;
        public int button;

        public float downX;
        public float downY;
        public float downTime;
        public int downFrame;
        public bool began;
        public bool clickCancelled;
        public float lastClickTime;
        public float lastClickX;
        public float lastClickY;
        public int lastClickButton;
        public float holdTime;
        public DisplayObject? target;
        public readonly List<DisplayObject> downTargets = new();
        public DisplayObject? lastRollOver;
        public readonly List<EventDispatcher?> touchMonitors = new();
        public readonly InputEvent evt = new();

        private static readonly List<EventBridge> sHelperChain = new();

        public TouchInfo()
        {
            Reset();
        }

        public void Reset()
        {
            touchId = -1;
            x = 0f;
            y = 0f;
            clickCount = 0;
            button = -1;
            keyCode = KeyCode.Unknown;
            character = '\0';
            modifiers = EventModifiers.None;
            mouseWheelDelta = 0f;
            lastClickTime = 0f;
            began = false;
            target = null;
            downTargets.Clear();
            lastRollOver = null;
            clickCancelled = false;
            touchMonitors.Clear();
        }

        public void UpdateEvent()
        {
            evt.touchId = touchId;
            evt.x = x;
            evt.y = y;
            evt.clickCount = clickCount;
            evt.keyCode = keyCode;
            evt.character = character;
            evt.modifiers = modifiers;
            evt.mouseWheelDelta = mouseWheelDelta;
            evt.button = button;
            evt.holdTime = holdTime;
        }

        public void Begin()
        {
            began = true;
            clickCancelled = false;
            downX = x;
            downY = y;
            downTime = FairyTime.unscaledTime;
            downFrame = FairyTime.frameCount;
            holdTime = 0f;

            downTargets.Clear();
            if (target != null)
            {
                downTargets.Add(target);
                DisplayObject? obj = target;
                while (obj != null)
                {
                    downTargets.Add(obj);
                    obj = obj.parent;
                }
            }
        }

        public void Move()
        {
            if (began)
                holdTime = (FairyTime.frameCount - downFrame) == 1 ? (1f / 60f) : (FairyTime.unscaledTime - downTime);

            UpdateEvent();

            if (Mathf.Abs(x - downX) > 50f || Mathf.Abs(y - downY) > 50f)
                clickCancelled = true;

            if (touchMonitors.Count > 0)
            {
                int len = touchMonitors.Count;
                for (int i = 0; i < len; i++)
                {
                    EventDispatcher? e = touchMonitors[i];
                    if (e != null)
                    {
                        if (e is DisplayObject dobj && dobj.stage == null)
                            continue;
                        if (e is IGObjectEventNode node && !node.IsOnStage)
                            continue;
                        e.GetChainBridges("onTouchMove", sHelperChain, false);
                    }
                }

                Stage.inst.BubbleEvent("onTouchMove", evt, sHelperChain);
                sHelperChain.Clear();
            }
            else
            {
                Stage.inst.DispatchEvent("onTouchMove", evt);
            }
        }

        public void End()
        {
            began = false;

            if (downTargets.Count == 0
                || clickCancelled
                || Mathf.Abs(x - downX) > Stage._clickTestThreshold
                || Mathf.Abs(y - downY) > Stage._clickTestThreshold)
            {
                clickCancelled = true;
                lastClickTime = 0f;
                clickCount = 1;
            }
            else
            {
                if (FairyTime.unscaledTime - lastClickTime < 0.35f
                    && Mathf.Abs(x - lastClickX) < Stage._clickTestThreshold
                    && Mathf.Abs(y - lastClickY) < Stage._clickTestThreshold
                    && lastClickButton == button)
                {
                    clickCount = clickCount == 2 ? 1 : clickCount + 1;
                }
                else
                {
                    clickCount = 1;
                }

                lastClickTime = FairyTime.unscaledTime;
                lastClickX = x;
                lastClickY = y;
                lastClickButton = button;
            }

            holdTime = (FairyTime.frameCount - downFrame) == 1 ? (1f / 60f) : (FairyTime.unscaledTime - downTime);
            UpdateEvent();

            DisplayObject dispatchTarget = target ?? Stage.inst;
            if (touchMonitors.Count > 0)
            {
                int len = touchMonitors.Count;
                for (int i = 0; i < len; i++)
                {
                    EventDispatcher? e = touchMonitors[i];
                    if (e != null)
                        e.GetChainBridges("onTouchEnd", sHelperChain, false);
                }

                dispatchTarget.BubbleEvent("onTouchEnd", evt, sHelperChain);
                touchMonitors.Clear();
                sHelperChain.Clear();
            }
            else
            {
                dispatchTarget.BubbleEvent("onTouchEnd", evt);
            }
        }

        public DisplayObject? ClickTest()
        {
            if (clickCancelled || downTargets.Count == 0)
            {
                downTargets.Clear();
                return null;
            }

            DisplayObject obj = downTargets[0];
            if (obj.stage != null)
            {
                downTargets.Clear();
                return obj;
            }

            DisplayObject? cur = target;
            while (cur != null)
            {
                if (downTargets.Contains(cur) && cur.stage != null)
                    break;
                cur = cur.parent;
            }

            downTargets.Clear();
            return cur;
        }
    }
}
