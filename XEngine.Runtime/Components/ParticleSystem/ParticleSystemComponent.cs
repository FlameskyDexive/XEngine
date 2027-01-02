// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Vector;

namespace XEngine.Runtime.ParticleSystem;

/// <summary>
/// A GPU-instanced particle system component.
/// Particles are rendered using instanced rendering for optimal performance.
/// </summary>
[AddComponentMenu("Effects/Particle System")]
[ExecuteAlways]
[ExecutionOrder(300)] // Sample sockets after BoneIK2D (200).
[ComponentIcon("\ue2ca")] // WandMagicSparkles
public class ParticleSystemComponent : MonoBehaviour
{
    #region Configuration

    public AssetRef<Material> Material;
    public int MaxParticles = 1000;
    public float Duration = 5.0f;
    public bool Looping = true;
    public bool PlayOnEnable = true;
    public bool Prewarm = false;
    /// <summary>Nonzero seeds make Play/Simulate replays deterministic; zero uses automatic randomness.</summary>
    public uint RandomSeed;
    /// <summary>Optional emission socket. Existing particles stay in the selected simulation space.</summary>
    public Bone2D? EmissionBone;
    /// <summary>Offset in bone coordinates. X = bone length places the emitter at the tip.</summary>
    public Float2 BoneOffset;
    private Transform? Socket => EmissionBone is { IsDisposed: false } bone ? bone.Transform : null;
    private Float3 EmitterPosition => Socket?.TransformPoint(new Float3(BoneOffset.X, BoneOffset.Y, 0)) ?? Transform.Position;

    public SimulationSpace SimulationSpace = SimulationSpace.Local;
    /// <summary>Controls how transform hierarchy scale affects emission shape and particle size (Unity parity).</summary>
    public ParticleScalingMode ScalingMode = ParticleScalingMode.Hierarchy;

    /// <summary>Seconds before the system starts emitting.</summary>
    public float StartDelay = 0f;
    /// <summary>Playback speed multiplier for particle simulation (0 = HitStop freeze, &gt;1 = accelerated VFX).</summary>
    public float SimulationSpeed = 1.0f;
    /// <summary>Billboard render mode: 0 = view-plane, 1 = velocity-stretched.</summary>
    public ParticleRenderMode RenderMode = ParticleRenderMode.Billboard;
    public ParticleRenderAlignment RenderAlignment = ParticleRenderAlignment.View;
    /// <summary>Meters pushed toward the camera for transparent sorting
    /// (bigger = drawn later/on top).</summary>
    public float SortingFudge = 0f;
    /// <summary>Velocity stretch factors for stretched-billboard rendering.</summary>
    public float VelocityScale = 1f;
    public float LengthScale = 1f;
    /// <summary>Local-space pivot offset (in particle size multiples, matching Unity ParticleSystemRenderer.pivot).</summary>
    public Float3 Pivot = Float3.Zero;
    /// <summary>Per-axis random flip probability [0..1] (matching Unity ParticleSystemRenderer.flip).</summary>
    public Float3 Flip = Float3.Zero;
    /// <summary>rpgvfx: mesh render mode — instances draw this mesh instead of the quad
    /// (billboarding is replaced by the instance transform; material must set the
    /// PARTICLE_MESH keyword, applied automatically on render collect).</summary>
    public AssetRef<Mesh> RenderMesh;

    #endregion

    #region Modules

    public InitialModule Initial = new() { Enabled = true };
    public EmissionModule Emission = new() { Enabled = true };
    public SizeOverLifetimeModule SizeOverLifetime = new();
    public ColorOverLifetimeModule ColorOverLifetime = new();
    public RotationOverLifetimeModule RotationOverLifetime = new();
    public VelocityOverLifetimeModule VelocityOverLifetime = new();
    public ForceOverLifetimeModule ForceOverLifetime = new();
    public CollisionModule Collision = new();
    public UVModule UV = new();
    public LightModule Light = new();
    public SizeBySpeedModule SizeBySpeed = new();
    public NoiseModule Noise = new();
    // rpgvfx port additions:
    public LimitVelocityOverLifetimeModule LimitVelocity = new();
    public InheritVelocityModule InheritVelocity = new();
    public TrailsModule Trails = new();
    public SubEmitterModule SubEmitters = new();
    public ParticleCustomDataModule CustomData = new();

    #endregion

    #region State

    private List<Particle> _particles = new();
    private Random _random = new();
    private float _time = 0;
    private bool _isPlaying = false;
    private bool _paused;
    private bool _emissionComplete;
    private float _delayRemaining = 0f;
    private SimulationSpace _prevSimulationSpace = SimulationSpace.Local;
    private PropertyState _properties = new();
    public int SortingLayer;
    public int SortingOrder;

    public string SortingLayerName
    {
        get => Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = Rendering.SortingLayer.NameToID(value);
    }

    public SpriteMaskInteraction MaskInteraction = SpriteMaskInteraction.None;

    [System.NonSerialized] private PropertyState? _propertyBlock;

    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        _propertyBlock = properties == null || properties.IsEmpty
            ? null
            : MaterialPropertyBlock.CloneDeep(properties.State);
    }

    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.CopyFrom(_propertyBlock);
    }

    public bool HasPropertyBlock() => _propertyBlock != null && !_propertyBlock.IsEmpty;
    /// <summary>Break distance emission on discontinuities longer than this. Zero disables automatic breaks.</summary>
    public float TeleportDistance;
    /// <summary>Optional local clock shared with animated weapons and ribbons.</summary>
    public ActionClock2D? Clock;
    [NonSerialized] internal bool PreviewControlled;
    private Transform? _lastSocket;
    private Float2 _lastOffset;
    private Float4x4 _previousLocal;
    private bool _sampleLate, _frozen;
    private Float3 _lastEmitterPosition;
    private Float3 _emitterStepStart;
    private Float3 _emitterWorldVelocity;

    // GPU instancing data - separate arrays for clean API
    private Mesh _quadMesh;
    private Float4x4[] _transforms = Array.Empty<Float4x4>();
    private Float4[] _colors = Array.Empty<Float4>();
    private Float4[] _customData = Array.Empty<Float4>();
    private InstanceData[] _instanceData = Array.Empty<InstanceData>();
    private readonly List<InstancedMeshRenderable> _particleRenderables = new(2);
    private bool SpriteSequence => UV.Enabled && UV.Mode == UVAnimationMode.Sprites;
    private Texture2D?[] _frameTextures = [];
    private readonly List<PropertyState> _frameProperties = new();
    private Material? _spriteParticleMaterial;
    private const int MaxInstancesPerBatch = 1023;
    private AABB _bounds; // Computed bounds from particle positions + sizes
    private Material? _orientedMaterial;
    private Material? _orientedMaterialSource;
    private ulong _orientedMaterialState;
    private string? _orientedMaterialKeywords;

    // Optional per-particle 8-float CustomData texture (2 x capacity RGBA32F):
    // texel (0, i) = Custom1.xyzw, texel (1, i) = Custom2.xyzw. Allocated lazily only when
    // CustomData.Enabled && CustomData.UseCustomDataTexture, uploaded via CommandBuffer.UpdateTexture.
    private Texture2D? _customDataTexture;
    private Float4[] _customDataPixels = Array.Empty<Float4>();
    private int _customDataTextureHeight;
    private int _customDataUploadRows;
    private bool _customDataTextureDirty;
    private Action<CommandBuffer>? _customDataUploadDelegate;

    // Stable light proxies, one per particle slot. Reusing the same proxy for the same slot
    // across frames means the BVH refits its leaf in place when the particle moves instead of
    // re-registering a fresh light every frame (which would dirty topology and force rebuilds).
    // Allocated lazily the first time the LightModule is enabled.
    private ParticleLightProxy[] _lightProxies = Array.Empty<ParticleLightProxy>();

    #endregion

    #region Lifecycle

    public override void OnEnable()
    {
        base.OnEnable();

        // Create quad mesh for particle rendering if not already created
        if (_quadMesh == null)
        {
            CreateQuadMesh();
        }

        if (PlayOnEnable && !_isPlaying)
        {
            Play();
        }
    }

    public override void Update()
    {
        _sampleLate = Socket != null;
        if (!_sampleLate && !PreviewControlled) Simulate(Time.DeltaTime);
    }

    public override void LateUpdate()
    {
        if (_sampleLate && !PreviewControlled) Simulate(Time.DeltaTime);
    }

    /// <summary>Advance the current preview by one step and leave it paused, preserving the emission clock.</summary>
    public void StepPreview(float seconds = 1f / 60)
    {
        if (Application.IsPlaying || seconds <= 0 || !float.IsFinite(seconds)) return;
        // Consecutive editor steps are contiguous samples, unlike a user resuming after a pause.
        if (_paused) { _paused = false; _isPlaying = true; }
        else if (!_isPlaying) Play();
        Simulate(seconds);
        Pause();
    }

    /// <summary>Advances the same simulation used by Update, without depending on wall-clock time.</summary>
    public void Simulate(float deltaTime)
    {
        // Migrate particles when simulation space changes
        if (_prevSimulationSpace != SimulationSpace)
        {
            MigrateParticleSpace(_prevSimulationSpace, SimulationSpace);
            _prevSimulationSpace = SimulationSpace;
            ResetMotion();
        }

        if (!_isPlaying || deltaTime <= 0f || !float.IsFinite(deltaTime))
            return;

        float speed = float.IsFinite(SimulationSpeed) ? MathF.Max(0f, SimulationSpeed) : 1f;
        deltaTime *= speed * ActionClock2D.Rate(Clock);
        Collision.BeginStep();
        UV.PrepareSequence();
        if (deltaTime <= 0f || !float.IsFinite(deltaTime))
        {
            _frozen = true;
            return;
        }
        if (_frozen || !ReferenceEquals(_lastSocket, Socket) || _lastOffset != BoneOffset ||
            (TeleportDistance > 0 && Float3.DistanceSquared(EmitterPosition, _lastEmitterPosition) >
                TeleportDistance * TeleportDistance))
            ResetMotion();

        // rpgvfx: track the emitter's world velocity (transform delta per frame) so the
        // InheritVelocity module can hand it to freshly spawned particles. Runs before any
        // early-out so the velocity is valid on the first frame after Play().
        if (deltaTime > 0f)
        {
            Float3 position = EmitterPosition;
            InheritVelocity.EmitterVelocity = (position - _lastEmitterPosition) / deltaTime;
            _emitterStepStart = _lastEmitterPosition;
            _emitterWorldVelocity = InheritVelocity.EmitterVelocity;
            _lastEmitterPosition = position;
        }

        if (_delayRemaining > 0f)
        {
            float delayStep = MathF.Min(_delayRemaining, deltaTime);
            _delayRemaining -= delayStep;
            deltaTime -= delayStep;
            _emitterStepStart += _emitterWorldVelocity * delayStep;
        }

        while (deltaTime > 0f)
        {
            bool emitting = !_emissionComplete && Duration > 0f;
            float step = emitting ? MathF.Min(deltaTime, Duration - _time) : deltaTime;
            if (step > 0f)
            {
                if (emitting)
                    _time += step;
                SimulateStep(step, emitting);
                deltaTime -= step;
            }

            if (emitting && _time >= Duration)
            {
                if (Looping)
                {
                    _time = 0f;
                    Emission.RestartCycle();
                }
                else
                    _emissionComplete = true;
            }
            else if (!emitting)
                _emissionComplete = true;
        }

        if (_emissionComplete && _particles.Count == 0 && !Trails.HasLiveTrails)
            _isPlaying = false;
    }

    private void SimulateStep(float deltaTime, bool emitting)
    {
        if (VelocityOverLifetime.Enabled)
            VelocityOverLifetime.ConfigureSpace(Transform.LocalToWorldMatrix, Transform.WorldToLocalMatrix, SimulationSpace);
        if (ForceOverLifetime.Enabled)
            ForceOverLifetime.ConfigureSpace(Transform.Rotation, SimulationSpace);
        Noise.AdvanceTime(deltaTime, Duration > 0f ? _time / Duration : 0f, RandomSeed);
        int existing = _particles.Count;
        // Emit new particles
        int emitCount = emitting ? Emission.CalculateEmitCount(deltaTime, _time, _random, Duration) : 0;
        for (int i = 0; i < emitCount && _particles.Count < MaxParticles; i++)
        {
            EmitParticle();
        }
        Float3 emitterStepEnd = _emitterStepStart + _emitterWorldVelocity * deltaTime;
        if (emitting)
        {
            int distanceCount = Emission.CalculateDistanceEmitCount(
                Float3.Length(emitterStepEnd - _emitterStepStart), _time / Duration, _random,
                out float firstFraction, out float fractionStep);
            for (int i = 0; i < distanceCount && _particles.Count < MaxParticles; i++)
            {
                Float3 emissionPosition = _emitterStepStart + (emitterStepEnd - _emitterStepStart) *
                    Math.Clamp(firstFraction + i * fractionStep, 0f, 1f);
                EmitParticle(emissionPosition);
            }
        }
        _emitterStepStart = emitterStepEnd;

        bool world2D = Collision.Enabled && Collision.Mode == CollisionMode.World2D;
        var world = world2D && _particles.Count != 0 ? GameObject.Scene?.ExistingPhysics2D : null;
        if (world != null && !world.PrepareParticleCasts()) world = null;
        bool local = SimulationSpace == SimulationSpace.Local;
        Float4x4 toWorld = Float4x4.Identity, toLocal = Float4x4.Identity;
        Float4x4 previous = _previousLocal;
        if (local)
        {
            _previousLocal = toWorld = SimulationToWorld;
            toLocal = ScalingMode == ParticleScalingMode.Local ? toWorld.Invert() : Transform.WorldToLocalMatrix;
        }

        // Work in-place except when callbacks may append to the particle list. Reacquire
        // the span per iteration since retiring an item shortens the list.
        bool copyForCallbacks = SubEmitters.Enabled;
        Particle copy = default;
        int impactLimit = Math.Clamp(Collision.MaxImpacts2D, 1, 8);
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            if (copyForCallbacks) copy = _particles[i];
            ref Particle particle = ref (copyForCallbacks ? ref copy : ref CollectionsMarshal.AsSpan(_particles)[i]);

            // Update lifetime
            particle.Lifetime -= deltaTime;
            particle.TotalTime += deltaTime;

            if (particle.Lifetime <= 0)
            {
                Retire(particle);
                _particles.RemoveAt(i);
                continue;
            }

            // Update particle through modules
            Noise.RemoveLastContribution(ref particle);
            Initial.OnParticleUpdate(ref particle, deltaTime);
            if (SizeOverLifetime.Enabled) SizeOverLifetime.OnParticleUpdate(ref particle, deltaTime);
            if (SizeBySpeed.Enabled) SizeBySpeed.OnParticleUpdate(ref particle, deltaTime);
            if (ColorOverLifetime.Enabled) ColorOverLifetime.OnParticleUpdate(ref particle, deltaTime);
            if (RotationOverLifetime.Enabled) RotationOverLifetime.OnParticleUpdate(ref particle, deltaTime);
            if (ForceOverLifetime.Enabled) ForceOverLifetime.OnParticleUpdate(ref particle, deltaTime);
            VelocityOverLifetime.OnParticleUpdate(ref particle, deltaTime);
            if (Noise.Enabled) Noise.OnParticleUpdate(ref particle, deltaTime);
            if (LimitVelocity.Enabled) LimitVelocity.OnParticleUpdate(ref particle, deltaTime);
            if (UV.Enabled) UV.OnParticleUpdate(ref particle, deltaTime);
            CustomData.OnParticleUpdate(ref particle, deltaTime);

            Float3 start = particle.Position;
            particle.Position += particle.Velocity * deltaTime;
            if (world != null)
            {
                Float3 velocity = local ? (toWorld * new Float4(particle.Velocity, 0)).XYZ : particle.Velocity;
                // Newly emitted particles already use this step's pose.
                Float3 a = local ? Float4x4.TransformPoint(start, i < existing ? previous : toWorld) : start;
                Float3 b = local ? Float4x4.TransformPoint(particle.Position, toWorld) : particle.Position;
                if (local && i < existing)
                    velocity += (Float4x4.TransformPoint(start, toWorld) - a) / deltaTime;
                float remaining = deltaTime;
                int budget = impactLimit;
                while (true)
                {
                    if (!Collision.Sweep2D(world, ref particle, a, b, velocity, toLocal, local, out float fraction))
                    {
                        if (remaining < deltaTime)
                            particle.Position = local ? Float4x4.TransformPoint(b, toLocal) : b;
                        break;
                    }
                    if (SubEmitters.Enabled && SubEmitters.HasTriggers(SubEmitterTrigger.Collision))
                    {
                        ToWorldSpace(particle.Position, particle.Velocity, out var pos, out var vel);
                        SubEmitters.Trigger(SubEmitterTrigger.Collision, this, pos, vel,
                            particle.Color, particle.Size, particle.Lifetime, _random);
                    }
                    if (!particle.IsAlive)
                    {
                        Retire(particle);
                        _particles.RemoveAt(i);
                        break;
                    }
                    if (--budget == 0 || fraction <= 0 || fraction >= 1) break;
                    remaining *= 1 - fraction;
                    ToWorldSpace(particle.Position, particle.Velocity, out a, out velocity);
                    b = a + velocity * remaining;
                    b.Z = a.Z; // The first sweep already integrated Z.
                }
                if (!particle.IsAlive) continue;
            }
            if (SubEmitters.Enabled)
            {
                ToWorldSpace(particle.Position, particle.Velocity, out Float3 parentPosition, out Float3 parentVelocity);
                SubEmitters.UpdateParent(particle.RandomSeed, parentPosition, parentVelocity,
                    particle.Color, particle.Size, particle.Lifetime);
            }

            // rpgvfx: trail recording happens after integration (world-space sample).
            if (Trails.Enabled)
            {
                ToWorldSpace(particle.Position, particle.Velocity,
                    out Float3 trailPos, out _);
                Trails.Record(particle.RandomSeed, trailPos, particle.Size,
                    particle.Color, Trails.Lifetime);
            }

            if (copyForCallbacks) _particles[i] = particle;
        }

        // rpgvfx: age trail points / retire dead trails.
        if (Trails.Enabled)
            Trails.Tick(deltaTime);
        SubEmitters.TickAttachedEmitters(deltaTime, _random);

        // Update collisions (bulk operation for efficiency)
        if (Collision.Enabled && !world2D && XEngine.Runtime.Build.RuntimeFeatureSwitches.IsPhysics3DEnabled)
        {
            Collision.UpdateCollisions(_particles, Collision.Mode == CollisionMode.World ? GameObject.Scene?.Physics : null, deltaTime, Transform, SimulationSpace);

            // rpgvfx: sub-emitter Collision trigger, driven by the collision sink.
            if (SubEmitters.Enabled && SubEmitters.HasTriggers(SubEmitterTrigger.Collision))
            {
                IReadOnlyList<uint> seeds = Collision.CollidedSeeds;
                for (int s = 0; s < seeds.Count; s++)
                {
                    for (int i = _particles.Count - 1; i >= 0; i--)
                    {
                        if (_particles[i].RandomSeed != seeds[s])
                            continue;
                        Particle hitParticle = _particles[i];
                        ToWorldSpace(hitParticle.Position, hitParticle.Velocity,
                            out Float3 hitPos, out Float3 hitVel);
                        SubEmitters.Trigger(SubEmitterTrigger.Collision, this, hitPos, hitVel,
                            hitParticle.Color, hitParticle.Size, hitParticle.Lifetime, _random);
                        break;
                    }
                }
            }
        }
    }

    private void Retire(in Particle particle)
    {
        // rpgvfx: death hooks — sub-emitter Death trigger + trail retirement.
        if (SubEmitters.Enabled && SubEmitters.HasTriggers(SubEmitterTrigger.Death))
        {
            ToWorldSpace(particle.Position, particle.Velocity,
                out Float3 deathPos, out Float3 deathVel);
            SubEmitters.Trigger(SubEmitterTrigger.Death, this, deathPos, deathVel,
                particle.Color, particle.Size, 0f, _random);
        }
        if (Trails.Enabled)
            Trails.OnParticleDied(particle.RandomSeed);
        SubEmitters.OnParticleDied(particle.RandomSeed);
    }

    private Float4x4 SimulationToWorld => ScalingMode == ParticleScalingMode.Local
        ? Float4x4.CreateTRS(Transform.Position, Transform.Rotation, Transform.LocalScale)
        : Transform.LocalToWorldMatrix;

    private void ToWorldSpace(Float3 position, Float3 velocity, out Float3 worldPosition, out Float3 worldVelocity)
    {
        if (SimulationSpace == SimulationSpace.Local)
        {
            var matrix = SimulationToWorld;
            var p = matrix * new Float4(position, 1.0f);
            var v = matrix * new Float4(velocity, 0.0f);
            worldPosition = new Float3(p.X, p.Y, p.Z);
            worldVelocity = new Float3(v.X, v.Y, v.Z);
        }
        else
        {
            worldPosition = position;
            worldVelocity = velocity;
        }
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        // Trails own an independent material slot and remain renderable without a
        // particle material, renderer, or living parent particles.
        if (Trails.Enabled)
            Trails.SubmitRenderables(camera, renderables, Material.Res, GameObject.LayerIndex);
        if (Light.Enabled)
            CollectParticleLights(lights);
        if (_quadMesh == null || _particles.Count <= 0 || RenderMode == ParticleRenderMode.None) return;
        bool sequence = SpriteSequence;
        var material = sequence && Material.IsExplicitNull
            ? _spriteParticleMaterial ??= new Material(Shader.LoadDefault(DefaultShader.Particle))
            : Material.Res;
        if (material == null) return;
        // A particle texture carries its shape/alpha, not just its surface color. White
        // fallback during async streaming turns an entire billboard into a visible square.
        if (!material.PrepareRenderAssets())
            return;

        // rpgvfx: mesh render mode swaps the quad for the authored mesh and flips the
        // material's PARTICLE_MESH keyword so the vertex stage skips billboarding. SetKeyword
        // early-outs when unchanged, so this is a dictionary read per frame in steady state.
        Mesh renderMesh = _quadMesh;
        bool meshMode = RenderMode == ParticleRenderMode.Mesh;
        if (meshMode && RenderMesh.Res == null) return; // Never replace a streaming mesh with a quad.
        if (meshMode) renderMesh = RenderMesh.Res!;
        bool orientedQuad = RenderMode == ParticleRenderMode.HorizontalBillboard
            || RenderMode == ParticleRenderMode.VerticalBillboard
            || (RenderMode == ParticleRenderMode.Billboard &&
                (RenderAlignment == ParticleRenderAlignment.Local || RenderAlignment == ParticleRenderAlignment.World));
        Material renderMaterial = meshMode || orientedQuad ? GetOrientedMaterial(material) : material;

        // Update instance data from particles
        UpdateInstanceDataForCamera(camera);

        // Setup per-object properties
        _properties.Clear();
        _properties.SetInt("_ObjectID", InstanceID);
        bool bindCustomTex = CustomData.Enabled && CustomData.UseCustomDataTexture && _customDataTexture != null;
        if (bindCustomTex)
        {
            _properties.SetTexture("_ParticleCustomDataTex", _customDataTexture!);
            _customDataUploadDelegate ??= EncodeCustomDataTextureUpload;
        }
        if (_propertyBlock != null && !_propertyBlock.IsEmpty)
            _properties.ApplyOverride(_propertyBlock);

        // Reuse the component-owned instanced proxy. Pass SortingFudge directly on the sort key
        // so RenderPipeline biases linear camera distance without wrapping past the camera plane.
        Float3 sortPosition = EmitterPosition;
        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder)
            .WithSortingFudge(SortingFudge);
        int remaining = _particles.Count;
        int offset = 0;
        int batchIndex = 0;
        int submitted = 0;
        while (remaining > 0)
        {
            int batchSize = Math.Min(remaining, MaxInstancesPerBatch);
            var properties = _properties;
            if (sequence)
            {
                // Preserve transparent order. Only contiguous runs of one page can share a draw.
                Texture2D? texture = _frameTextures[offset];
                int length = 1;
                while (length < batchSize && ReferenceEquals(_frameTextures[offset + length], texture)) length++;
                batchSize = length;
                if (texture == null)
                {
                    offset += length;
                    remaining -= length;
                    continue;
                }
                if (_frameProperties.Count == batchIndex) _frameProperties.Add(new());
                properties = _frameProperties[batchIndex];
                properties.Clear();
                properties.ApplyOverride(_properties);
                properties.SetTexture("_MainTex", texture);
            }
            submitted += batchSize;
            if (batchIndex == _particleRenderables.Count)
            {
                _particleRenderables.Add(new InstancedMeshRenderable(
                    renderMesh, renderMaterial, _instanceData, sortPosition, GameObject.LayerIndex,
                    properties, _bounds, instanceCount: batchSize, instanceDataOffset: offset,
                    shadowCastingMode: ShadowCastingMode.Off, receiveShadows: false)
                {
                    UseMeshSkinning = false,
                    UseMeshBlendShapes = false,
                });
            }

            InstancedMeshRenderable particleRenderable = _particleRenderables[batchIndex];
            particleRenderable.ResetInstances(
                renderMesh,
                renderMaterial,
                _instanceData,
                batchSize,
                sortPosition,
                GameObject.LayerIndex,
                properties,
                _bounds,
                subMeshIndex: -1,
                renderingLayerMask: 0xFFu,
                useMeshSkinning: false,
                useMeshBlendShapes: false,
                instanceDataOffset: offset,
                shadowCastingMode: ShadowCastingMode.Off,
                receiveShadows: false,
                sortKey: sortKey,
                maskInteraction: MaskInteraction);
            if (bindCustomTex)
                particleRenderable.SetPreDrawUpload(_customDataUploadDelegate);
            renderables.Add(particleRenderable);
            offset += batchSize;
            remaining -= batchSize;
            batchIndex++;
        }
        if (sequence)
        {
            Array.Clear(_frameTextures, 0, _particles.Count);
            RenderStats.RecordSpriteParticles(submitted, batchIndex);
        }
    }

    private Material GetOrientedMaterial(Material source)
    {
        ulong state = source.GetStateHash();
        string keywords = source.KeywordKey;
        if (_orientedMaterial == null || !ReferenceEquals(_orientedMaterialSource, source) ||
            !ReferenceEquals(_orientedMaterial.Shader, source.Shader) ||
            _orientedMaterialState != state || _orientedMaterialKeywords != keywords)
        {
            _orientedMaterial?.Dispose();
            _orientedMaterial = source.Clone();
            _orientedMaterial.SetKeyword("PARTICLE_MESH", true);
            _orientedMaterialSource = source;
            _orientedMaterialState = state;
            _orientedMaterialKeywords = keywords;
        }
        return _orientedMaterial;
    }

    /// <summary>
    /// Push one IRenderableLight per alive particle into <paramref name="lights"/>. Proxies
    /// are pooled per particle index so the dynamic BVH refits the same leaf when a particle
    /// moves instead of seeing a brand-new light each frame.
    /// </summary>
    private void CollectParticleLights(List<IRenderableLight> lights)
    {
        if (_lightProxies.Length < _particles.Count)
        {
            int newSize = Math.Max(_lightProxies.Length * 2, _particles.Count);
            var grown = new ParticleLightProxy[newSize];
            Array.Copy(_lightProxies, grown, _lightProxies.Length);
            for (int i = _lightProxies.Length; i < newSize; i++)
                grown[i] = new ParticleLightProxy(this, i);
            _lightProxies = grown;
        }

        int maxLights = Light.MaxLights > 0 ? Light.MaxLights : int.MaxValue;
        float ratio = Math.Clamp(Light.Ratio, 0f, 1f);
        if (ratio <= 0f) return;

        int emitted = 0;
        for (int i = 0; i < _particles.Count && emitted < maxLights; i++)
        {
            if (!_particles[i].IsAlive) continue;
            if (ratio < 1f)
            {
                uint h = _particles[i].RandomSeed * 2654435761u;
                float u = (h & 0x00FFFFFFu) * (1f / 16777215f);
                if (u > ratio) continue;
            }
            lights.Add(_lightProxies[i]);
            emitted++;
        }
    }

    /// <summary>Build the per-frame ForwardLightData for a particle at <paramref name="index"/>.
    /// Called by the proxy once per BVH-touched fragment, but the data itself is computed once
    /// per frame via the BVH's slot-cache (SlotMatches short-circuits identical updates).</summary>
    internal ForwardLightData GetParticleLightData(int index)
    {
        var p = _particles[index];

        // Position: bring local-space particles into world space so the BVH's world AABB is
        // valid. World-space particles are already there.
        Float3 worldPos = p.Position;
        if (SimulationSpace == SimulationSpace.Local)
        {
            var w = Transform.LocalToWorldMatrix * new Float4(worldPos, 1.0f);
            worldPos = new Float3(w.X, w.Y, w.Z);
        }

        Color rgb = Light.UseParticleColor ? (p.Color * Light.Color) : Light.Color;

        float intensity = Light.Intensity;
        if (Light.FadeWithLifetime)
            intensity *= 1.0f - p.NormalizedLifetime;

        float range = Light.Range;
        if (Light.ScaleRangeByParticleSize && p.StartSize > 0.0001f)
            range *= p.Size / p.StartSize;

        return new ForwardLightData
        {
            Type = LightType.Point,
            Position = worldPos,
            Direction = Float3.UnitY,
            Color = new Float3((float)rgb.R, (float)rgb.G, (float)rgb.B),
            Intensity = intensity,
            Range = range,
            ShadowEnabled = false,
            ShadowBias = 0f,
            ShadowNormalBias = 0f,
            ShadowStrength = 0f,
            ShadowQuality = 0f,
        };
    }

    /// <summary>Stable IRenderableLight wrapper around one particle slot. Identity is per-slot,
    /// not per-particle: when the slot recycles to a new particle the BVH sees an Update on the
    /// same proxy reference (cheap refit) rather than a remove + add (topology rebuild).</summary>
    private sealed class ParticleLightProxy : IRenderableLight
    {
        private readonly ParticleSystemComponent _system;
        private readonly int _index;

        public ParticleLightProxy(ParticleSystemComponent system, int index)
        {
            _system = system;
            _index = index;
        }

        // Mix in the slot index so collisions across systems / slots don't share an ID.
        public int GetLightID() => unchecked(_system.InstanceID * 397) ^ _index;
        public int GetLayer() => _system.GameObject.LayerIndex;
        public LightType GetLightType() => LightType.Point;
        public Float3 GetLightPosition() => _system.GetParticleLightData(_index).Position;
        public Float3 GetLightDirection() => Float3.UnitY;
        public bool DoCastShadows() => false;
        public ForwardLightData GetForwardLightData() => _system.GetParticleLightData(_index);
    }

    public override void OnDisable()
    {
        base.OnDisable();
        Stop();

        // Clean up resources
        _quadMesh?.Dispose();
        _quadMesh = null;
        _orientedMaterial?.Dispose();
        _orientedMaterial = null;
        _orientedMaterialSource = null;
        _spriteParticleMaterial?.Dispose();
        _spriteParticleMaterial = null;
        _frameProperties.Clear();
        _frameTextures = [];
        _particleRenderables.Clear();
        _customDataTexture?.Dispose();
        _customDataTexture = null;
        _customDataTextureHeight = 0;
        _customDataUploadRows = 0;
        _customDataTextureDirty = false;
        // rpgvfx: trail state + GPU mesh.
        Trails.Clear();
        Trails.DisposeMesh();
        SubEmitters.ClearCache();
    }

    public override void DrawGizmos()
    {
        var icon = Texture2D.LoadDefault(DefaultTexture.IconParticleSystem);
        if (icon != null) Debug.DrawIcon(icon, Transform.Position, 0.5f, Color.White);
    }

    #endregion

    #region Particle System Control

    /// <summary>Emit(count): spawns count particles immediately
    /// (bypassing rate/burst scheduling), respecting MaxParticles.</summary>
    public void Emit(int count)
    {
        UV.PrepareSequence();
        for (int i = 0; i < count && _particles.Count < MaxParticles; i++)
            EmitParticle();
    }

    /// <summary>Continue a paused cycle, or start a stopped system.</summary>
    public void Resume()
    {
        if (_isPlaying) return;
        if (!_paused) { Play(); return; }
        ResetMotion(false);
        _paused = false;
        _isPlaying = true;
    }

    /// <summary>Rebase after a teleport or equipment swap without destroying live particles.</summary>
    public void ResetMotion(bool clearDistance = true)
    {
        _lastSocket = Socket;
        _lastOffset = BoneOffset;
        _lastEmitterPosition = _emitterStepStart = EmitterPosition;
        _emitterWorldVelocity = InheritVelocity.EmitterVelocity = Float3.Zero;
        _previousLocal = SimulationSpace == SimulationSpace.Local ? SimulationToWorld : Float4x4.Identity;
        if (clearDistance) Emission.DistanceAccumulator = 0;
        _frozen = false;
    }

    public void Play()
    {
        _paused = false;
        _isPlaying = true;
        _emissionComplete = false;
        _time = 0;
        _delayRemaining = MathF.Max(0f, StartDelay);
        ResetMotion();
        _prevSimulationSpace = SimulationSpace;
        if (RandomSeed != 0)
            _random = new Random(unchecked((int)RandomSeed));
        Emission.Reset();
        Noise.Reset();

        if (Prewarm && Looping)
        {
            PrewarmSystem();
        }
    }

    public void Stop()
    {
        _paused = false;
        _isPlaying = false;
        _time = 0;
        _emissionComplete = false;
        Clear();
    }

    public void Pause()
    {
        _paused |= _isPlaying;
        _isPlaying = false;
    }

    public void Clear()
    {
        _particles.Clear();
        Collision.BeginStep();
        Noise.Reset();
        Trails.Clear();
        SubEmitters.ClearCache();
    }

    private void MigrateParticleSpace(SimulationSpace from, SimulationSpace to)
    {
        for (int i = 0; i < _particles.Count; i++)
        {
            var p = _particles[i];

            if (from == SimulationSpace.Local && to == SimulationSpace.World)
            {
                p.Position = (Float3)Transform.Position + (Transform.Rotation * p.Position);
                p.Velocity = Transform.Rotation * p.Velocity;
            }
            else if (from == SimulationSpace.World && to == SimulationSpace.Local)
            {
                var invRot = Quaternion.Inverse(Transform.Rotation);
                p.Position = invRot * (p.Position - (Float3)Transform.Position);
                p.Velocity = invRot * p.Velocity;
            }

            _particles[i] = p;
        }
    }

    public bool IsPlaying => _isPlaying;
    public int ParticleCount => _particles.Count;

    /// <summary>Read-only particle state in simulation space, valid until the next mutation.</summary>
    public ReadOnlySpan<Particle> Particles => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_particles);

    #endregion

    #region Particle Emission

    private void EmitParticle(Float3? emitterPosition = null)
    {
        // Get spawn position and direction from emission shape
        Float3 spawnPosition = Float3.Zero;
        Float3 spawnDirection = new Float3(0, 1, 0);

        if (Emission.Enabled)
        {
            Emission.GetShapePositionAndDirection(_random, out spawnPosition, out spawnDirection);
        }

        var particle = new Particle
        {
            Position = spawnPosition,
            Velocity = spawnDirection * 1.0f, // Default velocity, will be modified by modules
            Rotation = 0,
            RotationalSpeed = 0,
            StartSize = 1,
            Size = 1,
            StartColor = Color.White,
            Color = Color.White,
            StartLifetime = 1,
            Lifetime = 1,
            RandomSeed = (uint)_random.Next(),
            UVFrame = 0,
            TotalTime = 0
        };

        // Initialize through modules
        Initial.OnParticleSpawn(ref particle, _random);
        // The inherited motion of a rotating socket is already a world vector.
        var socket = Socket;
        if (socket != null)
        {
            particle.SpawnRotation = socket.Rotation;
            particle.Velocity = particle.SpawnRotation * particle.Velocity;
        }
        InheritVelocity.OnParticleSpawn(ref particle, _random);
        RotationOverLifetime.OnParticleSpawn(ref particle, _random);
        UV.OnParticleSpawn(ref particle, _random);
        CustomData.OnParticleSpawn(ref particle, _random);

        if (socket != null)
        {
            Float3 worldPosition = socket.TransformPoint(particle.Position + new Float3(BoneOffset.X, BoneOffset.Y, 0));
            if (emitterPosition.HasValue) worldPosition += emitterPosition.Value - EmitterPosition;
            if (SimulationSpace == SimulationSpace.Local)
            {
                var inverse = ScalingMode == ParticleScalingMode.Local ? SimulationToWorld.Invert() : Transform.WorldToLocalMatrix;
                particle.Position = Float4x4.TransformPoint(worldPosition, inverse);
                particle.Velocity = (inverse * new Float4(particle.Velocity, 0)).XYZ;
            }
            else particle.Position = worldPosition;
            emitterPosition = null;
        }
        else if (SimulationSpace == SimulationSpace.World)
        {
            // Apply the GameObject's rotation to position offset and velocity direction
            var rotation = Transform.Rotation;
            particle.Position = TransformParticlePositionToWorld(particle.Position);
            particle.Velocity = rotation * particle.Velocity;
            particle.SpawnRotation = rotation;
        }
        if (emitterPosition.HasValue)
        {
            Float3 displacement = emitterPosition.Value - (Float3)Transform.Position;
            if (SimulationSpace == SimulationSpace.Local)
            {
                Float4 local = Transform.WorldToLocalMatrix * new Float4(displacement, 0f);
                displacement = new Float3(local.X, local.Y, local.Z);
            }
            particle.Position += displacement;
        }

        // rpgvfx: birth hooks — sub-emitter Birth trigger.
        if (SubEmitters.Enabled && SubEmitters.HasTriggers(SubEmitterTrigger.Birth))
        {
            ToWorldSpace(particle.Position, particle.Velocity,
                out Float3 birthPos, out Float3 birthVel);
            SubEmitters.Trigger(SubEmitterTrigger.Birth, this, birthPos, birthVel,
                particle.Color, particle.Size, particle.Lifetime, _random, particle.RandomSeed);
        }

        _particles.Add(particle);
    }

    /// <summary>
    /// rpgvfx: spawns one particle for a sub-emitter event at an explicit world position.
    /// The target's Initial module provides its own lifetime/speed/size/color baseline; the
    /// caller's inheritance flags override velocity direction, size, color and lifetime.
    /// </summary>
    internal void SpawnSubParticle(Float3 worldPosition, Float3 velocity, float sizeScale,
        Float4 color, bool overrideColor, float lifetimeOverride, Random random)
    {
        if (_particles.Count >= MaxParticles)
            return;

        var particle = new Particle
        {
            Position = Float3.Zero,
            Velocity = velocity,
            Rotation = 0,
            RotationalSpeed = 0,
            StartSize = 1,
            Size = 1,
            StartColor = Color.White,
            Color = Color.White,
            StartLifetime = 1,
            Lifetime = 1,
            RandomSeed = (uint)random.Next(),
            UVFrame = 0,
            TotalTime = 0
        };

        UV.PrepareSequence();
        Initial.OnParticleSpawn(ref particle, random);
        RotationOverLifetime.OnParticleSpawn(ref particle, random);
        UV.OnParticleSpawn(ref particle, random);
        CustomData.OnParticleSpawn(ref particle, random);

        particle.Velocity = velocity;
        if (lifetimeOverride > 0f)
        {
            particle.StartLifetime = lifetimeOverride;
            particle.Lifetime = lifetimeOverride;
        }
        if (sizeScale != 1f)
        {
            particle.StartSize *= sizeScale;
            particle.Size *= sizeScale;
            particle.StartSize3D *= sizeScale;
            particle.Size3D *= sizeScale;
        }
        if (overrideColor)
        {
            particle.StartColor = color;
            particle.Color = color;
        }

        if (SimulationSpace == SimulationSpace.Local)
        {
            var local = Transform.WorldToLocalMatrix * new Float4(worldPosition, 1.0f);
            particle.Position = new Float3(local.X, local.Y, local.Z);
            var localVel = Transform.WorldToLocalMatrix * new Float4(velocity, 0.0f);
            particle.Velocity = new Float3(localVel.X, localVel.Y, localVel.Z);
        }
        else
        {
            particle.Position = worldPosition;
            particle.SpawnRotation = Transform.Rotation;
        }

        if (!_isPlaying)
        {
            _isPlaying = true;
            _emissionComplete = true;
            _delayRemaining = 0f;
        }
        _particles.Add(particle);
    }

    private Float3 RandomDirection()
    {
        // Random direction on unit sphere
        float theta = (float)(_random.NextDouble() * Maths.PI * 2);
        float phi = (float)(Maths.Acos(2.0 * _random.NextDouble() - 1.0));

        return new Float3(
            (float)(Maths.Sin(phi) * Maths.Cos(theta)),
            (float)(Maths.Sin(phi) * Maths.Sin(theta)),
            (float)Maths.Cos(phi)
        );
    }

    #endregion

    #region Prewarm

    private void PrewarmSystem()
    {
        if (!Looping || Duration <= 0)
            return;

        // Prewarm uses exactly the live module order, trails and death hooks.
        float delay = _delayRemaining;
        _delayRemaining = 0f;
        float remaining = Duration;
        while (remaining > 0f)
        {
            float step = MathF.Min(0.02f, remaining);
            Simulate(step);
            remaining -= step;
        }
        _delayRemaining = delay;
    }

    #endregion


    #region GPU Instancing

    private void CreateQuadMesh()
    {
        // Create a simple quad mesh for particle rendering
        // Vertices are in local space, centered at origin
        Float3[] vertices = new Float3[]
        {
            new Float3(-0.5f, -0.5f, 0),
            new Float3( 0.5f, -0.5f, 0),
            new Float3( 0.5f,  0.5f, 0),
            new Float3(-0.5f,  0.5f, 0),
        };

        Float2[] uvs = new Float2[]
        {
            new Float2(0, 0),
            new Float2(1, 0),
            new Float2(1, 1),
            new Float2(0, 1),
        };

        uint[] indices = new uint[] { 0, 1, 2, 0, 2, 3 };

        _quadMesh = new Mesh();
        _quadMesh.Vertices = vertices;
        _quadMesh.UV = uvs;
        _quadMesh.Indices = indices;
        _quadMesh.RecalculateBounds();
        _quadMesh.Upload();
    }

    private void UpdateInstanceData() => UpdateInstanceDataForCamera(null);

    private void UpdateInstanceDataForCamera(Camera? camera)
    {
        // Resize arrays if needed
        if (_transforms.Length < _particles.Count)
        {
            int capacity = Math.Max(_particles.Count, Math.Max(16, _transforms.Length * 2));
            _transforms = new Float4x4[capacity];
            _colors = new Float4[capacity];
            _customData = new Float4[capacity];
            _instanceData = new InstanceData[capacity];
        }

        bool sequence = SpriteSequence;
        if (sequence && _frameTextures.Length < _particles.Count)
            _frameTextures = new Texture2D?[_transforms.Length];

        // Initialize bounds tracking
        Float3 min = new Float3(float.MaxValue);
        Float3 max = new Float3(float.MinValue);

        Float4x4 emitterMatrix = Transform.LocalToWorldMatrix;
        Float3 emitterScale = GetEffectiveSizeScale();
        bool meshMode = RenderMode == ParticleRenderMode.Mesh;
        bool horizBillboard = RenderMode == ParticleRenderMode.HorizontalBillboard;
        bool vertBillboard = RenderMode == ParticleRenderMode.VerticalBillboard;
        bool orientedQuad = horizBillboard || vertBillboard || (RenderMode == ParticleRenderMode.Billboard &&
            (RenderAlignment == ParticleRenderAlignment.Local || RenderAlignment == ParticleRenderAlignment.World));
        Float3 camWorldPos = camera != null && camera.GameObject != null ? camera.Transform.Position : Float3.Zero;
        Float3 camRight = camera != null && camera.GameObject != null ? camera.Transform.Right : Float3.UnitX;
        Float3 camUp = camera != null && camera.GameObject != null ? camera.Transform.Up : Float3.UnitY;
        bool hasPivot = Pivot.X != 0f || Pivot.Y != 0f || Pivot.Z != 0f;
        bool hasFlip = Flip.X > 0f || Flip.Y > 0f || Flip.Z > 0f;
        bool useCustomTex = CustomData.Enabled && CustomData.UseCustomDataTexture;
        if (useCustomTex)
            EnsureCustomDataTextureCapacity(_particles.Count);

        // A burst often shares one frame. Cache only for the duration of this
        // collection so an atlas rebind or streaming completion is visible next frame.
        int lastFrame = -1;
        Float4 lastTile = new(0, 0, 1, 1);
        Texture2D? lastTexture = null;
        // Fill separate arrays from particles
        for (int i = 0; i < _particles.Count; i++)
        {
            var particle = _particles[i];

            // Create transform matrix for this particle
            Float3 position = particle.Position;
            float rotation = particle.Rotation;
            Float3 particleSize = particle.Size3D;
            // Also supports particles supplied by older callers that only set scalar size.
            if (particle.StartSize3D == Float3.Zero)
                particleSize = new Float3(particle.Size);
            if (hasFlip)
            {
                if (Flip.X > 0f && DeterministicUnit(particle.RandomSeed, 11u) < Flip.X) particleSize.X = -particleSize.X;
                if (Flip.Y > 0f && DeterministicUnit(particle.RandomSeed, 12u) < Flip.Y) particleSize.Y = -particleSize.Y;
                if (Flip.Z > 0f && DeterministicUnit(particle.RandomSeed, 13u) < Flip.Z) particleSize.Z = -particleSize.Z;
            }
            Float3 scaledSize = particleSize * emitterScale;

            // Transform to world space if in local simulation space
            if (SimulationSpace == SimulationSpace.Local)
            {
                position = TransformParticlePositionToWorld(position);
            }

            // Update bounds - expand by particle size (radius = size * 0.5)
            float radius = Float3.Length(scaledSize) * 0.5f;
            if (meshMode && RenderMesh.Res != null)
                radius *= MathF.Max(1f, Float3.Length(RenderMesh.Res.bounds.Size));
            if (hasPivot)
                radius += Float3.Length(new Float3(Pivot.X * scaledSize.X, Pivot.Y * scaledSize.Y, Pivot.Z * scaledSize.Z));
            Float3 particleMin = new Float3(position.X - radius, position.Y - radius, position.Z - radius);
            Float3 particleMax = new Float3(position.X + radius, position.Y + radius, position.Z + radius);
            Float3 stretchVelocity = Float3.Zero;
            float stretchLength = 0f;
            if (RenderMode == ParticleRenderMode.StretchedBillboard)
            {
                ToWorldSpace(particle.Position, particle.Velocity, out _, out stretchVelocity);
                float speed = Float3.Length(stretchVelocity);
                // Unity StretchedBillboard uses size.X for width and size.Y * lengthScale for velocity length.
                float signedStretch = MathF.Abs(scaledSize.Y) * LengthScale + speed * VelocityScale;
                if (signedStretch < 0f)
                {
                    // Unity Shuriken negative lengthScale stretches forward along +velocity instead of trailing behind.
                    stretchVelocity = -stretchVelocity;
                    stretchLength = -signedStretch;
                }
                else
                {
                    stretchLength = signedStretch;
                }
                if (hasPivot && speed > 0.0001f && stretchLength > 0f)
                {
                    // Unity StretchedBillboard pivot.x shifts along the velocity stretch axis.
                    position += stretchVelocity * (Pivot.X * stretchLength / speed);
                }
                if (speed > 0.0001f && stretchLength > 0f)
                {
                    Float3 tail = position - stretchVelocity * (stretchLength / speed);
                    particleMin = new Float3(Maths.Min(particleMin.X, tail.X - radius),
                        Maths.Min(particleMin.Y, tail.Y - radius), Maths.Min(particleMin.Z, tail.Z - radius));
                    particleMax = new Float3(Maths.Max(particleMax.X, tail.X + radius),
                        Maths.Max(particleMax.Y, tail.Y + radius), Maths.Max(particleMax.Z, tail.Z + radius));
                }
            }
            min = new Float3(
                Maths.Min(min.X, particleMin.X),
                Maths.Min(min.Y, particleMin.Y),
                Maths.Min(min.Z, particleMin.Z)
            );
            max = new Float3(
                Maths.Max(max.X, particleMax.X),
                Maths.Max(max.Y, particleMax.Y),
                Maths.Max(max.Z, particleMax.Z)
            );

            // Particle angular values are stored in radians (the particle rotation contract);
            // the engine's general-purpose FromEuler API accepts degrees.
            Quaternion rotation3D = Quaternion.FromEuler(particle.Rotation3D.X * Maths.Rad2Deg,
                particle.Rotation3D.Y * Maths.Rad2Deg, rotation * Maths.Rad2Deg);
            if (horizBillboard)
            {
                // Flat in XZ plane (ground shockwaves, magic circles, AoE rings).
                Quaternion flatRot = Quaternion.FromEuler(-90f, 0f, 0f) * Quaternion.FromEuler(0f, 0f, rotation * Maths.Rad2Deg);
                Float3 flatPos = hasPivot ? position + (flatRot * (Pivot * scaledSize)) : position;
                _transforms[i] = Float4x4.CreateTRS(flatPos, flatRot, scaledSize);
            }
            else if (vertBillboard)
            {
                // Upright around world +Y facing the camera horizontally (flames, energy pillars).
                Float3 toCam = camWorldPos - position;
                float yawDeg = (toCam.X * toCam.X + toCam.Z * toCam.Z) > 1e-6f
                    ? MathF.Atan2(toCam.X, toCam.Z) * Maths.Rad2Deg
                    : 0f;
                Quaternion vertRot = Quaternion.FromEuler(0f, yawDeg, 0f) * Quaternion.FromEuler(0f, 0f, rotation * Maths.Rad2Deg);
                Float3 vertPos = hasPivot ? position + (vertRot * (Pivot * scaledSize)) : position;
                _transforms[i] = Float4x4.CreateTRS(vertPos, vertRot, scaledSize);
            }
            else if (meshMode || orientedQuad)
            {
                bool localOrientation = meshMode || RenderAlignment == ParticleRenderAlignment.Local;
                Quaternion worldOrientation = meshMode ? particle.SpawnRotation
                    : localOrientation ? Transform.Rotation : Quaternion.Identity;
                if (SimulationSpace == SimulationSpace.Local && localOrientation)
                {
                    if (ScalingMode == ParticleScalingMode.Hierarchy)
                    {
                        Float3 localPos = hasPivot ? particle.Position + (rotation3D * (Pivot * particleSize)) : particle.Position;
                        _transforms[i] = emitterMatrix * Float4x4.CreateTRS(localPos, rotation3D, particleSize);
                    }
                    else
                    {
                        Quaternion finalRot = Transform.Rotation * rotation3D;
                        Float3 worldPos = hasPivot ? position + (finalRot * (Pivot * scaledSize)) : position;
                        _transforms[i] = Float4x4.CreateTRS(worldPos, finalRot, scaledSize);
                    }
                }
                else
                {
                    Quaternion finalRot = worldOrientation * rotation3D;
                    Float3 worldPos = hasPivot ? position + (finalRot * (Pivot * scaledSize)) : position;
                    _transforms[i] = Float4x4.CreateTRS(worldPos, finalRot, scaledSize);
                }
            }
            else
            {
                Float3 bbPos = position;
                if (hasPivot && RenderMode == ParticleRenderMode.Billboard)
                {
                    float cosR = MathF.Cos(rotation);
                    float sinR = MathF.Sin(rotation);
                    float px = Pivot.X * scaledSize.X;
                    float py = Pivot.Y * scaledSize.Y;
                    float rx = px * cosR - py * sinR;
                    float ry = px * sinR + py * cosR;
                    bbPos += camRight * rx + camUp * ry;
                }
                _transforms[i] = Float4x4.CreateTRS(bbPos,
                    Quaternion.FromEuler(0f, 0f, rotation * Maths.Rad2Deg), scaledSize);
                // InstanceData's legacy ModelRow names carry COLUMNS. Writing a row
                // here overwrites position.Z and corrupts the right/up basis vectors.
                if (RenderMode == ParticleRenderMode.StretchedBillboard)
                {
                    // The baked quad extends from UV.x=0 at the particle towards
                    // UV.x=1 at its tail. Carry the authored total length with the mode
                    // marker, without borrowing Custom1 or flipbook channels.
                    _transforms[i].c2 = new Float4(stretchVelocity, 1f + stretchLength);
                }
                else
                    _transforms[i].c2 = new Float4(particle.RandomSeed * (1f / int.MaxValue), 0f, 0f, 0f);
            }

            // CustomData packing: either full 8-float RGBA32F texture (row index in c0.W) or
            // legacy inline column-W packing for backward-compatible shaders.
            if (CustomData.Enabled)
            {
                if (useCustomTex)
                {
                    int rowBase = i * 2;
                    _customDataPixels[rowBase] = particle.Custom1;
                    _customDataPixels[rowBase + 1] = particle.Custom2;
                    _transforms[i].c0.W = i;
                }
                else
                {
                    if (CustomData.Custom1ToUV0ZW)
                    {
                        _transforms[i].c0.W = particle.Custom1.X;
                        _transforms[i].c1.W = particle.Custom1.Y;
                    }
                    if (CustomData.Custom2XToColumn2W && (meshMode || orientedQuad))
                    {
                        _transforms[i].c2.W = particle.Custom2.X;
                    }
                    else if (CustomData.Custom2XToBillboardColumn2Z && RenderMode == ParticleRenderMode.Billboard && !orientedQuad)
                    {
                        _transforms[i].c2.Z = particle.Custom2.X;
                    }
                }
            }

            // Get UV tile info if UV module is enabled
            Float4 uvTileInfo;
            if (sequence)
            {
                if (lastFrame != (int)particle.UVFrame)
                {
                    lastFrame = (int)particle.UVFrame;
                    lastTexture = UV.ResolveSprite(particle, out lastTile);
                }
                _frameTextures[i] = lastTexture;
                uvTileInfo = lastTile;
            }
            else uvTileInfo = UV.Enabled ? UV.GetUVTileInfo(particle) : new Float4(0, 0, 1, 1);
            // c3.xyz carries translation; particle shaders do not use c3.w for
            // positions, so retain the independent flipbook Y/X scale ratio here.
            _transforms[i].c3.W = uvTileInfo.W / uvTileInfo.Z;

            // Store color and custom data
            _colors[i] = particle.Color;

            // CustomData: X=normalized lifetime, Y=UV offsetX, Z=UV offsetY, W=UV scale
            _customData[i] = new Float4(particle.NormalizedLifetime, uvTileInfo.X, uvTileInfo.Y, uvTileInfo.Z);
            _instanceData[i] = new InstanceData(_transforms[i], _colors[i], _customData[i]);
        }

        if (useCustomTex)
        {
            _customDataUploadRows = _particles.Count;
            _customDataTextureDirty = _particles.Count > 0;
        }

        // Store computed bounds
        _bounds = _particles.Count > 0 ? new AABB(min, max) : new AABB(Float3.Zero, Float3.Zero);
    }

    private void EnsureCustomDataTextureCapacity(int particleCount)
    {
        int required = Math.Max(1, particleCount);
        if (_customDataPixels.Length < required * 2)
        {
            int newHeight = Math.Max(required, Math.Max(16, _customDataTextureHeight * 2));
            _customDataPixels = new Float4[newHeight * 2];
            if (Graphics.Device != null)
            {
                if (_customDataTexture != null)
                    Graphics.DeferDispose(_customDataTexture);
                _customDataTexture = new Texture2D(2u, (uint)newHeight, false, TextureImageFormat.Float4);
                _customDataTexture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
                Graphics.SetWrapS(_customDataTexture.Handle, TextureWrap.ClampToEdge);
                Graphics.SetWrapT(_customDataTexture.Handle, TextureWrap.ClampToEdge);
            }
            _customDataTextureHeight = newHeight;
        }
        else if (_customDataTexture == null && Graphics.Device != null && _customDataTextureHeight > 0)
        {
            _customDataTexture = new Texture2D(2u, (uint)_customDataTextureHeight, false, TextureImageFormat.Float4);
            _customDataTexture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            Graphics.SetWrapS(_customDataTexture.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(_customDataTexture.Handle, TextureWrap.ClampToEdge);
        }
    }

    private void EncodeCustomDataTextureUpload(CommandBuffer cmd)
    {
        if (!_customDataTextureDirty || _customDataTexture == null || _customDataUploadRows <= 0)
            return;
        int rows = Math.Min(_customDataUploadRows, _customDataTextureHeight);
        cmd.UpdateTexture<Float4>(_customDataTexture, 0, 0, 2u, (uint)rows, _customDataPixels.AsSpan(0, rows * 2));
        _customDataTextureDirty = false;
    }

    private static float DeterministicUnit(uint seed, uint channel)
    {
        uint hash = seed ^ (channel + 1u) * 0x9e3779b9u;
        hash ^= hash >> 16;
        hash *= 0x7feb352du;
        hash ^= hash >> 15;
        return (hash & 0x00ffffffu) * (1f / 16777216f);
    }

    internal ReadOnlySpan<Float4> GetCustomDataTexturePixelsForTesting()
        => _customDataPixels.AsSpan(0, Math.Min(_customDataUploadRows * 2, _customDataPixels.Length));

    private Float3 GetEffectiveSizeScale() => ScalingMode switch
    {
        ParticleScalingMode.Local => Transform.LocalScale,
        ParticleScalingMode.Shape => Float3.One,
        _ => Transform.LossyScale,
    };

    private Float3 TransformParticlePositionToWorld(Float3 localPos)
    {
        if (ScalingMode == ParticleScalingMode.Local)
        {
            Float3 localScaled = localPos * Transform.LocalScale;
            return (Float3)Transform.Position + (Transform.Rotation * localScaled);
        }

        Float4 worldPos = Transform.LocalToWorldMatrix * new Float4(localPos, 1f);
        return new Float3(worldPos.X, worldPos.Y, worldPos.Z);
    }

    #endregion
}

public enum SimulationSpace
{
    Local,
    World
}

/// <summary>Matches Unity's ParticleSystemScalingMode: controls whether parent/local transform
/// scale affects emission shape positions and/or particle sizes.</summary>
public enum ParticleScalingMode
{
    Hierarchy = 0,
    Local = 1,
    Shape = 2,
}

/// <summary>Billboard render mode. Stretch aligns the quad with the velocity.
/// rpgvfx: Mesh renders the authored RenderMesh through the instance transform.</summary>
public enum ParticleRenderMode
{
    Billboard = 0,
    StretchedBillboard = 1,
    Mesh = 2,
    /// <summary>The system simulates but renders
    /// nothing (used by imported helper/logic emitters; 84 systems in the pack).</summary>
    None = 3,
    /// <summary>Flat quad aligned with the world XZ ground plane (shockwaves, AoE rings).</summary>
    HorizontalBillboard = 4,
    /// <summary>Upright quad rotating around world +Y to face the camera (flames, pillars).</summary>
    VerticalBillboard = 5,
}

public enum ParticleRenderAlignment
{
    View = 0,
    World = 1,
    Local = 2,
    Facing = 3,
    Velocity = 4,
}
