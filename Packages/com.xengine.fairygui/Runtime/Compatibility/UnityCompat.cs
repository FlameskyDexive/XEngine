// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Runtime.InteropServices;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace FairyGUI;

/// <summary>Unity-compatible float RGBA color; converts implicitly to and from XEngine's
/// <see cref="XEngine.Vector.Color"/> and <see cref="Color32"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Color : IEquatable<Color>
{
    public float r;
    public float g;
    public float b;
    public float a;

    public Color(float r, float g, float b, float a)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
    }

    public Color(float r, float g, float b)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        a = 1f;
    }

    public static Color white => new(1f, 1f, 1f, 1f);
    public static Color black => new(0f, 0f, 0f, 1f);
    public static Color clear => new(0f, 0f, 0f, 0f);
    public static Color red => new(1f, 0f, 0f, 1f);
    public static Color green => new(0f, 1f, 0f, 1f);
    public static Color blue => new(0f, 0f, 1f, 1f);
    public static Color yellow => new(1f, 0.92156863f, 0.015686275f, 1f);
    public static Color cyan => new(0f, 1f, 1f, 1f);
    public static Color magenta => new(1f, 0f, 1f, 1f);
    public static Color gray => new(0.5f, 0.5f, 0.5f, 1f);
    public static Color grey => gray;

    public readonly float grayscale => 0.299f * r + 0.587f * g + 0.114f * b;

    public static Color Lerp(Color a, Color b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
    }

    public static Color LerpUnclamped(Color a, Color b, float t)
        => new(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);

    public static Color operator +(Color a, Color b) => new(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
    public static Color operator -(Color a, Color b) => new(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
    public static Color operator *(Color a, Color b) => new(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
    public static Color operator *(Color a, float b) => new(a.r * b, a.g * b, a.b * b, a.a * b);
    public static Color operator *(float b, Color a) => new(a.r * b, a.g * b, a.b * b, a.a * b);
    public static Color operator /(Color a, float b) => new(a.r / b, a.g / b, a.b / b, a.a / b);

    public static bool operator ==(Color lhs, Color rhs) => (Vector4)lhs == (Vector4)rhs;
    public static bool operator !=(Color lhs, Color rhs) => !(lhs == rhs);

    public readonly bool Equals(Color other) => r.Equals(other.r) && g.Equals(other.g) && b.Equals(other.b) && a.Equals(other.a);
    public override readonly bool Equals(object? obj) => obj is Color c && Equals(c);
    public override readonly int GetHashCode() => HashCode.Combine(r, g, b, a);
    public override readonly string ToString()
        => string.Format(CultureInfo.InvariantCulture, "RGBA({0:F3}, {1:F3}, {2:F3}, {3:F3})", r, g, b, a);

    public static implicit operator Vector4(Color c) => new(c.r, c.g, c.b, c.a);
    public static implicit operator Color(Vector4 v) => new(v.x, v.y, v.z, v.w);

    public static implicit operator XEngine.Vector.Color(Color c) => new(c.r, c.g, c.b, c.a);
    public static implicit operator Color(XEngine.Vector.Color c) => new(c.R, c.G, c.B, c.A);
}

/// <summary>Unity-compatible 8-bit RGBA color; converts implicitly to and from XEngine's
/// <see cref="XEngine.Vector.Color32"/> and <see cref="Color"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Color32 : IEquatable<Color32>
{
    public byte r;
    public byte g;
    public byte b;
    public byte a;

    public Color32(byte r, byte g, byte b, byte a)
    {
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
    }

    public static Color32 Lerp(Color32 a, Color32 b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Color32(
            (byte)(a.r + (b.r - a.r) * t),
            (byte)(a.g + (b.g - a.g) * t),
            (byte)(a.b + (b.b - a.b) * t),
            (byte)(a.a + (b.a - a.a) * t));
    }

    public readonly bool Equals(Color32 other) => r == other.r && g == other.g && b == other.b && a == other.a;
    public override readonly bool Equals(object? obj) => obj is Color32 c && Equals(c);
    public override readonly int GetHashCode() => HashCode.Combine(r, g, b, a);
    public static bool operator ==(Color32 lhs, Color32 rhs) => lhs.Equals(rhs);
    public static bool operator !=(Color32 lhs, Color32 rhs) => !lhs.Equals(rhs);
    public override readonly string ToString()
        => string.Format(CultureInfo.InvariantCulture, "RGBA({0}, {1}, {2}, {3})", r, g, b, a);

    public static implicit operator Color32(Color c)
        => new(
            (byte)Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f),
            (byte)Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f),
            (byte)Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f),
            (byte)Mathf.RoundToInt(Mathf.Clamp01(c.a) * 255f));

    public static implicit operator Color(Color32 c)
        => new(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);

    public static implicit operator XEngine.Vector.Color32(Color32 c) => new(c.r, c.g, c.b, c.a);
    public static implicit operator Color32(XEngine.Vector.Color32 c) => new(c.R, c.G, c.B, c.A);
}

/// <summary>Unity's <c>UnityEngine.Rendering.BlendMode</c> numeric values, matching
/// <c>ShaderPass.UnityBlendFactor</c>.</summary>
public enum NativeBlendMode
{
    Zero = 0,
    One = 1,
    DstColor = 2,
    SrcColor = 3,
    OneMinusDstColor = 4,
    SrcAlpha = 5,
    OneMinusSrcColor = 6,
    DstAlpha = 7,
    OneMinusDstAlpha = 8,
    SrcAlphaSaturate = 9,
    OneMinusSrcAlpha = 10,
}

/// <summary>Unity's <c>UnityEngine.Rendering.CompareFunction</c> numeric values, matching
/// <c>ShaderPass.UnityCompareFunction</c>.</summary>
public enum CompareFunction
{
    Disabled = 0,
    Never = 1,
    Less = 2,
    Equal = 3,
    LessEqual = 4,
    Greater = 5,
    NotEqual = 6,
    GreaterEqual = 7,
    Always = 8,
}

/// <summary>Unity's <c>UnityEngine.Rendering.StencilOp</c> numeric values, matching
/// <c>ShaderPass.UnityStencilOp</c>.</summary>
public enum StencilOp
{
    Keep = 0,
    Zero = 1,
    Replace = 2,
    IncrementSaturate = 3,
    DecrementSaturate = 4,
    Invert = 5,
    IncrementWrap = 6,
    DecrementWrap = 7,
}

/// <summary>Rendering mode of a FairyGUI <see cref="Container"/> or <c>UIPanel</c>.</summary>
public enum RenderMode
{
    ScreenSpaceOverlay = 0,
    ScreenSpaceCamera = 1,
    WorldSpace = 2,
}

/// <summary>Keyboard modifier flags matching Unity's <c>EventModifiers</c>.</summary>
[Flags]
public enum EventModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Command = 8,
    Numeric = 16,
    CapsLock = 32,
    FunctionKey = 64,
}

/// <summary>Safe screen dimensions and DPI accessor over <see cref="XEngine.Runtime.Window"/>,
/// with headless fallback and explicit override for tests/offscreen rendering.</summary>
public static class FairyScreen
{
    private static int _overrideWidth;
    private static int _overrideHeight;
    private static float _overrideDpi;

    public static void SetOverride(int width, int height, float dpi = 96f)
    {
        _overrideWidth = width;
        _overrideHeight = height;
        _overrideDpi = dpi;
    }

    public static void ClearOverride()
    {
        _overrideWidth = 0;
        _overrideHeight = 0;
        _overrideDpi = 0f;
    }

    public static int width
    {
        get
        {
            if (_overrideWidth > 0)
                return _overrideWidth;
            try
            {
                int w = XEngine.Runtime.Window.Size.X;
                return w > 0 ? w : 1280;
            }
            catch
            {
                return 1280;
            }
        }
    }

    public static int height
    {
        get
        {
            if (_overrideHeight > 0)
                return _overrideHeight;
            try
            {
                int h = XEngine.Runtime.Window.Size.Y;
                return h > 0 ? h : 720;
            }
            catch
            {
                return 720;
            }
        }
    }

    public static float dpi => _overrideDpi > 0f ? _overrideDpi : 96f;
}

/// <summary>Time adapter over <see cref="XEngine.Runtime.Time"/> matching Unity's Time members,
/// with optional deterministic test stepping for headless unit tests.</summary>
public static class FairyTime
{
    private static bool _overrideEnabled;
    private static int _overrideFrameCount;
    private static float _overrideTime;
    private static float _overrideUnscaledTime;
    private static float _overrideDeltaTime;
    private static float _overrideUnscaledDeltaTime;
    private static float _overrideTimeScale = 1f;

    public static void SetOverrideForTests(float time, float deltaTime, int frameCount, float timeScale = 1f)
    {
        _overrideEnabled = true;
        _overrideTime = time;
        _overrideUnscaledTime = time;
        _overrideDeltaTime = deltaTime * timeScale;
        _overrideUnscaledDeltaTime = deltaTime;
        _overrideFrameCount = frameCount;
        _overrideTimeScale = timeScale;
    }

    public static void AdvanceForTests(float unscaledDt)
    {
        if (!_overrideEnabled)
            SetOverrideForTests(0f, 0f, 1, 1f);
        _overrideFrameCount++;
        _overrideUnscaledDeltaTime = unscaledDt;
        _overrideDeltaTime = unscaledDt * _overrideTimeScale;
        _overrideUnscaledTime += unscaledDt;
        _overrideTime += _overrideDeltaTime;
    }

    public static void ClearOverrideForTests()
    {
        _overrideEnabled = false;
        _overrideFrameCount = 0;
        _overrideTime = 0f;
        _overrideUnscaledTime = 0f;
        _overrideDeltaTime = 0f;
        _overrideUnscaledDeltaTime = 0f;
        _overrideTimeScale = 1f;
    }

    public static int frameCount => _overrideEnabled ? _overrideFrameCount : (int)Time.FrameCount;
    public static float time => _overrideEnabled ? _overrideTime : Time.TimeSinceStartup;
    public static float unscaledTime => _overrideEnabled ? _overrideUnscaledTime : Time.UnscaledTotalTime;
    public static float deltaTime => _overrideEnabled ? _overrideDeltaTime : Time.DeltaTime;
    public static float unscaledDeltaTime => _overrideEnabled ? _overrideUnscaledDeltaTime : Time.UnscaledDeltaTime;
    public static float timeScale => _overrideEnabled ? _overrideTimeScale : (float)Time.TimeScale;
    public static float realtimeSinceStartup => _overrideEnabled ? _overrideUnscaledTime : Time.UnscaledTotalTime;
}

/// <summary>Shared global defaults read by Core/Text before full <c>UIConfig</c> &amp; <c>UIContentScaler</c>
/// components are wired in Nodes 6–7. Updated directly by <c>UIConfig</c> and <c>UIContentScaler</c>.</summary>
internal static class FairyRuntimeSettings
{
    public static string defaultFont = string.Empty;
    public static bool enhancedTextOutlineEffect = true;
    public static Color inputHighlightColor = new(1f, 0.8745f, 0.553f, 0.5f);
    public static int inputCaretSize = 1;
    public static float contentScaleFactor = 1f;
    public static Func<string, BaseFont?>? resolvePackageFont;
    public static Action? onApplicationQuitCleanup;
}

/// <summary>Internal contract allowing <see cref="TweenPropTypeUtils"/> to drive both
/// <see cref="DisplayObject"/> and <c>GObject</c> without premature UI stubs.</summary>
internal interface ITweenTargetObject
{
    bool isTweenTargetDisposed { get; }
    float x { get; set; }
    float y { get; set; }
    float z { get; set; }
    Vector2 xy { get; set; }
    Vector3 position { get; set; }
    float width { get; set; }
    float height { get; set; }
    Vector2 size { get; set; }
    float scaleX { get; set; }
    float scaleY { get; set; }
    Vector2 scale { get; set; }
    float rotation { get; set; }
    float rotationX { get; set; }
    float rotationY { get; set; }
    float alpha { get; set; }
    void ApplyTweenProgress(double value);
}

/// <summary>Transform/Quaternion helpers bridging Unity's degree Euler conventions to XEngine.</summary>
internal static class FairyTransformHelpers
{
    public static Quaternion QuaternionFromEulerDegrees(Vector3 eulerDegrees)
        => Quaternion.FromEuler(new Float3(eulerDegrees.x, eulerDegrees.y, eulerDegrees.z));

    public static Vector3 TransformPoint(Transform transform, Vector3 localPoint)
    {
        Float3 world = Float4x4.TransformPoint(new Float3(localPoint.x, localPoint.y, localPoint.z), transform.LocalToWorldMatrix);
        return new Vector3(world.X, world.Y, world.Z);
    }

    public static Vector3 TransformPoint(Transform transform, float x, float y, float z)
        => TransformPoint(transform, new Vector3(x, y, z));

    public static Vector3 InverseTransformPoint(Transform transform, Vector3 worldPoint)
    {
        Float3 local = transform.InverseTransformPoint(new Float3(worldPoint.x, worldPoint.y, worldPoint.z));
        return new Vector3(local.X, local.Y, local.Z);
    }

    public static Vector3 InverseTransformDirection(Transform transform, Vector3 worldDirection)
    {
        Float3 local = Quaternion.Inverse(transform.Rotation) * new Float3(worldDirection.x, worldDirection.y, worldDirection.z);
        return new Vector3(local.X, local.Y, local.Z);
    }

    public static void SetParent(Transform child, Transform? parent)
    {
        child.GameObject.SetParent(parent?.GameObject, worldPositionStays: false);
    }

    public static void DestroyEngineObject(EngineObject? obj)
    {
        if (obj == null || obj.IsDisposed)
            return;
        obj.Dispose();
    }
}
