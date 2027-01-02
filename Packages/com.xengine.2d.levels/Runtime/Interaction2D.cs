// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.GAS;
using XEngine.InputSystem;

namespace XEngine.Runtime;

public enum InteractionKind2D { Door, Chest, Lever, Plate, Portal, Checkpoint, Trigger, Hazard, Breakable, NPC, Pickup, Exit }

[AddComponentMenu("2D/Levels/Interaction")]
public sealed class Interaction2D : MonoBehaviour
{
    public string Id = "", Prompt = "", Destination = "", Entry = "", Key = "", RequiresFlag = "", SetFlag = "";
    public InteractionKind2D Kind;
    public float Radius = 1, Cooldown = .4f, Hold, Damage = 10, Magnet, PullSpeed = 4;
    public int Priority, Price, MinimumRank = 1;
    public bool ConsumeKey, Automatic, Once, RequireClear;
    public GameObject? Barrier, UsedVisual, AvailableVisual;
    public AssetRef<GameplayEffectAsset> Effect;
    public GameplayTag RequiresTag;
    public LayerMask Occluders;
    public Reward Reward = new();
    public event Action<Interaction2D>? Activated;
    public bool Used { get; private set; }
    public bool InRange { get; private set; }
    private bool _busy, _pendingBreak;
    private string _key = "";
    private float _cooldown;
    private LevelFlow2D? _flow;
    private CombatLife2D? _life;
    private bool Permanent => Once || Kind is InteractionKind2D.Chest or InteractionKind2D.Door or InteractionKind2D.Breakable or InteractionKind2D.Pickup;

    internal void Bind(LevelFlow2D flow, string room)
    {
        _flow = flow;
        _key = "object/" + room + "/" + Id;
        _cooldown = 0;
        InRange = _pendingBreak = false;
        if (Kind == InteractionKind2D.Breakable && GetComponent<CombatLife2D>() is { } life)
        {
            _life = life;
            if (life.Dead && !flow.Data.Flags.Contains(_key)) life.Revive();
            life.Died += OnBroken;
        }
        Display(flow.Data.Flags.Contains(_key));
    }

    private void OnBroken(CombatLife2D actor) => _pendingBreak = true;

    internal void Unbind()
    {
        if (_life is not null) _life.Died -= OnBroken;
        _life = null;
        _flow = null;
        if (Kind == InteractionKind2D.Plate) Display(false);
    }

    private void Display(bool used)
    {
        Used = used;
        if (Barrier is { IsDisposed: false }) Barrier.Enabled = !used;
        if (UsedVisual is { IsDisposed: false }) UsedVisual.Enabled = used;
        if (AvailableVisual is { IsDisposed: false }) AvailableVisual.Enabled = !used;
        if (Kind is InteractionKind2D.Pickup or InteractionKind2D.Breakable && GetComponent<Collider2D>() is { } collider)
            collider.Enabled = !used;
    }

    internal bool UpdateRange(float dt, Float2 position, out float distance)
    {
        _cooldown = MathF.Max(0, _cooldown - dt);
        var diff = position - Transform.Position.XY;
        distance = Float2.Length(diff);
        if (!EnabledInHierarchy || _flow is null || Used && Permanent) return false;
        if (Kind == InteractionKind2D.Breakable)
        {
            if (_pendingBreak) TryUse();
            return false;
        }
        if (Kind == InteractionKind2D.Pickup && distance > Radius && distance <= Magnet)
        {
            var movement = diff * (MathF.Min(distance, MathF.Max(0, PullSpeed) * dt) / distance);
            Transform.Position += new Float3(movement.X, movement.Y, 0);
        }
        bool was = InRange;
        InRange = distance <= Radius;
        if (!InRange)
        {
            if (was && Kind == InteractionKind2D.Plate) Display(false);
            return false;
        }
        if (Automatic || Kind is InteractionKind2D.Plate or InteractionKind2D.Hazard or InteractionKind2D.Trigger or InteractionKind2D.Pickup)
        {
            if (!was || Kind is InteractionKind2D.Hazard or InteractionKind2D.Pickup) TryUse();
            return false;
        }
        return true;
    }

    public bool CanUse()
    {
        if (_flow is not { CanPlay: true, Player: { Dying: false } player } flow || !EnabledInHierarchy || _busy ||
            _cooldown > 0 || Used && Permanent || RequireClear && !flow.RoomCleared || GasWorld.Current.IsPaused ||
            (Kind == InteractionKind2D.Breakable ? !_pendingBreak : Float2.Distance(player.Transform.Position.XY, Transform.Position.XY) > Radius)) return false;
        if (Occluders.Mask != 0)
        {
            var delta = Transform.Position.XY - player.Transform.Position.XY;
            float distance = Float2.Length(delta);
            if (distance > .001f && GameObject.Scene!.Physics2D.Raycast(player.Transform.Position.XY, delta / distance, distance,
                out _, Occluders, QueryTriggerInteraction.Ignore)) return false;
        }
        var data = flow.Data;
        return data.Rank >= MinimumRank && data.Gold >= Price && (Key.Length == 0 || data.Count(Key) > 0) &&
            (RequiresFlag.Length == 0 || data.Flags.Contains(RequiresFlag)) &&
            (!RequiresTag.IsValid || player.GetComponent<AbilitySystemComponent>()?.HasTag(RequiresTag) == true);
    }

    public bool TryUse()
    {
        if (!CanUse()) return false;
        var flow = _flow!;
        var player = flow.Player!;
        _busy = true;
        try
        {
            if (Kind is InteractionKind2D.Portal or InteractionKind2D.Exit)
                return flow.Go(Destination, Entry);
            if (Kind == InteractionKind2D.Hazard)
            {
                if (player.GetComponent<HitGroup2D>() is { Invulnerable: true }) return false;
                if (Effect.Res is { } hazard) player.GetComponent<AbilitySystemComponent>()!.ApplyGameplayEffectToSelf(hazard);
                else if (!player.Damage(Damage)) return false;
            }
            else
            {
                if (!flow.Hero.Grant(Reward, Permanent ? _key : "", ConsumeKey ? Key : "", Price)) return false;
                if (Kind == InteractionKind2D.Checkpoint) flow.Checkpoint(this);
                if (Effect.Res is { } effect) player.GetComponent<AbilitySystemComponent>()!.ApplyGameplayEffectToSelf(effect);
                bool active = Kind != InteractionKind2D.Lever || !Used;
                if (Permanent || Kind == InteractionKind2D.Lever)
                {
                    if (active) flow.Data.Flags.Add(_key); else flow.Data.Flags.Remove(_key);
                }
                if (SetFlag.Length > 0 && Kind != InteractionKind2D.Plate)
                {
                    if (active) flow.Data.Flags.Add(SetFlag); else flow.Data.Flags.Remove(SetFlag);
                }
                Display(active);
                flow.Signal(ObjectiveKind2D.Interact, Id);
            }
            _cooldown = MathF.Max(0, Cooldown);
            Activated?.Invoke(this);
            return true;
        }
        finally { _busy = false; }
    }

    public override void DrawGizmosSelected() =>
        Debug.DrawWireCircle(Transform.Position, Float3.UnitZ, MathF.Max(0, Radius), Color.Yellow);
}

/// <summary>One room-local query per physics step. No global object search, per-object polling or per-frame strings.</summary>
[ExecutionOrder(350), AddComponentMenu("2D/Levels/Interactor")]
public sealed class Interactor2D : MonoBehaviour
{
    public LevelFlow2D? Flow;
    public PlayerInput? PlayerInput;
    public string Action = "Interact";
    public Interaction2D? Focus { get; private set; }
    public float Held { get; private set; }
    public event Action<Interaction2D?>? FocusChanged;
    private bool _pressed, _holding, _used;
    public override void OnEnable() => PlayerInput ??= GetComponent<PlayerInput>();
    public override void Update()
    {
        if (PlayerInput is null) return;
        if (PlayerInput is { EnabledInHierarchy: true } && PlayerInput.Actions?.FindAction(Action) is { Enabled: true } input)
            Command(input.WasPressedThisFrame(), input.IsPressed());
        else ResetInput();
    }
    public void Command(bool press, bool held) { _pressed |= press; _holding = held; }
    private void Select(Interaction2D? obj)
    {
        if (ReferenceEquals(Focus, obj)) return;
        Focus = obj;
        Held = 0;
        _used = false;
        FocusChanged?.Invoke(obj);
    }

    [HotPath]
    public override void FixedUpdate()
    {
        if (Flow is not { CanPlay: true, Current: { } room, Player: { Dying: false } player } flow || GasWorld.Current.IsPaused)
        { ResetInput(); return; }
        float best = float.PositiveInfinity;
        Interaction2D? next = null;
        var pos = player.Transform.Position.XY;
        foreach (var obj in room.Objects)
        {
            if (obj.IsDisposed || !obj.UpdateRange(Time.FixedDeltaTime, pos, out float distance))
            {
                if (!ReferenceEquals(flow.Current, room) || !flow.CanPlay) { ResetInput(); return; }
                continue;
            }
            if (next is not null && (obj.Priority < next.Priority || obj.Priority == next.Priority && distance >= best)) continue;
            best = distance;
            next = obj;
        }
        Select(next);
        if (next is not null)
        {
            if (!_holding) { Held = 0; _used = false; }
            else Held += Time.FixedDeltaTime;
            if (next.Hold <= 0 ? _pressed : !_used && Held >= next.Hold) _used = next.TryUse();
        }
        _pressed = false;
    }

    private void ResetInput() { Select(null); _pressed = _holding = _used = false; Held = 0; }
    public override void OnDisable() => ResetInput();
}
