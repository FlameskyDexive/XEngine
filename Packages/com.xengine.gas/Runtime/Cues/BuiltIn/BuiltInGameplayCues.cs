// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>Instant cue that plays an <see cref="AnimationClip"/> via XEngine's <see cref="Animator"/>.</summary>
[CreateAssetMenu("GAS/Cues/Play Animation")]
public sealed class CuePlayAnimationAsset : GameplayCueInstantAsset
{
    public AssetRef<AnimationClip> Clip;
    [Min(0f)]
    public float FadeDuration = 0.08f;
    [Min(0.05f)]
    public float Speed = 1f;

    public override GameplayCueInstantSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        => new Spec(this, owner, in parameters);

    private sealed class Spec : GameplayCueInstantSpec
    {
        private readonly CuePlayAnimationAsset _asset;
        public Spec(CuePlayAnimationAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
            : base(cue, owner, in parameters) => _asset = cue;

        public override void Trigger()
        {
            GameObject? go = Owner.OwnerGameObject;
            AnimationClip? clip = _asset.Clip.Res;
            if (go is null || go.IsDisposed || clip is null || clip.IsDisposed)
                return;

            Animator? animator = go.GetComponent<Animator>() ?? go.GetComponentInChildren<Animator>();
            if (animator is null || animator.IsDisposed)
                return;

            var state = animator.CrossFade(clip, _asset.FadeDuration);
            if (state != null)
                state.Speed = _asset.Speed;
        }
    }
}

/// <summary>Durational cue that modifies <see cref="Animator.Speed"/> (HitStop / Slow / Haste) and restores it on remove.</summary>
[CreateAssetMenu("GAS/Cues/Animation Speed Modifier")]
public sealed class CueAnimationSpeedAsset : GameplayCueDurationalAsset
{
    [Range(0f, 4f)]
    public float SpeedMultiplier = 0.25f;

    public override GameplayCueDurationalSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        => new Spec(this, owner, in parameters);

    private sealed class Spec : GameplayCueDurationalSpec
    {
        private readonly CueAnimationSpeedAsset _asset;
        private Animator? _animator;
        private float _savedSpeed = 1f;
        private bool _applied;

        public Spec(CueAnimationSpeedAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
            : base(cue, owner, in parameters) => _asset = cue;

        public override void OnAdd()
        {
            GameObject? go = Owner.OwnerGameObject;
            if (go is null || go.IsDisposed) return;
            _animator = go.GetComponent<Animator>() ?? go.GetComponentInChildren<Animator>();
            Apply();
        }

        public override void OnEffectActivated() => Apply();
        public override void OnEffectDeactivated() => Restore();
        public override void OnRemove() => Restore();

        private void Apply()
        {
            if (_applied || _animator is null || _animator.IsDisposed) return;
            _savedSpeed = _animator.Speed;
            _animator.Speed = _savedSpeed * _asset.SpeedMultiplier;
            _applied = true;
        }

        private void Restore()
        {
            if (!_applied || _animator is null || _animator.IsDisposed) return;
            _animator.Speed = _savedSpeed;
            _applied = false;
        }
    }
}

/// <summary>Instant cue that plays a one-shot <see cref="AudioClip"/> through XEngine's <see cref="AudioSource"/>.</summary>
[CreateAssetMenu("GAS/Cues/Play Audio")]
public sealed class CuePlayAudioAsset : GameplayCueInstantAsset
{
    public AssetRef<AudioClip> Clip;
    [Range(0f, 2f)]
    public float VolumeScale = 1f;
    [Range(0.25f, 2f)]
    public float BasePitch = 1f;
    [Range(0f, 0.5f)]
    public float PitchJitter;

    public override GameplayCueInstantSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        => new Spec(this, owner, in parameters);

    private sealed class Spec : GameplayCueInstantSpec
    {
        private readonly CuePlayAudioAsset _asset;
        public Spec(CuePlayAudioAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
            : base(cue, owner, in parameters) => _asset = cue;

        public override void Trigger()
        {
            GameObject? go = Owner.OwnerGameObject;
            AudioClip? clip = _asset.Clip.Res;
            if (go is null || go.IsDisposed || clip is null || clip.IsDisposed)
                return;

            AudioSource? audio = go.GetComponent<AudioSource>() ?? go.GetComponentInChildren<AudioSource>();
            if (audio is null || audio.IsDisposed)
                return;

            float pitch = _asset.BasePitch;
            if (_asset.PitchJitter > 0f)
                pitch += ((float)Random.Shared.NextDouble() * 2f - 1f) * _asset.PitchJitter;
            audio.PlayOneShot(clip, _asset.VolumeScale, MathF.Max(0.1f, pitch));
        }
    }
}

/// <summary>Durational cue that instantiates a VFX/visual <see cref="Prefab"/> on add and destroys it on remove.</summary>
[CreateAssetMenu("GAS/Cues/Spawn Prefab")]
public sealed class CueSpawnPrefabAsset : GameplayCueDurationalAsset
{
    public AssetRef<PrefabAsset> Prefab;
    public Float3 LocalOffset;
    public bool AttachToOwner = true;

    public override GameplayCueDurationalSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        => new Spec(this, owner, in parameters);

    private sealed class Spec : GameplayCueDurationalSpec
    {
        private readonly CueSpawnPrefabAsset _asset;
        private GameObject? _spawned;

        public Spec(CueSpawnPrefabAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
            : base(cue, owner, in parameters) => _asset = cue;

        public override void OnAdd()
        {
            PrefabAsset? prefab = _asset.Prefab.Res;
            GameObject? ownerGo = Owner.OwnerGameObject;
            if (prefab is null || prefab.IsDisposed || ownerGo is null || ownerGo.IsDisposed || ownerGo.Scene is not { IsDisposed: false } scene)
                return;

            _spawned = prefab.Instantiate();
            if (_spawned is null || _spawned.IsDisposed)
                return;

            scene.Add(_spawned);
            if (_asset.AttachToOwner)
            {
                _spawned.SetParent(ownerGo, worldPositionStays: false);
                _spawned.Transform.LocalPosition = _asset.LocalOffset;
            }
            else
            {
                Float3 basePos = Parameters.HasLocation ? Parameters.Location : ownerGo.Transform.Position;
                _spawned.Transform.Position = basePos + _asset.LocalOffset;
            }
        }

        public override void OnEffectActivated()
        {
            if (_spawned is { IsDisposed: false })
                _spawned.Enabled = true;
        }

        public override void OnEffectDeactivated()
        {
            if (_spawned is { IsDisposed: false })
                _spawned.Enabled = false;
        }

        public override void OnRemove()
        {
            if (_spawned is { IsDisposed: false })
            {
                _spawned.Scene?.Remove(_spawned);
                _spawned.Dispose();
                _spawned = null;
            }
        }
    }
}

/// <summary>Procedural durational scale pulse cue (useful for hit-squish, buff aura breathing, and prototyping without custom art).</summary>
[CreateAssetMenu("GAS/Cues/Visual Scale Pulse")]
public sealed class CueVisualPulseAsset : GameplayCueDurationalAsset
{
    public Float3 ScaleMultiplier = new(1.15f, 1.15f, 1.15f);
    [Range(0f, 20f)]
    public float PulseFrequencyHz = 4f;

    public override GameplayCueDurationalSpec CreateSpec(IAbilitySystemComponent owner, in GameplayCueParameters parameters)
        => new Spec(this, owner, in parameters);

    private sealed class Spec : GameplayCueDurationalSpec
    {
        private readonly CueVisualPulseAsset _asset;
        private Float3 _baseScale = Float3.One;
        private float _elapsed;
        private bool _captured;

        public Spec(CueVisualPulseAsset cue, IAbilitySystemComponent owner, in GameplayCueParameters parameters)
            : base(cue, owner, in parameters) => _asset = cue;

        public override void OnAdd()
        {
            GameObject? go = Owner.OwnerGameObject;
            if (go is null || go.IsDisposed) return;
            _baseScale = go.Transform.LocalScale;
            _captured = true;
            _elapsed = 0f;
            ApplyScale(1f);
        }

        public override void OnTick(float deltaTime)
        {
            if (!_captured) return;
            _elapsed += deltaTime;
            float wave = _asset.PulseFrequencyHz > 0f
                ? 0.5f + 0.5f * MathF.Sin(_elapsed * _asset.PulseFrequencyHz * MathF.PI * 2f)
                : 1f;
            ApplyScale(wave);
        }

        public override void OnRemove()
        {
            if (!_captured) return;
            GameObject? go = Owner.OwnerGameObject;
            if (go is { IsDisposed: false })
                go.Transform.LocalScale = _baseScale;
            _captured = false;
        }

        private void ApplyScale(float t)
        {
            GameObject? go = Owner.OwnerGameObject;
            if (go is null || go.IsDisposed) return;
            Float3 target = new(
                _baseScale.X * _asset.ScaleMultiplier.X,
                _baseScale.Y * _asset.ScaleMultiplier.Y,
                _baseScale.Z * _asset.ScaleMultiplier.Z);
            go.Transform.LocalScale = _baseScale + ((target - _baseScale) * t);
        }
    }
}
