using System;
using System.Numerics;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Vector;

namespace XEngine.OrigamiUI;

/// <summary>Opt-in slider chrome. Geometry is in logical pixels; thumb centers must move
/// linearly with t. Drawing and pointer mapping use the same geometry. Implementations must
/// be immutable or change PaintVersion when their private paint inputs change.</summary>
public interface IOrigamiSliderSkin
{
    object? PaintDependency { get; }
    uint PaintVersion { get; }
    Rect GetThumbRect(Rect row, float t, bool vertical);
    void Draw(Canvas canvas, in SliderSkinContext context);
}

public readonly record struct SliderSkinContext(Rect Row, Rect Thumb, float T,
    bool Active, bool Hovered, bool Focused, bool Interactive, bool Vertical, float DpiScale);

public sealed partial class SliderBuilder<T> where T : struct, INumber<T>
{
    private const string SkinBindingKey = "sl_skin_binding";
    private IOrigamiSliderSkin? _skin;

    /// <summary>Use supplied chrome without generic fill, glow, size animation or tooltip.
    /// Pressing a thumb preserves the grab offset; pressing the track jumps immediately.
    /// Drag lifecycle hooks bracket the press/release, including a track click.</summary>
    public SliderBuilder<T> Skin(IOrigamiSliderSkin skin) { _skin = skin ?? throw new ArgumentNullException(nameof(skin)); return this; }

    private void ConfigureSkin(ElementBuilder track, T value, bool interactive)
    {
        var binding = _paper.GetElementStorage<SkinBinding?>(track._handle, SkinBindingKey);
        if (binding == null)
        {
            binding = new SkinBinding();
            _paper.SetElementStorage(track._handle, SkinBindingKey, binding);
        }
        if (!ReferenceEquals(binding.BoundSkin, _skin) || !interactive
            || (!_paper.IsPointerDown(PaperMouseBtn.Left) && !_paper.IsPointerReleased(PaperMouseBtn.Left)))
            binding.Cancel();
        binding.BoundSkin = _skin;
        binding.Owner = this;
        binding.Value = value;
        if (interactive)
            track.TabIndex(0).OnPress(binding.Press)
                .OnHeld(binding.Held).OnRelease(binding.Release);
    }

    private void PaintSkin(double t, bool hovered, bool interactive)
    {
        var handle = _paper.CurrentParent;
        var binding = _paper.GetElementStorage<SkinBinding>(handle, SkinBindingKey);
        binding.Context = new SliderSkinContext(default, default, (float)t,
            interactive && binding.Pressed, hovered, _paper.IsElementFocused(handle.Data.ID),
            interactive, _vertical, _paper.DisplayFramebufferScale.X);
        ulong version = unchecked((uint)BitConverter.SingleToInt32Bits((float)t))
            | (binding.Context.Active ? 1UL << 32 : 0)
            | (hovered ? 1UL << 33 : 0)
            | (binding.Context.Focused ? 1UL << 34 : 0)
            | (interactive ? 1UL << 35 : 0)
            | (_vertical ? 1UL << 36 : 0);
        ulong detail = _skin!.PaintVersion
            | (ulong)unchecked((uint)BitConverter.SingleToInt32Bits(binding.Context.DpiScale)) << 32;
        _paper.DrawVersioned(ref handle, "origami.slider.skin", version, detail,
            _skin, _skin.PaintDependency, binding.Paint);
    }

    // Element storage owns this binding and its cached delegates. Paper removes it when the
    // element disappears. Rebinding avoids new event/draw closures on every skinned frame.
    private sealed class SkinBinding
    {
        public SliderBuilder<T>? Owner;
        public IOrigamiSliderSkin? BoundSkin;
        public T Value;
        public bool Pressed;
        public SliderSkinContext Context;
        private double _anchorT, _anchorPointer;
        public readonly Action<ClickEvent> Press, Held, Release;
        public readonly Action<Canvas, Rect> Paint;

        public SkinBinding()
        {
            Press = OnPress; Held = OnHeld; Release = OnRelease; Paint = OnPaint;
        }

        public void Cancel()
        {
            if (!Pressed) return;
            Pressed = false;
            Owner?._onDragEnd?.Invoke();
        }

        private double Axis(Float2 point) => Owner!._vertical ? point.Y : point.X;
        private double Center(Rect rect) => Owner!._vertical
            ? rect.Min.Y + rect.Size.Y * .5 : rect.Min.X + rect.Size.X * .5;
        private double Travel(Rect row) => Center(Owner!._skin!.GetThumbRect(row, 1, Owner._vertical))
            - Center(Owner._skin.GetThumbRect(row, 0, Owner._vertical));

        private void SetT(double t, bool final = false)
        {
            var o = Owner!;
            T value = SliderInternal.TToValue<T>(t, o._min, o._max, o._logarithmic);
            if (o._step.HasValue && (o._snapWhileDragging || final))
                value = SliderInternal.Snap(value, o._min, o._step.Value);
            Value = SliderInternal.Clamp(value, o._min, o._max);
            o._setter(Value);
        }

        private void OnPress(ClickEvent e)
        {
            if (e.Button != PaperMouseBtn.Left) return;
            e.StopPropagation();
            var o = Owner!;
            _anchorPointer = Axis(e.PointerPosition);
            _anchorT = SliderInternal.ValueToT(Value, o._min, o._max, o._logarithmic);
            var thumb = o._skin!.GetThumbRect(e.ElementRect, (float)_anchorT, o._vertical);
            bool inside = e.PointerPosition.X >= thumb.Min.X && e.PointerPosition.X <= thumb.Max.X
                && e.PointerPosition.Y >= thumb.Min.Y && e.PointerPosition.Y <= thumb.Max.Y;
            if (!inside)
            {
                double travel = Travel(e.ElementRect);
                _anchorT = travel != 0 ? (_anchorPointer - Center(o._skin.GetThumbRect(e.ElementRect, 0, o._vertical))) / travel : 0;
            }
            Pressed = true;
            o._onDragStart?.Invoke();
            if (!inside) SetT(_anchorT);
        }

        private void Update(ClickEvent e, bool final)
        {
            double travel = Travel(e.ElementRect);
            SetT(_anchorT + (travel != 0 ? (Axis(e.PointerPosition) - _anchorPointer) / travel : 0), final);
        }
        private void OnHeld(ClickEvent e)
        {
            if (!Pressed) return;
            e.StopPropagation(); Update(e, false);
        }
        private void OnRelease(ClickEvent e)
        {
            if (!Pressed) return;
            e.StopPropagation(); Update(e, true); Pressed = false; Owner!._onDragEnd?.Invoke();
        }
        private void OnPaint(Canvas canvas, Rect row)
        {
            var context = Context with { Row = row, Thumb = Owner!._skin!.GetThumbRect(row, Context.T, Context.Vertical) };
            Owner._skin.Draw(canvas, in context);
        }
    }
}
