using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Action-aware UI input module mirroring Unity's <c>InputSystemUIInputModule</c>.
/// Bridges <see cref="InputAction"/> bindings (Move/Submit/Cancel) with the host
/// <see cref="EventSystem"/> while preserving pointer/touch/gamepad dispatch during pauses
/// (<c>Time.TimeScale == 0</c>).
/// </summary>
[AddComponentMenu("UI/Input System UI Input Module")]
public sealed class InputSystemUIInputModule : PointerInputModule
{
    [SerializeField] private bool _processPointer = true;
    [SerializeField] private bool _processKeyboard = true;
    [SerializeField] private float _moveRepeatDelay = 0.5f;
    [SerializeField] private float _moveRepeatRate = 0.1f;

    [SerializeIgnore] private InputAction? _moveAction;
    [SerializeIgnore] private InputAction? _submitAction;
    [SerializeIgnore] private InputAction? _cancelAction;
    [SerializeIgnore] private MoveDirection _lastMoveDir;
    [SerializeIgnore] private bool _hasHeldMove;
    [SerializeIgnore] private float _nextMoveTime;

    public bool ProcessPointer { get => _processPointer; set => _processPointer = value; }
    public bool ProcessKeyboard { get => _processKeyboard; set => _processKeyboard = value; }
    public float MoveRepeatDelay { get => _moveRepeatDelay; set => _moveRepeatDelay = Maths.Max(0.01f, value); }
    public float MoveRepeatRate { get => _moveRepeatRate; set => _moveRepeatRate = Maths.Max(0.01f, value); }

    public InputAction? MoveAction { get => _moveAction; set => _moveAction = value; }
    public InputAction? SubmitAction { get => _submitAction; set => _submitAction = value; }
    public InputAction? CancelAction { get => _cancelAction; set => _cancelAction = value; }

    public override void Process(EventSystem eventSystem)
    {
        float now = Time.UnscaledTotalTime;
        EventSystemInputMode mode = EventSystemInputMode.None;
        if (_processPointer) mode |= EventSystemInputMode.Pointer;
        bool hasCustomActions = _moveAction != null || _submitAction != null || _cancelAction != null;
        if (_processKeyboard && !hasCustomActions) mode |= EventSystemInputMode.Keyboard;

        if (mode != EventSystemInputMode.None)
            eventSystem.ProcessInput(mode, now);

        if (_processKeyboard && hasCustomActions)
            ProcessCustomActions(eventSystem, now);
    }

    private void ProcessCustomActions(EventSystem eventSystem, float now)
    {
        GameObject? selected = eventSystem.Selected;
        if (selected is not { IsDisposed: false }) return;

        if (_submitAction != null && _submitAction.WasPressedThisFrame())
            EventSystem.ExecuteHierarchy<ISubmitHandler>(selected, static h => h.OnSubmit());

        if (_cancelAction != null && _cancelAction.WasPressedThisFrame())
        {
            if (EventSystem.ExecuteHierarchy<ICancelHandler>(selected, static h => h.OnCancel()) == null)
                eventSystem.SetSelected(null);
            return;
        }

        if (_moveAction == null) return;
        Float2 vec = _moveAction.ReadValue<Float2>();
        float absX = Maths.Abs(vec.X);
        float absY = Maths.Abs(vec.Y);
        if (Maths.Max(absX, absY) < eventSystem.GamepadNavigationThreshold)
        {
            _hasHeldMove = false;
            return;
        }

        MoveDirection dir = absX >= absY
            ? (vec.X < 0f ? MoveDirection.Left : MoveDirection.Right)
            : (vec.Y < 0f ? MoveDirection.Down : MoveDirection.Up);

        if (!_hasHeldMove || dir != _lastMoveDir)
        {
            _hasHeldMove = true;
            _lastMoveDir = dir;
            _nextMoveTime = now + _moveRepeatDelay;
            EventSystem.ExecuteHierarchy<IMoveHandler>(selected, h => h.OnMove(dir));
        }
        else if (now >= _nextMoveTime)
        {
            _nextMoveTime = now + _moveRepeatRate;
            EventSystem.ExecuteHierarchy<IMoveHandler>(selected, h => h.OnMove(dir));
        }
    }
}
