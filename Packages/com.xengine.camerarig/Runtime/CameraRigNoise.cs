// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.CameraRig;

/// <summary>
/// Procedural multi-channel camera noise (CM2 BasicMultiChannelPerlin) for handheld breathing,
/// sprint micro-bob, or boss-roar tremor.
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Noise")]
public sealed class CameraRigNoise : MonoBehaviour
{
    [SerializeField] private float _amplitudeGain = 0.15f;
    [SerializeField] private float _frequencyGain = 1f;
    [SerializeField] private Float3 _positionAmplitude = new(0.08f, 0.06f, 0.04f);
    [SerializeField] private Float3 _rotationAmplitude = new(0.35f, 0.25f, 0.20f);

    private float _noiseTime;

    public float AmplitudeGain { get => _amplitudeGain; set => _amplitudeGain = value; }
    public float FrequencyGain { get => _frequencyGain; set => _frequencyGain = value; }
    public Float3 PositionAmplitude { get => _positionAmplitude; set => _positionAmplitude = value; }
    public Float3 RotationAmplitude { get => _rotationAmplitude; set => _rotationAmplitude = value; }

    public void ResetNoise() => _noiseTime = 0f;

    public void Apply(ref CameraState state, float deltaTime)
    {
        if (MathF.Abs(_amplitudeGain) <= 1e-6f)
            return;

        _noiseTime += MathF.Max(0f, deltaTime) * MathF.Max(0f, _frequencyGain);

        Float3 posNoise = new(
            SampleChannel(_noiseTime, 0.71f, 1.37f) * _positionAmplitude.X * _amplitudeGain,
            SampleChannel(_noiseTime, 1.13f, 2.51f) * _positionAmplitude.Y * _amplitudeGain,
            SampleChannel(_noiseTime, 0.59f, 3.89f) * _positionAmplitude.Z * _amplitudeGain);

        Float3 rotNoise = new(
            SampleChannel(_noiseTime, 0.83f, 5.17f) * _rotationAmplitude.X * _amplitudeGain,
            SampleChannel(_noiseTime, 0.97f, 6.41f) * _rotationAmplitude.Y * _amplitudeGain,
            SampleChannel(_noiseTime, 0.67f, 7.73f) * _rotationAmplitude.Z * _amplitudeGain);

        state.Position += state.Rotation * posNoise;
        state.Rotation = state.Rotation * Quaternion.FromEuler(rotNoise.X, rotNoise.Y, rotNoise.Z);
    }

    private static float SampleChannel(float t, float freq, float phase)
    {
        float x = t * freq * MathF.PI * 2f + phase;
        return 0.58f * MathF.Sin(x)
             + 0.28f * MathF.Sin(x * 2.13f + phase * 0.7f)
             + 0.14f * MathF.Cos(x * 4.07f - phase * 1.3f);
    }
}
