// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.BoneCloth;

/// <summary>One verlet particle per bone (MagicaCloth2's bone-cloth mapping).</summary>
public sealed class ClothParticle
{
    public Transform Bone = null!;
    public ClothParticle? Parent;
    public int ChainIndex;
    public int Depth;
    public bool Fixed;

    public Float3 WorldPosition;
    public Float3 PreviousPosition;
    public Float3 RestLocalPosition;
    public Quaternion RestWorldRotation = Quaternion.Identity;
    public Quaternion RestLocalRotation = Quaternion.Identity;
    public float RestLength;
}

/// <summary>Lateral distance constraint linking two sibling particles across adjacent chains.</summary>
public readonly struct ClothLateralLink
{
    public readonly int ParticleA;
    public readonly int ParticleB;
    public readonly float RestLength;

    public ClothLateralLink(int particleA, int particleB, float restLength)
    {
        ParticleA = particleA;
        ParticleB = particleB;
        RestLength = restLength;
    }
}

/// <summary>Wind configuration (MagicaCloth2 WindSettings subset).</summary>
[Serializable]
public sealed class ClothWindSettings
{
    public Float3 Direction = new(1f, 0f, 0f);
    public float Strength = 0.6f;
    /// <summary>0 = pure sin oscillation, 1 = pure per-particle noise (blend 0.7 default).</summary>
    public float Turbulence = 0.7f;
    public float Frequency = 1.2f;
    /// <summary>Scales wind by chain depth (1 = tips blow more, like depthWeight).</summary>
    public float DepthWeight = 0.6f;

    internal float Evaluate(ClothParticle particle, float time)
    {
        float sin = MathF.Sin(time * Frequency + particle.Depth * 0.9f) * 0.5f + 0.5f;
        float noise = ((particle.WorldPosition.X * 12.9898f + particle.WorldPosition.Y * 78.233f
                        + particle.WorldPosition.Z * 37.719f) * 43758.5453f) % 1f;
        noise = noise - MathF.Floor(noise);
        float oscillation = sin * (1f - Turbulence) + noise * Turbulence;
        float depthScale = 1f + DepthWeight * particle.Depth;
        return oscillation * depthScale;
    }
}

/// <summary>A sphere collider pushed against the cloth (MagicaSphereCollider subset).</summary>
[Serializable]
public sealed class ClothSphereCollider
{
    /// <summary>Transform tracked each frame (e.g. a thigh bone); null uses Center directly.</summary>
    public Transform? Bone;
    public Float3 Center;
    public float Radius = 0.12f;

    public Float3 WorldCenter => Bone != null && Bone.GameObject != null
        ? Bone.Position + Bone.Rotation * Center
        : Center;
}

/// <summary>A tapered capsule collider (thighs, torso, arms — MagicaCapsuleCollider parity).</summary>
[Serializable]
public sealed class ClothCapsuleCollider
{
    public Transform? Bone;
    public Float3 PointA = new(0f, 0.2f, 0f);
    public Float3 PointB = new(0f, -0.2f, 0f);
    public float RadiusStart = 0.12f;
    public float RadiusEnd = 0.10f;

    public void GetWorldSegment(out Float3 a, out Float3 b)
    {
        if (Bone != null && Bone.GameObject != null)
        {
            Float3 pos = Bone.Position;
            Quaternion rot = Bone.Rotation;
            a = pos + rot * PointA;
            b = pos + rot * PointB;
        }
        else
        {
            a = PointA;
            b = PointB;
        }
    }
}

/// <summary>A half-space plane collider (ground/floor contact — MagicaPlaneCollider parity).</summary>
[Serializable]
public sealed class ClothPlaneCollider
{
    public Transform? Bone;
    public Float3 Point = Float3.Zero;
    public Float3 Normal = Float3.UnitY;

    public void GetWorldPlane(out Float3 origin, out Float3 normal)
    {
        if (Bone != null && Bone.GameObject != null)
        {
            origin = Bone.Position + Bone.Rotation * Point;
            normal = Float3.Normalize(Bone.Rotation * Normal);
        }
        else
        {
            origin = Point;
            normal = Float3.LengthSquared(Normal) > 1e-8f ? Float3.Normalize(Normal) : Float3.UnitY;
        }
    }
}

/// <summary>
/// Commercial-hardened bone cloth solver: fixed-timestep substepped verlet
/// integration, teleport/dash reset clamp, parent distance + lateral sibling sheet constraints,
/// angular cone &amp; max-distance backstop limits, sphere/capsule/plane collision push-out,
/// distance LOD culling/fading, and world-rotation bone write-back after Animator evaluation.
/// </summary>
[AddComponentMenu("Bone Cloth")]
[ExecutionOrder(2000)]
public sealed class BoneClothComponent : MonoBehaviour
{
    /// <summary>Chain roots (e.g. Skirt_01..Skirt_08, Cape_L/M/R). Every descendant becomes a particle.</summary>
    [SerializeField] private List<Transform> _rootBones = new();

    public ClothWindSettings Wind = new();
    [SerializeField] private List<ClothSphereCollider> _colliders = new();
    [SerializeField] private List<ClothCapsuleCollider> _capsuleColliders = new();
    [SerializeField] private List<ClothPlaneCollider> _planeColliders = new();

    public float Gravity = -9.8f;
    /// <summary>Velocity damping per second (0 = none, higher = heavier drag).</summary>
    public float Damping = 2.5f;
    /// <summary>Constraint iterations per substep.</summary>
    public int ConstraintIterations = 3;
    /// <summary>Stiffness of the rest-pose spring toward the animated bone (0 = free swing, 1 = rigid).</summary>
    public float Stiffness = 0.35f;

    /// <summary>Fixed physics substep in seconds (default 90 Hz = 1/90s).</summary>
    public float FixedTimestep = 1f / 90f;
    /// <summary>Upper bound on substeps per frame to prevent spiral-of-death during frame hitches.</summary>
    public int MaxSubsteps = 4;
    /// <summary>If fixed roots jump farther than this in a single frame, reset cloth smoothly (prevents dash/respawn explosions).</summary>
    public float TeleportDistance = 1.5f;

    /// <summary>Maximum allowed angular deviation (degrees) from the animated parent-to-child rest direction (&lt;= 0 disables).</summary>
    public float MaxAngleDegrees = 75f;
    /// <summary>Optional maximum distance a particle may drift from its animated bone position (&lt;= 0 disables).</summary>
    public float MaxDistanceFromAnimated = 0f;

    /// <summary>Connect sibling chains at matching depth to keep capes and skirts from splitting apart.</summary>
    public bool EnableLateralConstraints = true;
    /// <summary>Wrap the last chain back to chain 0 (set true for 360° skirts, false for open capes).</summary>
    public bool LoopLateral = false;
    /// <summary>Lateral distance constraint compliance in [0, 1].</summary>
    public float LateralStiffness = 0.5f;

    /// <summary>Distance from camera where cloth starts fading smoothly back to animated pose (&lt;= 0 disables LOD).</summary>
    public float LodBlendDistance = 25f;
    /// <summary>Distance from camera where cloth simulation pauses completely (&lt;= 0 disables LOD).</summary>
    public float LodDisableDistance = 35f;

    /// <summary>Optional override camera position for deterministic testing or custom culling.</summary>
    [NonSerialized] public Float3? ReferenceCameraPosition;

    private readonly List<ClothParticle> _particles = new();
    private readonly List<ClothLateralLink> _lateralLinks = new();
    private readonly List<Camera> _cameraScratch = new();
    private bool _initialized;
    private float _stepAccumulator;
    private Float3 _lastRootAnchor;
    private bool _hasLastRootAnchor;
    private bool _wasLodCulled;

    public IReadOnlyList<ClothParticle> Particles => _particles;
    public IReadOnlyList<ClothLateralLink> LateralLinks => _lateralLinks;
    public IReadOnlyList<ClothSphereCollider> Colliders => _colliders;
    public IReadOnlyList<ClothCapsuleCollider> CapsuleColliders => _capsuleColliders;
    public IReadOnlyList<ClothPlaneCollider> PlaneColliders => _planeColliders;
    public bool IsLodCulled => _wasLodCulled;

    public void AddRootBone(Transform root)
    {
        _rootBones.Add(root);
        _initialized = false;
    }

    public void AddCollider(ClothSphereCollider collider) => _colliders.Add(collider);
    public void AddCapsuleCollider(ClothCapsuleCollider collider) => _capsuleColliders.Add(collider);
    public void AddPlaneCollider(ClothPlaneCollider collider) => _planeColliders.Add(collider);

    public override void OnEnable()
    {
        _initialized = false;
        _stepAccumulator = 0f;
        _hasLastRootAnchor = false;
        _wasLodCulled = false;
    }

    /// <summary>Resets all particles cleanly to their current animated bone positions with zero velocity.</summary>
    public void ResetCloth()
    {
        for (int i = 0; i < _particles.Count; i++)
        {
            ClothParticle p = _particles[i];
            if (p.Bone == null || p.Bone.GameObject == null) continue;
            Float3 pos = p.Bone.Position;
            p.WorldPosition = pos;
            p.PreviousPosition = pos;
        }
        _stepAccumulator = 0f;
        UpdateRootAnchor();
    }

    /// <summary>(Re)builds the particle set and lateral links from the current bone hierarchy.</summary>
    public void Initialize()
    {
        _particles.Clear();
        _lateralLinks.Clear();

        var chainBuckets = new List<List<int>>(_rootBones.Count);
        for (int c = 0; c < _rootBones.Count; c++)
        {
            Transform root = _rootBones[c];
            if (root == null || root.GameObject == null) continue;
            var chainIndices = new List<int>();
            BuildChain(root, parent: null, chainIndex: chainBuckets.Count, depth: 0, fixedRoot: true, chainIndices);
            chainBuckets.Add(chainIndices);
        }

        if (EnableLateralConstraints && chainBuckets.Count >= 2)
        {
            int pairCount = LoopLateral ? chainBuckets.Count : chainBuckets.Count - 1;
            for (int c = 0; c < pairCount; c++)
            {
                List<int> chainA = chainBuckets[c];
                List<int> chainB = chainBuckets[(c + 1) % chainBuckets.Count];
                int minLen = Math.Min(chainA.Count, chainB.Count);
                for (int d = 1; d < minLen; d++)
                {
                    int idxA = chainA[d];
                    int idxB = chainB[d];
                    if (idxA == idxB) continue;
                    float dist = Float3.Length(_particles[idxA].WorldPosition - _particles[idxB].WorldPosition);
                    if (dist > 1e-4f)
                        _lateralLinks.Add(new ClothLateralLink(idxA, idxB, dist));
                }
            }
        }

        _stepAccumulator = 0f;
        _wasLodCulled = false;
        UpdateRootAnchor();
        _initialized = true;
    }

    private void BuildChain(Transform bone, ClothParticle? parent, int chainIndex, int depth, bool fixedRoot, List<int> chainIndices)
    {
        var particle = new ClothParticle
        {
            Bone = bone,
            Parent = parent,
            ChainIndex = chainIndex,
            Depth = depth,
            Fixed = fixedRoot,
            WorldPosition = bone.Position,
            PreviousPosition = bone.Position,
            RestLocalPosition = bone.LocalPosition,
            RestWorldRotation = bone.Rotation,
            RestLocalRotation = bone.LocalRotation,
            RestLength = parent != null ? Float3.Length(bone.Position - parent.WorldPosition) : 0f,
        };
        int idx = _particles.Count;
        _particles.Add(particle);
        chainIndices.Add(idx);

        for (int i = 0; i < bone.ChildCount; i++)
            BuildChain(bone.GetChild(i), particle, chainIndex, depth + 1, fixedRoot: false, chainIndices);
    }

    public override void LateUpdate()
    {
        Simulate(Time.DeltaTime, Time.TimeSinceStartup);
    }

    /// <summary>Deterministic simulation entry point (called by LateUpdate and unit tests).</summary>
    public void Simulate(float deltaTime, float windTime)
    {
        if (!_initialized) Initialize();
        if (_particles.Count == 0) return;
        if (deltaTime <= 0f) return;

        // --- Distance LOD culling / blending ---------------------------------------------
        float lodWeight = EvaluateLodWeight();
        if (lodWeight <= 0.001f)
        {
            _wasLodCulled = true;
            _stepAccumulator = 0f;
            return;
        }
        if (_wasLodCulled)
        {
            _wasLodCulled = false;
            ResetCloth();
        }

        // --- Teleport / large jump clamp -------------------------------------------------
        if (CheckTeleportAndReset())
            return;

        // --- Fixed-dt substepping --------------------------------------------------------
        float fixedDt = MathF.Max(FixedTimestep, 1f / 240f);
        int maxSteps = Math.Max(MaxSubsteps, 1);
        float maxFrameDt = fixedDt * maxSteps;
        _stepAccumulator += MathF.Min(deltaTime, maxFrameDt);

        int steps = 0;
        while (_stepAccumulator >= fixedDt && steps < maxSteps)
        {
            StepFixed(fixedDt, windTime);
            _stepAccumulator -= fixedDt;
            steps++;
        }

        // If frame dt was smaller than fixedDt on the very first frame, still keep fixed roots pinned.
        if (steps == 0)
        {
            PinFixedRoots();
            if (deltaTime > 0f && deltaTime < fixedDt)
            {
                StepFixed(deltaTime, windTime);
                _stepAccumulator = 0f;
            }
        }

        WriteBackBones(lodWeight);
    }

    private float EvaluateLodWeight()
    {
        if (LodDisableDistance <= 0f)
            return 1f;

        Float3? camPos = ReferenceCameraPosition;
        if (!camPos.HasValue)
        {
            XEngine.Runtime.Resources.Scene? scene = GameObject?.Scene ?? XEngine.Runtime.Resources.Scene.Current;
            if (scene != null)
            {
                _cameraScratch.Clear();
                scene.CollectEnabledCameras(_cameraScratch);
                if (_cameraScratch.Count > 0 && _cameraScratch[0].GameObject != null)
                    camPos = _cameraScratch[0].Transform.Position;
            }
        }
        if (!camPos.HasValue)
            return 1f;

        Float3 anchor = ComputeCurrentRootAnchor();
        float dist = Float3.Length(anchor - camPos.Value);
        if (dist >= LodDisableDistance)
            return 0f;
        if (LodBlendDistance > 0f && LodBlendDistance < LodDisableDistance && dist > LodBlendDistance)
            return 1f - (dist - LodBlendDistance) / (LodDisableDistance - LodBlendDistance);
        return 1f;
    }

    private Float3 ComputeCurrentRootAnchor()
    {
        Float3 sum = Float3.Zero;
        int count = 0;
        for (int i = 0; i < _particles.Count; i++)
        {
            ClothParticle p = _particles[i];
            if (!p.Fixed || p.Bone == null || p.Bone.GameObject == null) continue;
            sum += p.Bone.Position;
            count++;
        }
        return count > 0 ? sum / count : (Transform != null ? Transform.Position : Float3.Zero);
    }

    private void UpdateRootAnchor()
    {
        _lastRootAnchor = ComputeCurrentRootAnchor();
        _hasLastRootAnchor = true;
    }

    private bool CheckTeleportAndReset()
    {
        Float3 currentAnchor = ComputeCurrentRootAnchor();
        if (_hasLastRootAnchor && TeleportDistance > 0f)
        {
            float jumpSq = Float3.LengthSquared(currentAnchor - _lastRootAnchor);
            if (jumpSq > TeleportDistance * TeleportDistance)
            {
                ResetCloth();
                return true;
            }
        }
        _lastRootAnchor = currentAnchor;
        _hasLastRootAnchor = true;
        return false;
    }

    private void PinFixedRoots()
    {
        for (int i = 0; i < _particles.Count; i++)
        {
            ClothParticle p = _particles[i];
            if (!p.Fixed) continue;
            p.WorldPosition = p.Bone.Position;
            p.PreviousPosition = p.WorldPosition;
        }
    }

    private void StepFixed(float dt, float windTime)
    {
        Float3 windDir = Float3.LengthSquared(Wind.Direction) > 1e-8f
            ? Float3.Normalize(Wind.Direction)
            : Float3.UnitX;
        float dampingFactor = MathF.Exp(-MathF.Max(Damping, 0f) * dt);
        float dtSq = dt * dt;

        // --- Verlet integration ----------------------------------------------------------
        for (int i = 0; i < _particles.Count; i++)
        {
            ClothParticle particle = _particles[i];
            if (particle.Fixed)
            {
                particle.WorldPosition = particle.Bone.Position;
                particle.PreviousPosition = particle.WorldPosition;
                continue;
            }

            Float3 velocity = (particle.WorldPosition - particle.PreviousPosition) * dampingFactor;
            particle.PreviousPosition = particle.WorldPosition;

            Float3 acceleration = new Float3(0f, Gravity, 0f);
            if (Wind.Strength != 0f)
                acceleration += windDir * (Wind.Strength * Wind.Evaluate(particle, windTime));

            Float3 animated = particle.Bone.Position;
            acceleration += (animated - particle.WorldPosition) * (Stiffness * 60f);

            particle.WorldPosition += velocity + acceleration * dtSq;
        }

        // --- Iterative constraint solver -------------------------------------------------
        int iterations = Math.Max(ConstraintIterations, 1);
        float maxAngleRad = MaxAngleDegrees > 0f ? MaxAngleDegrees * (MathF.PI / 180f) : 0f;
        float cosMaxAngle = maxAngleRad > 0f ? MathF.Cos(maxAngleRad) : -1f;
        float lateralCompliance = Math.Clamp(LateralStiffness, 0f, 1f) * 0.5f;

        for (int iter = 0; iter < iterations; iter++)
        {
            // 1. Parent distance + angular cone + max-distance tether
            for (int i = 0; i < _particles.Count; i++)
            {
                ClothParticle particle = _particles[i];
                if (particle.Fixed || particle.Parent == null) continue;

                Float3 toParent = particle.Parent.WorldPosition - particle.WorldPosition;
                float distance = Float3.Length(toParent);
                if (distance > 1e-5f)
                {
                    float diff = (distance - particle.RestLength) / distance;
                    if (particle.Parent.Fixed)
                    {
                        particle.WorldPosition += toParent * diff;
                    }
                    else
                    {
                        Float3 corr = toParent * (diff * 0.5f);
                        particle.Parent.WorldPosition -= corr;
                        particle.WorldPosition += corr;
                    }
                }

                // Angular cone clamp around the parent's animated rest direction
                if (maxAngleRad > 0f && Float3.LengthSquared(particle.RestLocalPosition) > 1e-8f)
                {
                    Transform parentBone = particle.Parent.Bone;
                    Float3 restDir = Float3.Normalize(parentBone.Rotation * particle.RestLocalPosition);
                    Float3 offset = particle.WorldPosition - particle.Parent.WorldPosition;
                    float len = Float3.Length(offset);
                    if (len > 1e-5f)
                    {
                        Float3 curDir = offset / len;
                        float cosAng = Float3.Dot(restDir, curDir);
                        if (cosAng < cosMaxAngle)
                        {
                            Float3 perp = curDir - restDir * cosAng;
                            float perpLen = Float3.Length(perp);
                            Float3 clampedDir = perpLen > 1e-5f
                                ? Float3.Normalize(restDir * cosMaxAngle + (perp / perpLen) * MathF.Sin(maxAngleRad))
                                : restDir;
                            particle.WorldPosition = particle.Parent.WorldPosition + clampedDir * len;
                        }
                    }
                }

                // Max distance tether to animated bone pose
                if (MaxDistanceFromAnimated > 0f)
                {
                    Float3 animated = particle.Bone.Position;
                    Float3 delta = particle.WorldPosition - animated;
                    float distSq = Float3.LengthSquared(delta);
                    float maxD = MaxDistanceFromAnimated;
                    if (distSq > maxD * maxD && distSq > 1e-8f)
                        particle.WorldPosition = animated + delta * (maxD / MathF.Sqrt(distSq));
                }
            }

            // 2. Lateral sheet constraints across sibling chains
            if (EnableLateralConstraints && lateralCompliance > 0f && _lateralLinks.Count > 0)
            {
                for (int l = 0; l < _lateralLinks.Count; l++)
                {
                    ClothLateralLink link = _lateralLinks[l];
                    ClothParticle a = _particles[link.ParticleA];
                    ClothParticle b = _particles[link.ParticleB];
                    if (a.Fixed && b.Fixed) continue;

                    Float3 delta = b.WorldPosition - a.WorldPosition;
                    float dist = Float3.Length(delta);
                    if (dist > 1e-5f)
                    {
                        float error = (dist - link.RestLength) / dist * lateralCompliance;
                        Float3 corr = delta * error;
                        if (!a.Fixed) a.WorldPosition += corr;
                        if (!b.Fixed) b.WorldPosition -= corr;
                    }
                }
            }

            // 3. Colliders (spheres, tapered capsules, planes)
            for (int i = 0; i < _particles.Count; i++)
            {
                ClothParticle particle = _particles[i];
                if (particle.Fixed) continue;

                // Sphere colliders
                for (int c = 0; c < _colliders.Count; c++)
                {
                    ClothSphereCollider collider = _colliders[c];
                    Float3 center = collider.WorldCenter;
                    Float3 toParticle = particle.WorldPosition - center;
                    float distSq = Float3.LengthSquared(toParticle);
                    float radius = collider.Radius;
                    if (distSq < radius * radius && distSq > 1e-8f)
                    {
                        float d = MathF.Sqrt(distSq);
                        particle.WorldPosition = center + toParticle * (radius / d);
                    }
                }

                // Tapered capsule colliders
                for (int c = 0; c < _capsuleColliders.Count; c++)
                {
                    ClothCapsuleCollider cap = _capsuleColliders[c];
                    cap.GetWorldSegment(out Float3 a, out Float3 b);
                    Float3 ab = b - a;
                    float abLenSq = Float3.LengthSquared(ab);
                    float t = abLenSq > 1e-8f ? Math.Clamp(Float3.Dot(particle.WorldPosition - a, ab) / abLenSq, 0f, 1f) : 0f;
                    Float3 closest = a + ab * t;
                    float radius = Maths.Lerp(cap.RadiusStart, cap.RadiusEnd, t);
                    Float3 toParticle = particle.WorldPosition - closest;
                    float distSq = Float3.LengthSquared(toParticle);
                    if (distSq < radius * radius && distSq > 1e-8f)
                    {
                        float d = MathF.Sqrt(distSq);
                        particle.WorldPosition = closest + toParticle * (radius / d);
                    }
                }

                // Plane colliders
                for (int c = 0; c < _planeColliders.Count; c++)
                {
                    ClothPlaneCollider plane = _planeColliders[c];
                    plane.GetWorldPlane(out Float3 origin, out Float3 normal);
                    float signedDist = Float3.Dot(particle.WorldPosition - origin, normal);
                    if (signedDist < 0f)
                        particle.WorldPosition -= normal * signedDist;
                }
            }
        }
    }

    private void WriteBackBones(float lodWeight)
    {
        for (int i = 0; i < _particles.Count; i++)
        {
            ClothParticle particle = _particles[i];
            if (particle.Fixed || particle.Parent == null) continue;
            Transform bone = particle.Bone;
            Transform? parentBone = bone.Parent;
            if (parentBone == null) continue;

            Float3 animatedPos = bone.Position;
            Float3 blendedPos = lodWeight < 0.999f
                ? animatedPos + (particle.WorldPosition - animatedPos) * lodWeight
                : particle.WorldPosition;

            Float3 currentParentPosition = particle.Parent.Bone.Position;
            Float3 simulatedDirection = blendedPos - currentParentPosition;
            if (Float3.LengthSquared(simulatedDirection) < 1e-8f) continue;
            simulatedDirection = Float3.Normalize(simulatedDirection);

            Float3 restDirection = particle.RestLocalPosition;
            if (Float3.LengthSquared(restDirection) < 1e-8f) continue;
            restDirection = Float3.Normalize(parentBone.Rotation * restDirection);

            Quaternion correction = FromToRotation(restDirection, simulatedDirection);
            Quaternion targetRotation = correction * parentBone.Rotation * particle.RestLocalRotation;
            bone.Rotation = lodWeight < 0.999f
                ? Quaternion.Slerp(bone.Rotation, targetRotation, lodWeight)
                : targetRotation;
            bone.Position = blendedPos;
        }
    }

    private static Quaternion FromToRotation(Float3 from, Float3 to)
    {
        float dot = Float3.Dot(from, to);
        if (dot > 0.99999f)
            return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Float3 axis = MathF.Abs(from.Y) < 0.9f ? Float3.Normalize(Float3.Cross(from, Float3.UnitY)) : Float3.UnitX;
            float half = MathF.PI;
            return new Float4(axis * MathF.Sin(half * 0.5f), MathF.Cos(half * 0.5f));
        }
        Float3 cross = Float3.Cross(from, to);
        float w = MathF.Sqrt((1f + dot) * 0.5f);
        float s = MathF.Sqrt(MathF.Max(1f - w * w, 0f)) / MathF.Max(Float3.Length(cross), 1e-6f);
        return new Float4(cross * s, w);
    }
}
