// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;
using XEngine.Vector;

namespace XEngine.Runtime;

[AddComponentMenu("Physics 2D/Distance Joint 2D")]
public class DistanceJoint2D : Joint2D
{
    public float Distance = 1;

    internal override Settings ReadSettings() => new(Length: MathF.Max(.005f, Finite(Distance)));
    internal override B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings)
    {
        var def = B2Joints.b2DefaultDistanceJointDef();
        def.@base = frames;
        def.length = settings.Length;
        def.enableSpring = settings.Frequency > 0;
        def.hertz = settings.Frequency;
        def.dampingRatio = settings.Damping;
        return B2Joints.b2CreateDistanceJoint(world, def);
    }
}

[AddComponentMenu("Physics 2D/Spring Joint 2D")]
public sealed class SpringJoint2D : DistanceJoint2D
{
    public float Frequency = 3;
    public float DampingRatio = .5f;
    internal override Settings ReadSettings() => base.ReadSettings() with
    {
        Frequency = NonNegative(Frequency), Damping = NonNegative(DampingRatio)
    };
}

/// <summary>Joints whose attachment frames normally coincide at binding time.</summary>
public abstract class PivotJoint2D : Joint2D
{
    public bool AutoConfigureConnectedAnchor = true;
    internal override bool MatchAnchors => AutoConfigureConnectedAnchor;
}

[AddComponentMenu("Physics 2D/Fixed Joint 2D")]
public sealed class FixedJoint2D : PivotJoint2D
{
    internal override B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings)
    {
        var def = B2Joints.b2DefaultWeldJointDef();
        def.@base = frames;
        return B2Joints.b2CreateWeldJoint(world, def);
    }
}

[AddComponentMenu("Physics 2D/Hinge Joint 2D")]
public sealed class HingeJoint2D : PivotJoint2D
{
    public bool UseLimits;
    [ShowIf(nameof(UseLimits))] public float LowerAngle = -90;
    [ShowIf(nameof(UseLimits))] public float UpperAngle = 90;
    public bool UseMotor;
    /// <summary>Degrees per second, positive counterclockwise.</summary>
    [ShowIf(nameof(UseMotor))] public float MotorSpeed = 90;
    [ShowIf(nameof(UseMotor))] public float MaxMotorTorque = 100;

    internal override Settings ReadSettings()
    {
        float a = Math.Clamp(Finite(LowerAngle), -180, 180), b = Math.Clamp(Finite(UpperAngle), -180, 180);
        return new(Limits: UseLimits, Lower: MathF.Min(a, b), Upper: MathF.Max(a, b));
    }

    internal override Motor ReadMotor() => new(UseMotor, Finite(MotorSpeed) * Maths.Deg2Rad, NonNegative(MaxMotorTorque));
    internal override void ApplyMotor(B2JointId id, Motor motor)
    {
        B2RevoluteJoints.b2RevoluteJoint_EnableMotor(id, motor.Enabled);
        B2RevoluteJoints.b2RevoluteJoint_SetMotorSpeed(id, motor.Speed);
        B2RevoluteJoints.b2RevoluteJoint_SetMaxMotorTorque(id, motor.Maximum);
    }

    internal override B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings)
    {
        var def = B2Joints.b2DefaultRevoluteJointDef();
        def.@base = frames;
        def.enableLimit = settings.Limits;
        def.lowerAngle = settings.Lower * Maths.Deg2Rad;
        def.upperAngle = settings.Upper * Maths.Deg2Rad;
        return B2Joints.b2CreateRevoluteJoint(world, def);
    }
}

/// <summary>Travel in meters along a connected-local axis (world axis for a world anchor).</summary>
public abstract class AxisJoint2D : PivotJoint2D
{
    public bool UseLimits;
    [ShowIf(nameof(UseLimits))] public float LowerTranslation = -1;
    [ShowIf(nameof(UseLimits))] public float UpperTranslation = 1;
    public bool UseMotor;

    internal Settings Travel(float axisAngle)
    {
        float a = Finite(LowerTranslation), b = Finite(UpperTranslation);
        return new(Finite(axisAngle) % 360, UseLimits, MathF.Min(a, b), MathF.Max(a, b));
    }
}

[AddComponentMenu("Physics 2D/Slider Joint 2D")]
public sealed class SliderJoint2D : AxisJoint2D
{
    [ShowIf(nameof(UseMotor))] public float MaxMotorForce = 100;
    public float AxisAngle;
    [ShowIf(nameof(UseMotor))] public float MotorSpeed = 1;
    internal override Settings ReadSettings() => Travel(AxisAngle);
    internal override Motor ReadMotor() => new(UseMotor, Finite(MotorSpeed), NonNegative(MaxMotorForce));
    internal override void ApplyMotor(B2JointId id, Motor motor)
    {
        B2PrismaticJoints.b2PrismaticJoint_EnableMotor(id, motor.Enabled);
        B2PrismaticJoints.b2PrismaticJoint_SetMotorSpeed(id, motor.Speed);
        B2PrismaticJoints.b2PrismaticJoint_SetMaxMotorForce(id, motor.Maximum);
    }

    internal override B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings)
    {
        var def = B2Joints.b2DefaultPrismaticJointDef();
        def.@base = frames;
        def.enableLimit = settings.Limits;
        def.lowerTranslation = settings.Lower;
        def.upperTranslation = settings.Upper;
        return B2Joints.b2CreatePrismaticJoint(world, def);
    }
}

[AddComponentMenu("Physics 2D/Wheel Joint 2D")]
public sealed class WheelJoint2D : AxisJoint2D
{
    public float Frequency = 4;
    public float DampingRatio = .7f;
    [ShowIf(nameof(UseMotor))] public float MaxMotorTorque = 100;
    public float AxisAngle = 90;
    [ShowIf(nameof(UseMotor))] public float MotorSpeed = 180;
    internal override Settings ReadSettings() => Travel(AxisAngle) with
    {
        Frequency = NonNegative(Frequency), Damping = NonNegative(DampingRatio)
    };
    internal override Motor ReadMotor() => new(UseMotor, Finite(MotorSpeed) * Maths.Deg2Rad, NonNegative(MaxMotorTorque));
    internal override void ApplyMotor(B2JointId id, Motor motor)
    {
        B2WheelJoints.b2WheelJoint_EnableMotor(id, motor.Enabled);
        B2WheelJoints.b2WheelJoint_SetMotorSpeed(id, motor.Speed);
        B2WheelJoints.b2WheelJoint_SetMaxMotorTorque(id, motor.Maximum);
    }

    internal override B2JointId Create(B2WorldId world, B2JointDef frames, Settings settings)
    {
        var def = B2Joints.b2DefaultWheelJointDef();
        def.@base = frames;
        def.enableLimit = settings.Limits;
        def.lowerTranslation = settings.Lower;
        def.upperTranslation = settings.Upper;
        def.enableSpring = settings.Frequency > 0;
        def.hertz = settings.Frequency;
        def.dampingRatio = settings.Damping;
        return B2Joints.b2CreateWheelJoint(world, def);
    }
}
