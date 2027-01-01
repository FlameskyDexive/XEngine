// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Runtime.UI;

/// <summary>
/// Adapts a UI container <see cref="RectTransform"/> to the current display safe area and physical
/// cutout bounds (<see cref="Screen.SafeArea"/> / <see cref="Screen.Cutouts"/>). Defaults to
/// resolution-independent normalized anchors (<see cref="SafeAreaApplyMode.Anchors"/>), supports
/// per-edge conformance, symmetric horizontal/vertical notch balancing, cutout-only avoidance,
/// extra design-unit padding, nested non-fullscreen parents, and live Editor Device Simulator updates.
/// </summary>
[AddComponentMenu("UI/Layout/Safe Area Fitter")]
public sealed class SafeAreaFitter : UIBehaviour, ILayoutSelfController
{
    [SerializeField] private SafeAreaApplyMode _applyMode = SafeAreaApplyMode.Anchors;
    [SerializeField] private bool _conformLeft = true;
    [SerializeField] private bool _conformRight = true;
    [SerializeField] private bool _conformTop = true;
    [SerializeField] private bool _conformBottom = true;
    [SerializeField] private bool _symmetricX;
    [SerializeField] private bool _symmetricY;
    [SerializeField] private bool _cutoutsOnly;
    [SerializeField] private Float4 _extraPadding;

    public SafeAreaApplyMode ApplyMode
    {
        get => _applyMode;
        set => SetField(ref _applyMode, value, UIDirtyFlags.Layout);
    }

    public bool ConformLeft
    {
        get => _conformLeft;
        set => SetField(ref _conformLeft, value, UIDirtyFlags.Layout);
    }

    public bool ConformRight
    {
        get => _conformRight;
        set => SetField(ref _conformRight, value, UIDirtyFlags.Layout);
    }

    public bool ConformTop
    {
        get => _conformTop;
        set => SetField(ref _conformTop, value, UIDirtyFlags.Layout);
    }

    public bool ConformBottom
    {
        get => _conformBottom;
        set => SetField(ref _conformBottom, value, UIDirtyFlags.Layout);
    }

    /// <summary>Convenience toggle controlling both <see cref="ConformLeft"/> and <see cref="ConformRight"/>.</summary>
    public bool ConformX
    {
        get => _conformLeft || _conformRight;
        set
        {
            bool changed = _conformLeft != value || _conformRight != value;
            _conformLeft = value;
            _conformRight = value;
            if (changed) MarkDirty(UIDirtyFlags.Layout);
        }
    }

    /// <summary>Convenience toggle controlling both <see cref="ConformTop"/> and <see cref="ConformBottom"/>.</summary>
    public bool ConformY
    {
        get => _conformTop || _conformBottom;
        set
        {
            bool changed = _conformTop != value || _conformBottom != value;
            _conformTop = value;
            _conformBottom = value;
            if (changed) MarkDirty(UIDirtyFlags.Layout);
        }
    }

    /// <summary>Balances horizontal insets using <c>max(Left, Right)</c> so landscape HUD stays centered.</summary>
    public bool SymmetricX
    {
        get => _symmetricX;
        set => SetField(ref _symmetricX, value, UIDirtyFlags.Layout);
    }

    /// <summary>Balances vertical insets using <c>max(Top, Bottom)</c>.</summary>
    public bool SymmetricY
    {
        get => _symmetricY;
        set => SetField(ref _symmetricY, value, UIDirtyFlags.Layout);
    }

    /// <summary>When true, avoids only physical display cutouts (<see cref="Screen.Cutouts"/>) instead of soft system bars.</summary>
    public bool CutoutsOnly
    {
        get => _cutoutsOnly;
        set => SetField(ref _cutoutsOnly, value, UIDirtyFlags.Layout);
    }

    /// <summary>Additional layout-unit margin applied inside the safe rectangle: (Left, Bottom, Right, Top).</summary>
    public Float4 ExtraPadding
    {
        get => _extraPadding;
        set => SetField(ref _extraPadding, value, UIDirtyFlags.Layout);
    }

    public SafeAreaEdges EffectiveEdges
    {
        get
        {
            SafeAreaEdges edges = SafeAreaEdges.None;
            if (_conformLeft) edges |= SafeAreaEdges.Left;
            if (_conformRight) edges |= SafeAreaEdges.Right;
            if (_conformTop) edges |= SafeAreaEdges.Top;
            if (_conformBottom) edges |= SafeAreaEdges.Bottom;
            return edges;
        }
    }

    public SafeAreaConformOptions ResolveOptions() => new(
        EffectiveEdges,
        _applyMode,
        _symmetricX,
        _symmetricY,
        _cutoutsOnly,
        _extraPadding);

    public override void OnEnable()
    {
        base.OnEnable();
        Window.SafeAreaChanged += OnWindowSafeAreaChanged;
        Screen.SafeAreaChanged += OnScreenSafeAreaChanged;
        Screen.OrientationChanged += OnOrientationChanged;
        MarkDirty(UIDirtyFlags.Layout);
    }

    public override void OnDisable()
    {
        Window.SafeAreaChanged -= OnWindowSafeAreaChanged;
        Screen.SafeAreaChanged -= OnScreenSafeAreaChanged;
        Screen.OrientationChanged -= OnOrientationChanged;
        base.OnDisable();
    }

    public override void OnValidate()
    {
        base.OnValidate();
        MarkDirty(UIDirtyFlags.Layout);
    }

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void ApplyLayout(in Rect parentRect)
    {
        RectTransform? rt = GameObject.RectTransform;
        if (rt == null) return;

        SafeAreaLayout.Apply(rt, GetCanvas(), parentRect, ResolveOptions());
    }

    private void OnWindowSafeAreaChanged(WindowSafeArea _)
        => MarkDirty(UIDirtyFlags.Layout);

    private void OnScreenSafeAreaChanged(Rect _)
        => MarkDirty(UIDirtyFlags.Layout);

    private void OnOrientationChanged(ScreenOrientation _)
        => MarkDirty(UIDirtyFlags.Layout);
}
