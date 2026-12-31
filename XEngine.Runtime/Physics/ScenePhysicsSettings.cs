// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Project defaults retained by a scene until a physics user requests
/// a world. An immutable snapshot avoids capturing settings or editor callbacks.</summary>
internal sealed class ScenePhysicsSettings
{
    public required Float3 Gravity { get; init; }
    public required int SolverIterations { get; init; }
    public required int RelaxIterations { get; init; }
    public required int Substep { get; init; }
    public required bool AllowSleep { get; init; }
    public required bool UseMultithreading { get; init; }
    public required bool AutoSyncTransforms { get; init; }
    public required bool EnhancedDeterminism { get; init; }
    public required PhysicsThreadModel ThreadModel { get; init; }
    public required bool EnableAuxiliaryContactPoints { get; init; }
    public required bool PersistentContactManifold { get; init; }
    public required float SpeculativeRelaxationFactor { get; init; }
    public required float SweepVelocityThreshold { get; init; }
    public required float BounceThreshold { get; init; }
    public required bool QueriesHitTriggers { get; init; }
    public required PhysicsMaterial? DefaultMaterial { get; init; }

    internal void Apply(PhysicsWorld world)
    {
        world.Gravity = Gravity;
        world.SolverIterations = SolverIterations;
        world.RelaxIterations = RelaxIterations;
        world.Substep = Substep;
        world.AllowSleep = AllowSleep;
        world.UseMultithreading = UseMultithreading;
        world.AutoSyncTransforms = AutoSyncTransforms;
        world.EnhancedDeterminism = EnhancedDeterminism;
        world.ThreadModel = ThreadModel;
        world.EnableAuxiliaryContactPoints = EnableAuxiliaryContactPoints;
        world.PersistentContactManifold = PersistentContactManifold;
        world.SpeculativeRelaxationFactor = SpeculativeRelaxationFactor;
        world.SweepVelocityThreshold = SweepVelocityThreshold;
        world.BounceThreshold = BounceThreshold;
        world.QueriesHitTriggers = QueriesHitTriggers;
        world.DefaultMaterial = DefaultMaterial!;
    }

    internal void Apply(PhysicsWorld2D world)
    {
        world.Gravity = new Float2(Gravity.X, Gravity.Y);
        world.AutoSyncTransforms = AutoSyncTransforms;
        world.QueriesHitTriggers = QueriesHitTriggers;
    }
}
