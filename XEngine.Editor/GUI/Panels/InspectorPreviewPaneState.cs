// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using XEngine.PaperUI;

namespace XEngine.Editor.GUI.Panels;

internal readonly record struct PreviewPaneSnapshot(float PreferredBodyHeight, bool Expanded);
internal readonly record struct PreviewPaneFit(float AuxiliaryHeight, float PropertyHeight, float HeaderHeight, float BodyHeight, float LabelsHeight = 0f)
{
    internal float FooterHeight => HeaderHeight + BodyHeight;
    internal bool HasBody => BodyHeight >= 1f;
}

internal sealed class InspectorPreviewPaneState
{
    // Explicit root decisions. 130 is a proposed XEngine body/property policy;
    // do not compute this by adding22 to Unity's min-total151.
    internal const float MinimumBodyHeight = 130f;
    internal const float PropertyMinimumHeight = 130f;
    internal const float HeaderHeight = 21f;
    // XEngine splits the equivalent 151px resize threshold into its 21px header and 130px body minimum.
    internal const float MinimumTotalHeight = HeaderHeight + MinimumBodyHeight;
    internal const float MaximumBodyHeight = 720f;
    internal const float DefaultBodyHeight = 256f;
    // Unity 7000.0.0a8 previews a Material through its UI Toolkit pane, 200 pt tall: the 21 pt
    // toolbar and this 179 pt body (PropertyEditor.m_CachedPreviewHeight).
    internal const float MaterialBodyHeight = 179f;
    private bool _heightCustomized;
    public float PreferredBodyHeight { get; private set; } = DefaultBodyHeight;
    public bool Expanded { get; private set; } = true;
    internal ResizeEdit? ActiveResize { get; private set; }
    internal PreviewPaneSnapshot Current => new(PreferredBodyHeight, Expanded);
    internal PreviewPaneSnapshot ForPersistence => ActiveResize?.Original ?? Current;

    internal void SetPreferences(float height, bool expanded)
    {
        if (ActiveResize != null) throw new InvalidOperationException("Cancel the owning Paper first.");
        if (float.IsFinite(height))
        {
            // Adopting anything but the default sizes the pane by hand. Re-applying the height
            // already shown (collapse, restore) does not, nor does an old layout's default.
            if (MathF.Abs(height - PreferredBodyHeight) > .01f && MathF.Abs(height - DefaultBodyHeight) > .01f)
                _heightCustomized = true;
            PreferredBodyHeight = Math.Clamp(height, MinimumBodyHeight, MaximumBodyHeight);
        }
        Expanded = expanded;
    }

    /// <summary>Apply the body height Unity gives this kind of preview. Ignored once the pane was
    /// sized by hand: Unity likewise keeps a dragged size across every asset.</summary>
    internal void UseDefaultBodyHeight(float bodyHeight)
    {
        if (_heightCustomized || ActiveResize != null) return;
        PreferredBodyHeight = Math.Clamp(bodyHeight, MinimumBodyHeight, MaximumBodyHeight);
    }

    internal PreviewPaneFit Fit(float height, bool hasPreview, float auxiliaryHeight, float labelsHeight = 0f)
    {
        height = Nonnegative(height);
        float auxiliary = MathF.Min(height, Nonnegative(auxiliaryHeight));
        float labels = MathF.Min(height - auxiliary, Nonnegative(labelsHeight));
        float available = height - auxiliary - labels;
        if (!hasPreview) return new(auxiliary, available, 0f, 0f, labels);
        float header = MathF.Min(available, HeaderHeight);
        float remaining = available - header;
        float capacity = MathF.Max(0f, remaining - MathF.Min(remaining, PropertyMinimumHeight));
        float body = Expanded ? MathF.Min(PreferredBodyHeight, capacity) : 0f;
        return new(auxiliary, remaining - body, header, body, labels);
    }

    internal ResizeEdit BeginResize(float fittedBody)
    {
        if (ActiveResize != null) throw new InvalidOperationException("Resize already active.");
        return ActiveResize = new(this, Expanded ? Nonnegative(fittedBody) : 0f);
    }

    private static float Nonnegative(float value) => float.IsFinite(value) ? MathF.Max(0f, value) : 0f;

    internal sealed class ResizeEdit : IInputEditSession
    {
        private readonly InspectorPreviewPaneState _owner;
        private readonly float _baseline;
        private bool _done;
        internal PreviewPaneSnapshot Original { get; }
        internal ResizeEdit(InspectorPreviewPaneState owner, float baseline)
        { _owner = owner; _baseline = baseline; Original = owner.Current; }
        private bool IsCurrent => !_done && ReferenceEquals(_owner.ActiveResize, this);
        public void Apply(Action mutation) { if (IsCurrent) mutation(); }
        internal void MoveFromTotalDelta(float deltaY)
        {
            if (!IsCurrent || !float.IsFinite(deltaY)) return;
            if (deltaY == 0f)
            {
                _owner.PreferredBodyHeight = Original.PreferredBodyHeight;
                _owner.Expanded = Original.Expanded;
                return;
            }

            // Unity's resize value includes the header. It snaps a short preview to
            // the 151px minimum, or collapses below half that total height, while
            // retaining the old preference when the drag reaches zero.
            float bodyHeight = MathF.Max(0f, _baseline - deltaY);
            float totalHeight = HeaderHeight + bodyHeight;
            if (totalHeight < MinimumTotalHeight)
            {
                bool collapsed = totalHeight < MinimumTotalHeight * 0.5f;
                _owner.Expanded = !collapsed;
                _owner.PreferredBodyHeight = collapsed ? Original.PreferredBodyHeight : MinimumBodyHeight;
                return;
            }

            _owner.Expanded = true;
            _owner.PreferredBodyHeight = Math.Clamp(bodyHeight, MinimumBodyHeight, MaximumBodyHeight);
        }
        public void Complete(bool cancel)
        {
            if (!IsCurrent) return;
            _done = true;
            if (cancel) { _owner.PreferredBodyHeight = Original.PreferredBodyHeight; _owner.Expanded = Original.Expanded; }
            // Only a drag that changed the height counts as sizing the pane by hand.
            else if (_owner.PreferredBodyHeight != Original.PreferredBodyHeight) _owner._heightCustomized = true;
            _owner.ActiveResize = null;
        }
    }
}
