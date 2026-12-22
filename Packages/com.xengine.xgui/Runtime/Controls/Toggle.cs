using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Binary selectable control with optional checkmark Graphic and ToggleGroup exclusivity.</summary>
[AddComponentMenu("UI/Toggle")]
public sealed class Toggle : Selectable, IPointerClickHandler, ISubmitHandler
{
    public enum ToggleTransition { None, Fade }

    [SerializeField] private bool _isOn;
    [SerializeField] private ToggleGroup? _group;
    [SerializeField] private Graphic? _graphic;
    [SerializeField] private ToggleTransition _toggleTransition = ToggleTransition.Fade;
    [SerializeField] private XEngineAction _onValueChanged = new();

    public bool IsOn { get => _isOn; set => SetIsOn(value, true); }
    public ToggleGroup? Group
    {
        get => _group;
        set
        {
            if (ReferenceEquals(_group, value)) return;
            _group?.UnregisterToggle(this);
            _group = value;
            if (EnabledInHierarchy) _group?.RegisterToggle(this);
        }
    }

    /// <summary>Optional checkmark graphic toggled visible/hidden by <see cref="IsOn"/>.</summary>
    public Graphic? Graphic
    {
        get => _graphic;
        set
        {
            _graphic = value;
            PlayCheckmarkEffect(instant: true);
        }
    }

    public ToggleTransition ToggleTransitionMode
    {
        get => _toggleTransition;
        set => _toggleTransition = value;
    }

    public XEngineAction ValueChangedAction => _onValueChanged;
    public event Action<bool>? OnValueChanged;

    public void SetIsOnWithoutNotify(bool value) => SetIsOn(value, false);

    public override void OnEnable()
    {
        base.OnEnable();
        _group?.RegisterToggle(this);
        PlayCheckmarkEffect(instant: true);
    }

    public override void OnDisable()
    {
        _group?.UnregisterToggle(this);
        base.OnDisable();
    }

    public override void OnValidate()
    {
        base.OnValidate();
        PlayCheckmarkEffect(instant: true);
    }

    public void OnPointerClick(PointerEventData e)
    {
        if (e.Button != MouseButton.Left || !IsInteractable()) return;

        // A selectable consumed the pointer even when its group's selection policy keeps it on.
        // Otherwise a Button or another click handler on an ancestor would receive the same click.
        e.Use();
        if (CanToggle()) SetIsOn(!_isOn, true);
    }

    public void OnSubmit()
    {
        if (IsInteractable() && CanToggle()) SetIsOn(!_isOn, true);
    }

    internal void SetIsOn(bool value, bool notify)
    {
        if (value && _group != null) _group.NotifyToggleOn(this, notify);
        if (_isOn == value)
        {
            PlayCheckmarkEffect(instant: false);
            return;
        }
        _isOn = value;
        PlayCheckmarkEffect(instant: false);
        if (!notify) return;
        try { OnValueChanged?.Invoke(value); } catch (Exception ex) { Debug.LogError($"[Toggle] callback on '{Name}' threw: {ex.Message}"); }
        _onValueChanged.Invoke();
    }

    private void PlayCheckmarkEffect(bool instant)
    {
        if (_graphic == null || _graphic.IsDisposed) return;
        Color c = _graphic.Color;
        float targetAlpha = _isOn ? 1f : 0f;
        if (Maths.Abs(c.A - targetAlpha) > 1e-4f || instant)
            _graphic.Color = new Color(c.R, c.G, c.B, targetAlpha);
    }

    private bool CanToggle() => !_isOn || _group == null || _group.CanTurnOff(this);
}

[AddComponentMenu("UI/Toggle Group")]
public sealed class ToggleGroup : UIBehaviour
{
    [SerializeField] private bool _allowSwitchOff;
    [SerializeIgnore] private readonly List<Toggle> _toggles = new();

    public bool AllowSwitchOff { get => _allowSwitchOff; set => _allowSwitchOff = value; }

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public void RegisterToggle(Toggle toggle)
    {
        if (toggle == null) return;
        if (!_toggles.Contains(toggle)) _toggles.Add(toggle);
        if (toggle.IsOn) NotifyToggleOn(toggle, sendCallback: true);
    }

    public void UnregisterToggle(Toggle toggle) => _toggles.Remove(toggle);

    public void NotifyToggleOn(Toggle source, bool sendCallback = true)
    {
        for (int i = 0; i < _toggles.Count; i++)
            if (!ReferenceEquals(_toggles[i], source) && _toggles[i].IsOn)
                _toggles[i].SetIsOn(false, sendCallback);
    }

    public bool AnyTogglesOn()
    {
        for (int i = 0; i < _toggles.Count; i++)
            if (_toggles[i].IsOn) return true;
        return false;
    }

    public Toggle? GetFirstActiveToggle()
    {
        for (int i = 0; i < _toggles.Count; i++)
            if (_toggles[i].IsOn) return _toggles[i];
        return null;
    }

    public IEnumerable<Toggle> ActiveToggles()
    {
        for (int i = 0; i < _toggles.Count; i++)
            if (_toggles[i].IsOn) yield return _toggles[i];
    }

    public void SetAllTogglesOff(bool sendCallback = true)
    {
        bool prevAllow = _allowSwitchOff;
        _allowSwitchOff = true;
        try
        {
            for (int i = 0; i < _toggles.Count; i++)
                if (_toggles[i].IsOn) _toggles[i].SetIsOn(false, sendCallback);
        }
        finally
        {
            _allowSwitchOff = prevAllow;
        }
    }

    public void EnsureValidState()
    {
        if (!_allowSwitchOff && !AnyTogglesOn() && _toggles.Count > 0)
        {
            _toggles[0].SetIsOn(true, notify: true);
            NotifyToggleOn(_toggles[0], sendCallback: true);
            return;
        }

        Toggle? firstActive = null;
        for (int i = 0; i < _toggles.Count; i++)
        {
            if (!_toggles[i].IsOn) continue;
            if (firstActive == null) firstActive = _toggles[i];
            else _toggles[i].SetIsOn(false, notify: true);
        }
    }

    internal void Register(Toggle toggle) => RegisterToggle(toggle);
    internal void Unregister(Toggle toggle) => UnregisterToggle(toggle);
    internal bool CanTurnOff(Toggle toggle) => _allowSwitchOff || !_toggles.Contains(toggle) || CountOn() > 1;
    private int CountOn() { int count = 0; for (int i = 0; i < _toggles.Count; i++) if (_toggles[i].IsOn) count++; return count; }
}
