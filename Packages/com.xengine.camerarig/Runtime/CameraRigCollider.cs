// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.CameraRig;

/// <summary>
/// CM2 Collider subset (zonezero M6): pulls the camera toward the target when geometry
/// (CollideAgainst layers) blocks the line of sight. Pure correction function invoked by the
/// <see cref="CameraRigBrain"/> after the vcam state is computed — the raycast runs from the
/// LookAt target toward the desired camera position; on a hit the camera moves to the hit
/// point pulled back by CameraRadius, never closer than MinimumDistanceFromTarget. Attach next
/// to the vcam it decorates (FreeLook included).
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Collider")]
public sealed class CameraRigCollider : MonoBehaviour
{
    [SerializeField] private LayerMask _collideAgainst = LayerMask.Everything;
    [SerializeField] private float _cameraRadius = 0.2f;
    [SerializeField] private float _minimumDistanceFromTarget = 0.25f;
    [SerializeField] private float _damping;
    [SerializeField] private float _dampingWhenOccluded;

    private float _previousDistance = -1f;

    public LayerMask CollideAgainst
    {
        get => _collideAgainst;
        set => _collideAgainst = value;
    }

    public float CameraRadius
    {
        get => _cameraRadius;
        set => _cameraRadius = MathF.Max(0f, value);
    }

    public float MinimumDistanceFromTarget
    {
        get => _minimumDistanceFromTarget;
        set => _minimumDistanceFromTarget = MathF.Max(0.01f, value);
    }

    public float Damping { get => _damping; set => _damping = MathF.Max(0f, value); }
    public float DampingWhenOccluded { get => _dampingWhenOccluded; set => _dampingWhenOccluded = MathF.Max(0f, value); }

    /// <summary>Applies obstacle pull-in using a sphere cast of <see cref="CameraRadius"/>.</summary>
    public Float3 Correct(Float3 lookAtTarget, Float3 desiredPosition, float deltaTime = 0f)
    {
        Float3 toCamera = desiredPosition - lookAtTarget;
        float desiredDistance = Float3.Length(toCamera);
        if (desiredDistance < 1e-4f) return desiredPosition;

        Float3 direction = toCamera * (1f / desiredDistance);
        float targetDistance = desiredDistance;
        bool occluded = false;

        if (_cameraRadius > 0.01f)
        {
            if (Physics.SphereCast(lookAtTarget, _cameraRadius, direction, desiredDistance, out ShapeCastHit sphereHit, _collideAgainst))
            {
                float allowed = MathF.Max(sphereHit.Distance - _cameraRadius * 0.25f, _minimumDistanceFromTarget);
                if (allowed < targetDistance)
                {
                    targetDistance = allowed;
                    occluded = true;
                }
            }
        }
        else if (Physics.Raycast(lookAtTarget, direction, out RaycastHit hit, desiredDistance, _collideAgainst))
        {
            float allowed = MathF.Max(hit.Distance - _cameraRadius, _minimumDistanceFromTarget);
            if (allowed < targetDistance)
            {
                targetDistance = allowed;
                occluded = true;
            }
        }

        if (_previousDistance >= 0f && deltaTime > 0f)
        {
            float damp = occluded ? _dampingWhenOccluded : _damping;
            if (damp > 1e-4f)
            {
                float k = 1f - MathF.Exp(-deltaTime / damp * 6f);
                targetDistance = _previousDistance + (targetDistance - _previousDistance) * Math.Clamp(k, 0f, 1f);
            }
        }

        _previousDistance = targetDistance;
        return lookAtTarget + direction * targetDistance;
    }
}
