// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Picks up to <see cref="ShaderConfig.MaxReflectionProbes"/> cubemap probes for a camera
/// position and uploads IBL globals. No probe → count 0 so Standard keeps the ambient specular approx.
/// </summary>
public sealed class ReflectionProbeManager
{
    public static ReflectionProbeManager Instance { get; } = new();

    private readonly List<ReflectionProbe> _probes = new();
    private Cubemap? _emptyCube;
    private IGraphicsDevice? _emptyCubeDevice;
    private Cubemap? _ambientFallbackCube;
    private IGraphicsDevice? _ambientFallbackDevice;
    private Float3 _ambientFallbackPosition;
    private float _ambientFallbackIntensity;
    private Float3 _ambientFallbackSky;
    private Float3 _ambientFallbackGround;
    private bool _ambientFallbackPrepared;

    private ReflectionProbe? _probe0;
    private ReflectionProbe? _probe1;
    private float _weight0;
    private float _weight1;

    public int PreparedCount { get; private set; }

    /// <summary>True when the current camera uses the scene ambient fallback instead of an authored probe.</summary>
    public bool UsingAmbientFallback => _ambientFallbackPrepared;

    public ReflectionProbe? GetPrepared(int index)
        => index == 0 ? _probe0 : index == 1 ? _probe1 : null;

    public float GetPreparedWeight(int index)
        => index == 0 ? _weight0 : index == 1 ? _weight1 : 0f;

    public void Register(ReflectionProbe probe)
    {
        if (probe == null || probe.IsDisposed)
            return;
        for (int i = 0; i < _probes.Count; i++)
        {
            if (_probes[i] == probe)
                return;
        }

        _probes.Add(probe);
    }

    public void Unregister(ReflectionProbe probe)
    {
        for (int i = _probes.Count - 1; i >= 0; i--)
        {
            if (_probes[i] == probe)
            {
                _probes.RemoveAt(i);
                return;
            }
        }
    }

    public void Prepare(Float3 worldPosition)
    {
        _ambientFallbackPrepared = false;
        _probe0 = null;
        _probe1 = null;
        _weight0 = 0f;
        _weight1 = 0f;
        PreparedCount = 0;

        for (int i = 0; i < _probes.Count; i++)
        {
            ReflectionProbe probe = _probes[i];
            if (probe == null || probe.IsDisposed)
                continue;
            float weight = probe.EvaluateInfluence(worldPosition);
            if (weight <= 0f)
                continue;
            Consider(probe, weight);
        }
    }

    public void UploadGlobals()
    {
        EnsureEmptyCube();
        Cubemap dummy = _emptyCube!;
        Cubemap cube0 = _probe0?.ResolvedTexture ?? (_ambientFallbackPrepared ? _ambientFallbackCube : null) ?? dummy;
        Cubemap cube1 = _probe1?.ResolvedTexture ?? dummy;

        using var cmd = Graphics.GetCommandBuffer("ReflectionProbes");
        cmd.SetGlobalInt("_ReflectionProbeCount", PreparedCount);
        cmd.SetGlobalVector("_ProbeWeights", new Float2(_weight0, _weight1));
        cmd.SetGlobalTextureCube("_SpecCube0", cube0);
        cmd.SetGlobalTextureCube("_SpecCube1", cube1);
        UploadSlot(cmd, 0, _probe0);
        UploadSlot(cmd, 1, _probe1);
        Graphics.Submit(cmd);
    }

    public void PrepareAndUpload(Float3 worldPosition)
    {
        Prepare(worldPosition);
        UploadGlobals();
    }

    /// <summary>Uses scene sky and ground colors as a temporary HDR environment when no authored probe applies.</summary>
    public void PrepareAmbientFallback(Float3 worldPosition, Float3 skyColor, Float3 groundColor, float strength)
    {
        Prepare(worldPosition);
        _ambientFallbackPrepared = false;
        if (PreparedCount > 0 || strength <= 0f)
            return;

        EnsureAmbientFallbackCube(skyColor, groundColor, strength);
        _ambientFallbackPosition = worldPosition;
        _ambientFallbackIntensity = strength;
        _ambientFallbackPrepared = true;
        PreparedCount = 1;
        _weight0 = 1f;
    }

    public void PrepareAndUpload(Float3 worldPosition, Float3 skyColor, Float3 groundColor, float strength)
    {
        PrepareAmbientFallback(worldPosition, skyColor, groundColor, strength);
        UploadGlobals();
    }

    public void ResetForTests()
    {
        _probes.Clear();
        _probe0 = null;
        _probe1 = null;
        _weight0 = 0f;
        _weight1 = 0f;
        PreparedCount = 0;
        _ambientFallbackPrepared = false;
        _ambientFallbackPosition = Float3.Zero;
        _ambientFallbackIntensity = 0f;
        _ambientFallbackSky = Float3.Zero;
        _ambientFallbackGround = Float3.Zero;
        _ambientFallbackDevice = null;
        _emptyCube?.Dispose();
        _emptyCube = null;
        _emptyCubeDevice = null;
        _ambientFallbackCube?.Dispose();
        _ambientFallbackCube = null;
    }

    private void Consider(ReflectionProbe probe, float weight)
    {
        if (PreparedCount == 0)
        {
            _probe0 = probe;
            _weight0 = weight;
            PreparedCount = 1;
            return;
        }

        if (Better(probe, weight, _probe0!, _weight0))
        {
            _probe1 = _probe0;
            _weight1 = _weight0;
            _probe0 = probe;
            _weight0 = weight;
            PreparedCount = 2;
            return;
        }

        if (PreparedCount == 1 || Better(probe, weight, _probe1!, _weight1))
        {
            _probe1 = probe;
            _weight1 = weight;
            PreparedCount = 2;
        }
    }

    private static bool Better(ReflectionProbe candidate, float candidateWeight, ReflectionProbe current, float currentWeight)
    {
        if (candidate.Importance != current.Importance)
            return candidate.Importance > current.Importance;
        return candidateWeight > currentWeight;
    }

    private void UploadSlot(CommandBuffer cmd, int slot, ReflectionProbe? probe)
    {
        string position = slot == 0 ? "_Probe0Position" : "_Probe1Position";
        string minimum = slot == 0 ? "_Probe0BoxMin" : "_Probe1BoxMin";
        string maximum = slot == 0 ? "_Probe0BoxMax" : "_Probe1BoxMax";
        string parameters = slot == 0 ? "_Probe0Params" : "_Probe1Params";
        float globalRotDeg = PropertyState.s_globalFloats.TryGetValue("_RotateSceneCubeMap", out float rot) ? rot : 0f;
        if (probe == null)
        {
            if (slot == 0 && _ambientFallbackPrepared && _ambientFallbackCube != null)
            {
                cmd.SetGlobalVector(position, _ambientFallbackPosition);
                cmd.SetGlobalVector(minimum, _ambientFallbackPosition - new Float3(100000f, 100000f, 100000f));
                cmd.SetGlobalVector(maximum, _ambientFallbackPosition + new Float3(100000f, 100000f, 100000f));
                cmd.SetGlobalVector(parameters, new Float4(
                    _ambientFallbackIntensity, 0f, _ambientFallbackCube.MipLevels, globalRotDeg * (MathF.PI / 180f)));
                return;
            }
            cmd.SetGlobalVector(position, Float3.Zero);
            cmd.SetGlobalVector(minimum, Float3.Zero);
            cmd.SetGlobalVector(maximum, Float3.Zero);
            cmd.SetGlobalVector(parameters, Float4.Zero);
            return;
        }

        probe.GetWorldBounds(out Float3 boxMin, out Float3 boxMax);
        Cubemap? cube = probe.ResolvedTexture;
        float rotRad = (probe.RotationY + globalRotDeg) * (MathF.PI / 180f);
        cmd.SetGlobalVector(position, probe.Transform.Position);
        cmd.SetGlobalVector(minimum, boxMin);
        cmd.SetGlobalVector(maximum, boxMax);
        cmd.SetGlobalVector(parameters, new Float4(
            probe.Intensity * probe.HdrDecodeMultiplier,
            probe.BoxProjection ? 1f : 0f,
            cube != null ? cube.MipLevels : 1f,
            rotRad));
    }

    private void EnsureAmbientFallbackCube(Float3 skyColor, Float3 groundColor, float strength)
    {
        if (_ambientFallbackCube != null && !_ambientFallbackCube.IsDisposed
            && _ambientFallbackSky == skyColor && _ambientFallbackGround == groundColor
            && MathF.Abs(_ambientFallbackIntensity - strength) < 0.0001f
            && ReferenceEquals(_ambientFallbackDevice, Graphics.Device))
            return;

        _ambientFallbackCube?.Dispose();
        _ambientFallbackCube = new Cubemap(4, mipChain: true);
        _ambientFallbackDevice = Graphics.Device;
        _ambientFallbackSky = skyColor;
        _ambientFallbackGround = groundColor;
        _ambientFallbackIntensity = strength;
        for (int face = 0; face < 6; face++)
        {
            float up = face == 2 ? 1f : face == 3 ? -1f : 0f;
            float t = up * 0.5f + 0.5f;
            Float3 color = (groundColor * (1f - t) + skyColor * t) * strength;
            for (int mip = 0; mip < _ambientFallbackCube.MipLevels; mip++)
            {
                int side = (int)_ambientFallbackCube.MipSize(mip);
                Half[] pixels = new Half[side * side * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = (Half)color.X;
                    pixels[i + 1] = (Half)color.Y;
                    pixels[i + 2] = (Half)color.Z;
                    pixels[i + 3] = (Half)1f;
                }
                _ambientFallbackCube.SetFaceData(face, pixels.AsMemory(), mip);
            }
        }
    }

    private void EnsureEmptyCube()
    {
        if (_emptyCube != null && !_emptyCube.IsDisposed
            && ReferenceEquals(_emptyCubeDevice, Graphics.Device))
            return;

        _emptyCube?.Dispose();
        _emptyCube = new Cubemap(4, mipChain: false);
        _emptyCubeDevice = Graphics.Device;
        var zeros = new ushort[4 * 4 * 4];
        var memory = zeros.AsMemory();
        for (int face = 0; face < 6; face++)
            _emptyCube.SetFaceData(face, memory);
    }
}
