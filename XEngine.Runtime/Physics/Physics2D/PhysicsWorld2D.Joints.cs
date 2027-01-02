// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using Box2D.NET;

namespace XEngine.Runtime;

public sealed partial class PhysicsWorld2D
{
    private readonly List<Joint2D> _joints = [];
    private readonly List<Joint2D> _broken = [];
    private B2BodyId _fixedAnchor;
    private static readonly Profiling.ProfilerCounterValue<int> s_joints2dCounter = new(
        Profiling.ProfilerCategory.Physics, "Physics2D.Joints", Profiling.ProfilerMarkerDataUnit.Count);

    // One invisible static body per world, created only for a world-space connection.
    internal B2BodyId FixedAnchor
    {
        get
        {
            if (_fixedAnchor.index1 == 0)
                _fixedAnchor = B2Bodies.b2CreateBody(_worldId, B2Types.b2DefaultBodyDef());
            return _fixedAnchor;
        }
    }

    public int JointCount => _joints.Count;
    public int ActiveJointCount { get; private set; }
    public int BrokenJointCount { get; private set; }
    public int ContactCount => _activeContactCount;
    public int SensorOverlapCount => _activeSensorCount;

    internal void RegisterJoint(Joint2D joint)
    {
        if (!_joints.Contains(joint)) _joints.Add(joint);
    }
    internal void UnregisterJoint(Joint2D joint) => _joints.Remove(joint);

    [HotPath]
    private void CollectJointBreaks()
    {
        // An impulse in an early substep can be zero by the end of the frame. Read the
        // native threshold events before destroying anything: destruction invalidates the buffer.
        if (_joints.Count > 0)
        {
            B2JointEvents events = B2Worlds.b2World_GetJointEvents(_worldId);
            for (int i = 0; i < events.count; i++)
            {
                ref readonly var entry = ref events.jointEvents[i];
                entry.userData.GetRef<Joint2D>()?.MarkExceeded(entry.jointId);
            }
        }
        ActiveJointCount = BrokenJointCount = 0;
        for (int i = 0; i < _joints.Count; i++)
        {
            Joint2D joint = _joints[i];
            if (joint.CheckBreak()) _broken.Add(joint);
            if (joint.IsBroken) BrokenJointCount++;
            else if (joint.IsBound) ActiveJointCount++;
        }
        s_joints2dCounter.Value = ActiveJointCount;
    }

    // Gameplay can remove components or repair a joint, so never invoke it while iterating _joints.
    private void DispatchJointBreaks()
    {
        for (int i = 0; i < _broken.Count; i++)
        {
            Joint2D joint = _broken[i];
            if (joint.IsDisposed || joint.GameObject.IsDisposed) continue;
            joint.GameObject.GetComponents(_receivers);
            for (int j = 0; j < _receivers.Count; j++)
            {
                MonoBehaviour target = _receivers[j];
                if (target.IsDisposed || !target.EnabledInHierarchy || !target.ShouldExecuteGameplay) continue;
                try { target.OnJointBreak2D(joint); }
                catch (Exception ex) { Debug.LogError($"[{target.Name}] OnJointBreak2D threw: {ex}"); }
            }
            _receivers.Clear();
        }
        _broken.Clear();
    }

    private void ClearJoints()
    {
        for (int i = 0; i < _joints.Count; i++) _joints[i].Release();
        _joints.Clear();
        _broken.Clear();
        _receivers.Clear();
        _fixedAnchor = default;
        ActiveJointCount = BrokenJointCount = 0;
    }
}
