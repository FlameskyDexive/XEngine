using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.Core;

/// <summary>One active Scene look gesture. The GUI and window events run on the same thread.</summary>
internal sealed class SceneLookInput
{
    // A remote client can keep sending absolute positions after GLFW recenters
    // the cursor. Require a short run of matching, slowly changing offsets.
    private const int MinOffsetPixels = 24;
    private const int MaxStepPixels = 32;
    private const int RequiredSamples = 3;
    private const int DetectionWindowMs = 65;

    private static SceneLookInput? s_active;
    private static nint s_rightWindow;
    private static Int2? s_press;
    private nint _window;
    private Int2? _origin;
    private Int2? _sample;
    private Int2 _first, _last, _baseline;
    private Float2 _pending;
    private int _samples;
    private long _started;
    private bool _absolute;
    private bool _relative;

    // Capture the last real move in each pump. GLFW's own recenter events cannot be
    // used as a position sample, even if they arrive on a different frame.
    internal static void Message(nint window, uint message, nint packed)
    {
        const uint move = 0x200, down = 0x204, doubleClick = 0x206;
        if (message is not (move or down or doubleClick)) return;
        if (message == move && (s_active == null || s_active._relative || window != s_active._window)) return;
        var main = Window.InternalWindow;
        if (main == null || (main.Native?.Win32?.Hwnd ?? 0) != window) return;
        var size = main.Size;
        int x = unchecked((short)(long)packed) - size.X / 2;
        int y = unchecked((short)((long)packed >> 16)) - size.Y / 2;
        if (message != move)
        {
            s_rightWindow = window;
            s_press = new Int2(x, y);
        }
        else if (x != 0 || y != 0)
            s_active!._sample = new Int2(x, y);
    }

    internal void Begin(bool zooming)
    {
        End();
        _window = s_rightWindow;
        _origin = s_press;
        s_press = null;
        // Alt + RMB zoom depends on every frame's delta, including short flicks.
        _relative = zooming;
        s_active = this;
    }

    internal void End()
    {
        if (s_active == this) s_active = null;
        _sample = null;
        _origin = null;
        _samples = 0;
        _pending = Float2.Zero;
        _absolute = _relative = false;
    }

    private static int MaxAxis(Int2 v) => Math.Max(Math.Abs(v.X), Math.Abs(v.Y));

    internal Float2 Read(Float2 raw)
    {
        if (_relative) return raw;
        Int2? sample = _sample;
        _sample = null;
        return Resolve(raw, sample, Environment.TickCount64);
    }

    // Only test the beginning of a drag. A rapid local sweep later in a gesture
    // must never turn on absolute input. Unconfirmed deltas are returned intact.
    private Float2 Resolve(Float2 raw, Int2? sample, long now)
    {
        if (_relative) return raw;
        if (_absolute)
        {
            if (sample is not Int2 current) return Float2.Zero;
            Int2 change = current - _last;
            _last = current;
            return new Float2(change.X, change.Y);
        }

        if (_samples != 0 && now - _started > DetectionWindowMs)
            return UseRelative(raw);
        if (sample is not Int2 pos)
            return raw.X == 0 && raw.Y == 0 ? Float2.Zero : UseRelative(raw);

        int distance = MaxAxis(pos);
        if (distance < MinOffsetPixels || Math.Abs(raw.X - pos.X) > 1 || Math.Abs(raw.Y - pos.Y) > 1)
            return UseRelative(raw);
        if (_samples == 0)
        {
            // A genuine fast local motion usually starts far from the button-down
            // position after the warp. Do not hold it for classification.
            if (_origin is Int2 start && MaxAxis(pos - start) > Math.Max(MinOffsetPixels, distance / 2))
                return UseRelative(raw);
            _started = now;
            _first = pos;
            _baseline = _origin ?? pos;
        }
        else if (MaxAxis(pos - _last) > Math.Min(MaxStepPixels, distance / 3))
            return UseRelative(raw);

        // Steady local motion can repeatedly land at the same offset after each
        // warp. Require a changing path before treating offsets as positions.
        if (_samples == RequiredSamples - 1 && pos == _first && _last == _first)
            return UseRelative(raw);

        _last = pos;
        _pending += raw;
        if (++_samples < RequiredSamples) return Float2.Zero;
        _absolute = true;
        _pending = Float2.Zero;
        Int2 initial = pos - _baseline;
        return new Float2(initial.X, initial.Y);
    }

    private Float2 UseRelative(Float2 raw)
    {
        _relative = true;
        // Samples buffered while testing for remote-desktop absolute offsets hold raw distances
        // from the window center (often hundreds of pixels from pre-warp WM_MOUSEMOVE). Never
        // dump a large center-offset spike into the camera when falling back to relative mode.
        Float2 pending = _pending;
        _pending = Float2.Zero;
        if (_samples > 0 && MathF.Max(MathF.Abs(pending.X), MathF.Abs(pending.Y)) > MaxStepPixels)
            return raw;
        return raw + pending;
    }

    // Preserve only small genuine flicks that end before classification completes; drop pre-warp spikes.
    internal Float2 Finish()
    {
        if (_samples > 0 && MathF.Max(MathF.Abs(_pending.X), MathF.Abs(_pending.Y)) > MaxStepPixels)
            return Float2.Zero;
        return _pending;
    }
}
