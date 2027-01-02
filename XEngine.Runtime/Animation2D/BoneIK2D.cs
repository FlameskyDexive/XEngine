// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum BoneIKMethod2D { TwoBone, CCD, FABRIK }

/// <summary>Runs after the animation clock. Chain is ordered from root to end effector.</summary>
[AddComponentMenu("2D/Bone IK 2D")]
[ExecutionOrder(200)]
public sealed class BoneIK2D : MonoBehaviour
{
    public BoneIKMethod2D Method;
    public GameObject? Target;
    public Bone2D[] Chain = [];
    public bool Reverse;
    public int Iterations = 8;

    public override void LateUpdate()
    {
        if (Target is { IsDisposed: false }) Solve(Target.Transform.Position.XY);
    }

    public void Solve(Float2 target)
    {
        int iterations = Math.Clamp(Iterations, 1, 64);
        switch (Method)
        {
            case BoneIKMethod2D.TwoBone when Chain.Length == 2:
                IKSolver2D.SolveTwoBone(Chain[0], Chain[1], target, Reverse);
                break;
            case BoneIKMethod2D.CCD: IKSolver2D.SolveCCD(Chain, target, iterations); break;
            case BoneIKMethod2D.FABRIK: IKSolver2D.SolveFABRIK(Chain, target, iterations); break;
        }
    }
}
