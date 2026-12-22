// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.CameraRig;

public enum TargetGroupPositionMode
{
    GroupCenter = 0,
    GroupAverage = 1,
}

/// <summary>
/// Weighted multi-target framing anchor (CM2 TargetGroup): computes the weighted centroid and
/// enclosing bounding box/sphere of active targets (e.g., Hero + Boss) and writes the anchor
/// pose to this GameObject's <see cref="Transform"/> so virtual cameras can frame all targets
/// simultaneously.
/// </summary>
[AddComponentMenu("Camera Rig/Camera Rig Target Group")]
[ExecutionOrder(900)]
public sealed class CameraRigTargetGroup : MonoBehaviour
{
    [Serializable]
    public sealed class Target
    {
        public GameObject? Object;
        public float Weight = 1f;
        public float Radius = 1f;
    }

    [SerializeField] private TargetGroupPositionMode _positionMode = TargetGroupPositionMode.GroupAverage;
    [SerializeField] private List<Target> _targets = new();

    public TargetGroupPositionMode PositionMode
    {
        get => _positionMode;
        set => _positionMode = value;
    }

    public List<Target> Targets => _targets;
    public AABB BoundingBox { get; private set; }
    public float SphereRadius { get; private set; }
    public bool IsEmpty { get; private set; } = true;

    public void AddMember(GameObject target, float weight = 1f, float radius = 1f)
    {
        if (target == null) return;
        for (int i = 0; i < _targets.Count; i++)
        {
            if (ReferenceEquals(_targets[i].Object, target))
            {
                _targets[i].Weight = weight;
                _targets[i].Radius = radius;
                return;
            }
        }
        _targets.Add(new Target { Object = target, Weight = weight, Radius = radius });
    }

    public void RemoveMember(GameObject target)
    {
        for (int i = _targets.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_targets[i].Object, target))
                _targets.RemoveAt(i);
        }
    }

    public override void LateUpdate() => DoUpdate();

    public void DoUpdate()
    {
        Float3 weightedSum = Float3.Zero;
        float totalWeight = 0f;
        Float3 min = new(float.MaxValue);
        Float3 max = new(float.MinValue);
        int activeCount = 0;

        for (int i = 0; i < _targets.Count; i++)
        {
            Target t = _targets[i];
            if (t.Object == null || !t.Object.EnabledInHierarchy || t.Weight <= 0f)
                continue;

            Float3 pos = t.Object.Transform.Position;
            float r = MathF.Max(0f, t.Radius);
            weightedSum += pos * t.Weight;
            totalWeight += t.Weight;

            min = new Float3(
                MathF.Min(min.X, pos.X - r),
                MathF.Min(min.Y, pos.Y - r),
                MathF.Min(min.Z, pos.Z - r));
            max = new Float3(
                MathF.Max(max.X, pos.X + r),
                MathF.Max(max.Y, pos.Y + r),
                MathF.Max(max.Z, pos.Z + r));
            activeCount++;
        }

        if (activeCount == 0 || totalWeight <= 1e-6f)
        {
            IsEmpty = true;
            SphereRadius = 0f;
            BoundingBox = new AABB(Transform.Position, Transform.Position);
            return;
        }

        IsEmpty = false;
        BoundingBox = new AABB(min, max);
        Float3 center = _positionMode == TargetGroupPositionMode.GroupCenter
            ? (min + max) * 0.5f
            : weightedSum * (1f / totalWeight);

        float maxRadius = 0f;
        for (int i = 0; i < _targets.Count; i++)
        {
            Target t = _targets[i];
            if (t.Object == null || !t.Object.EnabledInHierarchy || t.Weight <= 0f)
                continue;
            float d = Float3.Distance(center, t.Object.Transform.Position) + MathF.Max(0f, t.Radius);
            if (d > maxRadius) maxRadius = d;
        }

        SphereRadius = maxRadius;
        if (GameObject != null)
            Transform.Position = center;
    }
}
