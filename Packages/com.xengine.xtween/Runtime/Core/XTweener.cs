// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>Strategy that performs arithmetic, interpolation, snapping, and speed calculation for a tweened value type.</summary>
public interface IXTweenPlugin<TValue>
{
    TValue Add(TValue a, TValue b);
    TValue Subtract(TValue a, TValue b);
    TValue Scale(TValue delta, float factor);
    TValue Evaluate(TValue start, TValue end, float easedProgress, int incrementalCycles, bool snapping);
    float MeasureDistance(TValue start, TValue end);
}

/// <summary>Typed pooled tweener animating a getter/setter pair with full XTween features.</summary>
public sealed class XTweener<TValue> : XTweenBase
{
    private static readonly Stack<XTweener<TValue>> s_pool = new(32);

    private Func<TValue>? _getter;
    private Action<TValue>? _setter;
    private IXTweenPlugin<TValue>? _plugin;
    private TValue _startValue = default!;
    private TValue _endValue = default!;
    private TValue _rawEndValue = default!;
    private bool _captured;

    internal static XTweener<TValue> Rent(
        Func<TValue> getter,
        Action<TValue> setter,
        TValue endValue,
        float duration,
        IXTweenPlugin<TValue> plugin)
    {
        XTweener<TValue> tween = s_pool.Count > 0 ? s_pool.Pop() : new XTweener<TValue>();
        tween.ResetBase();
        tween._getter = getter;
        tween._setter = setter;
        tween._plugin = plugin;
        tween._rawEndValue = endValue;
        tween._endValue = endValue;
        tween._duration = MathF.Max(0f, duration);
        tween._captured = false;
        tween._isActive = true;
        return tween;
    }

    /// <summary>Changes the target end value dynamically (preserving current progress if already started).</summary>
    public XTweener<TValue> ChangeEndValue(TValue newEndValue, float newDuration = -1f, bool snapStartToCurrent = false)
    {
        _rawEndValue = newEndValue;
        if (newDuration >= 0f)
            _duration = MathF.Max(0f, newDuration);
        if (_captured && _getter != null && _plugin != null)
        {
            if (snapStartToCurrent)
                _startValue = _getter();
            _endValue = _isRelative ? _plugin.Add(_startValue, newEndValue) : newEndValue;
        }
        return this;
    }

    internal override void OnStartInternal()
    {
        if (_captured || _getter == null || _setter == null || _plugin == null)
            return;

        TValue current = _getter();
        if (_isFrom)
        {
            TValue fromVal = _isRelative ? _plugin.Add(current, _rawEndValue) : _rawEndValue;
            _startValue = fromVal;
            _endValue = current;
            if (_fromSetImmediately)
                _setter(_startValue);
        }
        else
        {
            _startValue = current;
            _endValue = _isRelative ? _plugin.Add(current, _rawEndValue) : _rawEndValue;
        }

        if (_isSpeedBased && _duration > 0f)
        {
            float dist = _plugin.MeasureDistance(_startValue, _endValue);
            _duration = dist > 0f ? dist / _duration : 0f;
        }

        _captured = true;
    }

    internal override void OnRewindInternal(bool resetStart)
    {
        if (resetStart)
            _captured = false;
    }

    internal override void OnLoopStepInternal(int completedLoopCount)
    {
    }

    internal override void ApplyEvaluatedProgress(float normalizedCycleTime, int loopIndex)
    {
        if (!_captured || _setter == null || _plugin == null)
            return;
        float eased = EvaluateLoopProgress(normalizedCycleTime, loopIndex, out int incrementalCycles);
        TValue val = _plugin.Evaluate(_startValue, _endValue, eased, incrementalCycles, _isSnapping);
        _setter(val);
    }

    internal override void OnKillInternal()
    {
    }

    internal override void RecycleToPool()
    {
        bool recyclable = _isRecyclable;
        _getter = null;
        _setter = null;
        _plugin = null;
        _startValue = default!;
        _endValue = default!;
        _rawEndValue = default!;
        _captured = false;
        ResetBase();
        if (recyclable && s_pool.Count < 1024)
            s_pool.Push(this);
    }
}

/// <summary>Built-in zero-allocation <see cref="IXTweenPlugin{TValue}"/> implementations.</summary>
public static class XTweenPlugins
{
    public static readonly IXTweenPlugin<float> Float = new FloatPlugin();
    public static readonly IXTweenPlugin<double> Double = new DoublePlugin();
    public static readonly IXTweenPlugin<int> Int = new IntPlugin();
    public static readonly IXTweenPlugin<long> Long = new LongPlugin();
    public static readonly IXTweenPlugin<uint> UInt = new UIntPlugin();
    public static readonly IXTweenPlugin<Float2> Vector2 = new Float2Plugin();
    public static readonly IXTweenPlugin<Float3> Vector3 = new Float3Plugin();
    public static readonly IXTweenPlugin<Float4> Vector4 = new Float4Plugin();
    public static readonly IXTweenPlugin<Quaternion> Quaternion = new QuaternionPlugin();
    public static readonly IXTweenPlugin<Color> Color = new ColorPlugin();
    public static readonly IXTweenPlugin<string> String = new StringPlugin();

    private sealed class FloatPlugin : IXTweenPlugin<float>
    {
        public float Add(float a, float b) => a + b;
        public float Subtract(float a, float b) => a - b;
        public float Scale(float delta, float factor) => delta * factor;
        public float MeasureDistance(float start, float end) => MathF.Abs(end - start);
        public float Evaluate(float start, float end, float t, int inc, bool snapping)
        {
            float delta = end - start;
            float val = start + delta * (t + inc);
            return snapping ? MathF.Round(val) : val;
        }
    }

    private sealed class DoublePlugin : IXTweenPlugin<double>
    {
        public double Add(double a, double b) => a + b;
        public double Subtract(double a, double b) => a - b;
        public double Scale(double delta, float factor) => delta * factor;
        public float MeasureDistance(double start, double end) => (float)Math.Abs(end - start);
        public double Evaluate(double start, double end, float t, int inc, bool snapping)
        {
            double val = start + (end - start) * (t + inc);
            return snapping ? Math.Round(val) : val;
        }
    }

    private sealed class IntPlugin : IXTweenPlugin<int>
    {
        public int Add(int a, int b) => a + b;
        public int Subtract(int a, int b) => a - b;
        public int Scale(int delta, float factor) => (int)MathF.Round(delta * factor);
        public float MeasureDistance(int start, int end) => Math.Abs((float)(end - start));
        public int Evaluate(int start, int end, float t, int inc, bool snapping)
            => (int)MathF.Round(start + (end - start) * (t + inc));
    }

    private sealed class LongPlugin : IXTweenPlugin<long>
    {
        public long Add(long a, long b) => a + b;
        public long Subtract(long a, long b) => a - b;
        public long Scale(long delta, float factor) => (long)Math.Round(delta * factor);
        public float MeasureDistance(long start, long end) => Math.Abs((float)(end - start));
        public long Evaluate(long start, long end, float t, int inc, bool snapping)
            => (long)Math.Round(start + (end - start) * (double)(t + inc));
    }

    private sealed class UIntPlugin : IXTweenPlugin<uint>
    {
        public uint Add(uint a, uint b) => a + b;
        public uint Subtract(uint a, uint b) => a - b;
        public uint Scale(uint delta, float factor) => (uint)Math.Max(0, Math.Round(delta * factor));
        public float MeasureDistance(uint start, uint end) => Math.Abs((float)((double)end - start));
        public uint Evaluate(uint start, uint end, float t, int inc, bool snapping)
            => (uint)Math.Max(0, Math.Round(start + ((double)end - start) * (t + inc)));
    }

    private sealed class Float2Plugin : IXTweenPlugin<Float2>
    {
        public Float2 Add(Float2 a, Float2 b) => a + b;
        public Float2 Subtract(Float2 a, Float2 b) => a - b;
        public Float2 Scale(Float2 delta, float factor) => delta * factor;
        public float MeasureDistance(Float2 start, Float2 end) => Float2.Distance(start, end);
        public Float2 Evaluate(Float2 start, Float2 end, float t, int inc, bool snapping)
        {
            Float2 val = start + (end - start) * (t + inc);
            return snapping ? new Float2(MathF.Round(val.X), MathF.Round(val.Y)) : val;
        }
    }

    private sealed class Float3Plugin : IXTweenPlugin<Float3>
    {
        public Float3 Add(Float3 a, Float3 b) => a + b;
        public Float3 Subtract(Float3 a, Float3 b) => a - b;
        public Float3 Scale(Float3 delta, float factor) => delta * factor;
        public float MeasureDistance(Float3 start, Float3 end) => Float3.Distance(start, end);
        public Float3 Evaluate(Float3 start, Float3 end, float t, int inc, bool snapping)
        {
            Float3 val = start + (end - start) * (t + inc);
            return snapping ? new Float3(MathF.Round(val.X), MathF.Round(val.Y), MathF.Round(val.Z)) : val;
        }
    }

    private sealed class Float4Plugin : IXTweenPlugin<Float4>
    {
        public Float4 Add(Float4 a, Float4 b) => a + b;
        public Float4 Subtract(Float4 a, Float4 b) => a - b;
        public Float4 Scale(Float4 delta, float factor) => delta * factor;
        public float MeasureDistance(Float4 start, Float4 end)
        {
            float dx = end.X - start.X;
            float dy = end.Y - start.Y;
            float dz = end.Z - start.Z;
            float dw = end.W - start.W;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz + dw * dw);
        }
        public Float4 Evaluate(Float4 start, Float4 end, float t, int inc, bool snapping)
        {
            Float4 val = start + (end - start) * (t + inc);
            return snapping
                ? new Float4(MathF.Round(val.X), MathF.Round(val.Y), MathF.Round(val.Z), MathF.Round(val.W))
                : val;
        }
    }

    private sealed class QuaternionPlugin : IXTweenPlugin<Quaternion>
    {
        public Quaternion Add(Quaternion a, Quaternion b) => XEngine.Vector.Quaternion.NormalizeSafe(b * a);
        public Quaternion Subtract(Quaternion a, Quaternion b)
            => XEngine.Vector.Quaternion.NormalizeSafe(a * XEngine.Vector.Quaternion.Inverse(b));
        public Quaternion Scale(Quaternion delta, float factor)
            => SlerpUnclamped(XEngine.Vector.Quaternion.Identity, delta, factor);
        public float MeasureDistance(Quaternion start, Quaternion end)
        {
            float dot = Math.Clamp(MathF.Abs(XEngine.Vector.Quaternion.Dot(start, end)), 0f, 1f);
            return 2f * MathF.Acos(dot) * (180f / MathF.PI);
        }
        public Quaternion Evaluate(Quaternion start, Quaternion end, float t, int inc, bool snapping)
        {
            float k = t + inc;
            if (k >= 0f && k <= 1f)
                return XEngine.Vector.Quaternion.Slerp(start, end, k);
            return SlerpUnclamped(start, end, k);
        }

        private static Quaternion SlerpUnclamped(Quaternion q1, Quaternion q2, float t)
        {
            float dot = XEngine.Vector.Quaternion.Dot(q1, q2);
            if (dot < 0f)
            {
                q2 = new Quaternion(-q2.X, -q2.Y, -q2.Z, -q2.W);
                dot = -dot;
            }
            dot = Math.Clamp(dot, -1f, 1f);
            if (dot > 0.9995f)
            {
                return XEngine.Vector.Quaternion.NormalizeSafe(new Quaternion(
                    q1.X + (q2.X - q1.X) * t,
                    q1.Y + (q2.Y - q1.Y) * t,
                    q1.Z + (q2.Z - q1.Z) * t,
                    q1.W + (q2.W - q1.W) * t));
            }
            float theta = MathF.Acos(dot);
            float sinTheta = MathF.Sin(theta);
            float w1 = MathF.Sin((1f - t) * theta) / sinTheta;
            float w2 = MathF.Sin(t * theta) / sinTheta;
            return new Quaternion(
                q1.X * w1 + q2.X * w2,
                q1.Y * w1 + q2.Y * w2,
                q1.Z * w1 + q2.Z * w2,
                q1.W * w1 + q2.W * w2);
        }
    }

    private sealed class ColorPlugin : IXTweenPlugin<Color>
    {
        public Color Add(Color a, Color b) => new Color(a.R + b.R, a.G + b.G, a.B + b.B, a.A + b.A);
        public Color Subtract(Color a, Color b) => new Color(a.R - b.R, a.G - b.G, a.B - b.B, a.A - b.A);
        public Color Scale(Color delta, float factor)
            => new Color(delta.R * factor, delta.G * factor, delta.B * factor, delta.A * factor);
        public float MeasureDistance(Color start, Color end)
        {
            float dr = end.R - start.R;
            float dg = end.G - start.G;
            float db = end.B - start.B;
            float da = end.A - start.A;
            return MathF.Sqrt(dr * dr + dg * dg + db * db + da * da);
        }
        public Color Evaluate(Color start, Color end, float t, int inc, bool snapping)
        {
            float k = t + inc;
            return new Color(
                start.R + (end.R - start.R) * k,
                start.G + (end.G - start.G) * k,
                start.B + (end.B - start.B) * k,
                start.A + (end.A - start.A) * k);
        }
    }

    private sealed class StringPlugin : IXTweenPlugin<string>
    {
        public string Add(string a, string b) => (a ?? string.Empty) + (b ?? string.Empty);
        public string Subtract(string a, string b) => a ?? string.Empty;
        public string Scale(string delta, float factor) => delta ?? string.Empty;
        public float MeasureDistance(string start, string end) => Math.Abs((end?.Length ?? 0) - (start?.Length ?? 0));
        public string Evaluate(string start, string end, float t, int inc, bool snapping)
        {
            string target = end ?? string.Empty;
            if (t >= 1f) return target;
            if (t <= 0f) return string.Empty;
            int len = Math.Clamp((int)MathF.Floor(target.Length * t + 0.0001f), 0, target.Length);
            return len == 0 ? string.Empty : target.Substring(0, len);
        }
    }
}
