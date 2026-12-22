// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.CameraRig;

/// <summary>Brain-side blend description (CM2 BlendDefinition).</summary>
[Serializable]
public sealed class BlendDefinition
{
    public BlendStyle Style = BlendStyle.EaseInOut;
    public float Time = 2f;

    public static BlendDefinition Cut() => new() { Style = BlendStyle.Cut, Time = 0f };
    public static BlendDefinition EaseInOut(float time) => new() { Style = BlendStyle.EaseInOut, Time = time };
}

/// <summary>
/// CM2 Brain subset (zonezero M6): drives the sibling <see cref="Camera"/> from the
/// highest-priority live vcam each LateUpdate (after Animator — see ExecutionOrder), blending
/// between vcams with the default blend. The ZZZ big-skill cuts work exactly like the
/// reference: swap `DefaultBlend` (Cut ↔ EaseInOut) and toggle vcam GameObjects.
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Brain")]
[ExecutionOrder(1000)]
public sealed class CameraRigBrain : MonoBehaviour
{
    [SerializeField] private BlendDefinition _defaultBlend = new() { Style = BlendStyle.EaseInOut, Time = 2f };
    [SerializeField] private CameraRigBlenderSettings? _customBlends;

    private readonly List<ICameraRigVcam> _vcams = new();
    private ICameraRigVcam? _live;
    private BlendDefinition? _activeBlend;
    private CameraState _blendingFrom;
    private float _blendElapsed = -1f;
    private Camera? _camera;

    /// <summary>Blend applied when the live vcam changes (mutable at runtime — camera cuts).</summary>
    public BlendDefinition DefaultBlend
    {
        get => _defaultBlend;
        set => _defaultBlend = value;
    }

    /// <summary>Optional custom From→To blend overrides.</summary>
    public CameraRigBlenderSettings? CustomBlends
    {
        get => _customBlends;
        set => _customBlends = value;
    }

    public ICameraRigVcam? LiveVcam => _live;
    public bool IsBlending => _blendElapsed >= 0f;

    public override void LateUpdate() => ManualUpdate(Time.DeltaTime);

    public void ManualUpdate(float deltaTime)
    {
        if (GameObject == null) return;
        _camera ??= GameObject.GetComponent<Camera>();

        CameraRigImpulseManager.Advance(deltaTime);
        CameraRigSceneScan.Collect(_vcams);

        // Highest-priority live vcam (ties: first found — SetActive selection in the ZZZ rig
        // keeps exactly one live vcam anyway).
        ICameraRigVcam? next = null;
        foreach (ICameraRigVcam vcam in _vcams)
        {
            if (!vcam.IsLive) continue;
            if (next == null || vcam.Priority > next.Priority)
                next = vcam;
        }

        if (next == null) return;

        if (!ReferenceEquals(_live, next))
        {
            string? fromName = (_live as MonoBehaviour)?.GameObject?.Name;
            string? toName = (next as MonoBehaviour)?.GameObject?.Name;
            _activeBlend = _customBlends != null
                ? _customBlends.GetBlendForVirtualCameras(fromName, toName, _defaultBlend)
                : _defaultBlend;

            // Start a blend from the last applied state (camera stays put on the first frame).
            _blendingFrom = CurrentAppliedState();
            _blendElapsed = 0f;
            _live = next;
        }

        CameraState incoming = next.CalculateState(deltaTime);

        // Extension pipeline on the live vcam: Collider -> Noise -> ImpulseListener.
        if (next is MonoBehaviour liveBehaviour && liveBehaviour.IsValid())
        {
            CameraRigCollider? collider = liveBehaviour.GetComponent<CameraRigCollider>();
            if (collider != null && next.LookAt != null)
                incoming.Position = collider.Correct(next.LookAt.Transform.Position, incoming.Position, deltaTime);

            CameraRigNoise? noise = liveBehaviour.GetComponent<CameraRigNoise>()
                ?? liveBehaviour.GetComponentInChildren<CameraRigNoise>();
            noise?.Apply(ref incoming, deltaTime);

            CameraRigImpulseListener? vcamListener = liveBehaviour.GetComponent<CameraRigImpulseListener>();
            vcamListener?.Apply(ref incoming);
        }

        CameraState state = incoming;
        BlendDefinition? blend = _activeBlend ?? _defaultBlend;
        if (_blendElapsed >= 0f && blend != null && blend.Style != BlendStyle.Cut && blend.Time > 0f)
        {
            _blendElapsed += deltaTime;
            float t = CameraRigBlend.Evaluate(blend.Style, Math.Clamp(_blendElapsed / blend.Time, 0f, 1f));
            state = CameraRigBlend.Lerp(_blendingFrom, incoming, t);
            if (_blendElapsed >= blend.Time)
                _blendElapsed = -1f;
        }
        else
        {
            _blendElapsed = -1f;
        }

        // Brain-level impulse listener shakes the final blended camera pose regardless of active vcam.
        CameraRigImpulseListener? brainListener = GameObject.GetComponent<CameraRigImpulseListener>();
        brainListener?.Apply(ref state);

        Apply(state);
    }

    private CameraState CurrentAppliedState()
    {
        Transform transform = GameObject.Transform;
        return new CameraState
        {
            Position = transform.Position,
            Rotation = transform.Rotation,
            FieldOfView = _camera?.FieldOfView ?? 40f,
        };
    }

    private void Apply(CameraState state)
    {
        Transform transform = GameObject.Transform;
        transform.Position = state.Position;
        transform.Rotation = state.Rotation;
        if (_camera != null)
            _camera.FieldOfView = state.FieldOfView;
    }
}
