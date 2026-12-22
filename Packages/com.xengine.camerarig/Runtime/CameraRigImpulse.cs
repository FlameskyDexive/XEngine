// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.CameraRig;

/// <summary>
/// Zero-allocation global manager for active camera shake impulses.
/// Supports up to 32 simultaneous decaying impulses with channel masking and distance attenuation.
/// </summary>
public static class CameraRigImpulseManager
{
    private const int MaxActiveImpulses = 32;

    private struct ActiveImpulse
    {
        public bool Active;
        public Float3 Position;
        public Float3 Velocity;
        public float AttackTime;
        public float SustainTime;
        public float DecayTime;
        public float Frequency;
        public float DissipationDistance;
        public float Elapsed;
        public int ChannelMask;
        public uint Seed;
    }

    private static readonly ActiveImpulse[] s_impulses = new ActiveImpulse[MaxActiveImpulses];
    private static uint s_nextSeed = 1u;

    public static int ActiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < MaxActiveImpulses; i++)
            {
                if (s_impulses[i].Active) count++;
            }
            return count;
        }
    }

    public static void Clear()
    {
        Array.Clear(s_impulses, 0, s_impulses.Length);
    }

    public static void Emit(
        Float3 position,
        Float3 velocity,
        float duration = 0.25f,
        float attackTime = 0.02f,
        float sustainTime = 0.03f,
        float frequency = 18f,
        float dissipationDistance = 30f,
        int channelMask = 1)
    {
        int slot = -1;
        float oldestElapsed = -1f;
        for (int i = 0; i < MaxActiveImpulses; i++)
        {
            if (!s_impulses[i].Active)
            {
                slot = i;
                break;
            }
            if (s_impulses[i].Elapsed > oldestElapsed)
            {
                oldestElapsed = s_impulses[i].Elapsed;
                slot = i;
            }
        }

        if (slot < 0) return;

        float safeAttack = MathF.Max(0f, attackTime);
        float safeSustain = MathF.Max(0f, sustainTime);
        float safeDecay = MathF.Max(0.01f, duration - safeAttack - safeSustain);

        s_impulses[slot] = new ActiveImpulse
        {
            Active = true,
            Position = position,
            Velocity = velocity,
            AttackTime = safeAttack,
            SustainTime = safeSustain,
            DecayTime = safeDecay,
            Frequency = MathF.Max(1f, frequency),
            DissipationDistance = MathF.Max(0.01f, dissipationDistance),
            Elapsed = 0f,
            ChannelMask = channelMask == 0 ? 1 : channelMask,
            Seed = s_nextSeed++,
        };
    }

    public static void Advance(float deltaTime)
    {
        float dt = MathF.Max(0f, deltaTime);
        if (dt <= 0f) return;

        for (int i = 0; i < MaxActiveImpulses; i++)
        {
            if (!s_impulses[i].Active) continue;
            s_impulses[i].Elapsed += dt;
            float total = s_impulses[i].AttackTime + s_impulses[i].SustainTime + s_impulses[i].DecayTime;
            if (s_impulses[i].Elapsed >= total)
                s_impulses[i].Active = false;
        }
    }

    public static bool Evaluate(
        Float3 listenerPosition,
        int channelMask,
        bool use2DDistance,
        out Float3 positionOffset,
        out Float3 rotationEulerDegrees)
    {
        positionOffset = Float3.Zero;
        rotationEulerDegrees = Float3.Zero;
        bool any = false;

        for (int i = 0; i < MaxActiveImpulses; i++)
        {
            ref readonly ActiveImpulse imp = ref s_impulses[i];
            if (!imp.Active) continue;
            if ((imp.ChannelMask & channelMask) == 0) continue;

            float env = ComputeEnvelope(in imp);
            if (env <= 1e-5f) continue;

            Float3 diff = listenerPosition - imp.Position;
            if (use2DDistance) diff.Z = 0f;
            float dist = Float3.Length(diff);
            if (dist >= imp.DissipationDistance) continue;

            float falloff = 1f - (dist / imp.DissipationDistance);
            falloff *= falloff;
            float weight = env * falloff;

            float phase = imp.Elapsed * imp.Frequency * MathF.PI * 2f + (imp.Seed & 15u) * 0.73f;
            float waveX = MathF.Sin(phase * 1.07f + 0.4f);
            float waveY = MathF.Cos(phase * 0.93f);
            float waveZ = MathF.Sin(phase * 1.31f + 1.2f);

            // Primary impulse direction drives recoil, layered with damped oscillation.
            Float3 offset = new Float3(
                imp.Velocity.X * waveX + imp.Velocity.X * 0.35f,
                imp.Velocity.Y * waveY + imp.Velocity.Y * 0.35f,
                imp.Velocity.Z * waveZ + imp.Velocity.Z * 0.35f) * weight;

            positionOffset += offset;
            rotationEulerDegrees += new Float3(
                offset.Y * 1.8f,
                offset.X * 1.4f,
                (offset.X - offset.Z) * 1.2f);
            any = true;
        }

        return any;
    }

    private static float ComputeEnvelope(in ActiveImpulse imp)
    {
        float t = imp.Elapsed;
        if (t < imp.AttackTime && imp.AttackTime > 1e-5f)
            return t / imp.AttackTime;
        t -= imp.AttackTime;
        if (t <= imp.SustainTime)
            return 1f;
        t -= imp.SustainTime;
        if (t >= imp.DecayTime)
            return 0f;
        float norm = 1f - (t / imp.DecayTime);
        return norm * norm;
    }
}

/// <summary>
/// Emits camera-shake impulses into <see cref="CameraRigImpulseManager"/> (CM2 ImpulseSource).
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Impulse Source")]
public sealed class CameraRigImpulseSource : MonoBehaviour
{
    [SerializeField] private Float3 _defaultVelocity = new(0f, -0.35f, 0f);
    [SerializeField] private float _impulseDuration = 0.25f;
    [SerializeField] private float _attackTime = 0.02f;
    [SerializeField] private float _sustainTime = 0.03f;
    [SerializeField] private float _frequency = 18f;
    [SerializeField] private float _dissipationDistance = 40f;
    [SerializeField] private int _channelMask = 1;

    public Float3 DefaultVelocity { get => _defaultVelocity; set => _defaultVelocity = value; }
    public float ImpulseDuration { get => _impulseDuration; set => _impulseDuration = value; }
    public float AttackTime { get => _attackTime; set => _attackTime = value; }
    public float SustainTime { get => _sustainTime; set => _sustainTime = value; }
    public float Frequency { get => _frequency; set => _frequency = value; }
    public float DissipationDistance { get => _dissipationDistance; set => _dissipationDistance = value; }
    public int ChannelMask { get => _channelMask; set => _channelMask = value; }

    public void GenerateImpulse()
        => GenerateImpulseAt(GameObject?.Transform.Position ?? Float3.Zero, _defaultVelocity);

    public void GenerateImpulse(float force)
        => GenerateImpulseAt(GameObject?.Transform.Position ?? Float3.Zero, _defaultVelocity * force);

    public void GenerateImpulse(Float3 velocity)
        => GenerateImpulseAt(GameObject?.Transform.Position ?? Float3.Zero, velocity);

    public void GenerateImpulseAt(Float3 position, Float3 velocity)
    {
        CameraRigImpulseManager.Emit(
            position,
            velocity,
            _impulseDuration,
            _attackTime,
            _sustainTime,
            _frequency,
            _dissipationDistance,
            _channelMask);
    }
}

/// <summary>
/// Receives impulses from <see cref="CameraRigImpulseManager"/> and shakes the live camera state.
/// Attach to a virtual camera or to the <see cref="CameraRigBrain"/> GameObject.
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Impulse Listener")]
public sealed class CameraRigImpulseListener : MonoBehaviour
{
    [SerializeField] private int _channelMask = 1;
    [SerializeField] private float _gain = 1f;
    [SerializeField] private float _rotationGain = 2.5f;
    [SerializeField] private bool _use2DDistance;

    public int ChannelMask { get => _channelMask; set => _channelMask = value; }
    public float Gain { get => _gain; set => _gain = value; }
    public float RotationGain { get => _rotationGain; set => _rotationGain = value; }
    public bool Use2DDistance { get => _use2DDistance; set => _use2DDistance = value; }

    public void Apply(ref CameraState state)
    {
        if (MathF.Abs(_gain) <= 1e-6f) return;
        if (!CameraRigImpulseManager.Evaluate(state.Position, _channelMask, _use2DDistance, out Float3 posOffset, out Float3 rotDeg))
            return;

        state.Position += posOffset * _gain;
        if (MathF.Abs(_rotationGain) > 1e-6f)
        {
            Float3 euler = rotDeg * (_gain * _rotationGain);
            state.Rotation = state.Rotation * Quaternion.FromEuler(euler.X, euler.Y, euler.Z);
        }
    }
}
