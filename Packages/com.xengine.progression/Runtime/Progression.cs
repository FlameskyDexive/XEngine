// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.GAS;

namespace XEngine.Runtime;

[Serializable]
public sealed class ItemDefinition
{
    public string Id = "", Label = "", Slot = "";
    public int Stack = 99, RequiredRank = 1;
    public AssetRef<GameplayEffectAsset> Effect;
}

[Serializable]
public sealed class SkillUnlock
{
    public string Id = "", Requires = "";
    public int Rank = 1, Cost = 1, Input = -1;
    public AssetRef<AbilityAsset> Ability;
}

[Serializable]
public sealed class DropEntry
{
    public string Item = "";
    public int Min = 1, Max = 1, Weight = 1;
}

[CreateAssetMenu("Gameplay/Loot Table")]
public sealed class LootTable : ScriptableObject
{
    public DropEntry[] Entries = [];
    public int Rolls = 1;
    public bool Roll(System.Random random, Dictionary<string, int> drops)
    {
        long total = 0;
        foreach (var e in Entries)
        {
            if (e == null || e.Weight < 0 || e.Min < 0 || e.Max < e.Min) return false;
            total += e.Weight;
        }
        if (total == 0 || Rolls is < 1 or > 256) return false;
        for (int i = 0; i < Rolls; i++)
        {
            long pick = random.NextInt64(total);
            foreach (var e in Entries)
            {
                if ((pick -= e.Weight) >= 0) continue;
                int amount = (int)random.NextInt64(e.Min, (long)e.Max + 1);
                if (amount > 0 && e.Item.Length > 0)
                {
                    long sum = (long)drops.GetValueOrDefault(e.Item) + amount;
                    if (sum > int.MaxValue) return false;
                    drops[e.Item] = (int)sum;
                }
                break;
            }
        }
        return true;
    }
}

[Serializable]
public sealed class Reward
{
    public string Item = "";
    public int Quantity = 1, Experience, Gold;
    public AssetRef<LootTable> Loot;
}

[CreateAssetMenu("Gameplay/Progression Rules")]
public sealed class ProgressionRules : ScriptableObject
{
    public ItemDefinition[] Items = [];
    public SkillUnlock[] Skills = [];
    public int Slots = 24;
    public int[] NextRank = [100, 250, 500, 1000];
    public AssetRef<GameplayEffectAsset> RankBonus;

    public string? ValidateRules()
    {
        if (Slots <= 0) return "Inventory has no slots.";
        foreach (int threshold in NextRank) if (threshold <= 0) return "Experience thresholds must be positive.";
        var ids = new HashSet<string>();
        foreach (var item in Items)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) || item.Stack < 1)
                return "Check item IDs, duplicates and stack limits.";
            if (item.Slot.Length > 0 && item.Effect.Res is { } effect &&
                (effect.DurationPolicy != EffectsDurationPolicy.Infinite || effect.Stacking.StackingType != StackingType.None))
                return "Gear requires an independent infinite effect: " + item.Id;
        }
        ids.Clear();
        foreach (var skill in Skills)
            if (skill == null || string.IsNullOrWhiteSpace(skill.Id) || !ids.Add(skill.Id) || skill.Cost < 0 || skill.Ability.IsExplicitNull)
                return "Check skill IDs, cost and abilities.";
        var prerequisites = new Dictionary<string, string>();
        foreach (var skill in Skills) prerequisites.Add(skill.Id, skill.Requires);
        foreach (var skill in Skills)
        {
            string key = skill.Requires;
            for (int depth = 0; key.Length > 0; depth++)
            {
                if (depth >= Skills.Length || !prerequisites.TryGetValue(key, out var next))
                    return "Unknown prerequisite or cycle: " + skill.Id;
                key = next;
            }
        }
        if (RankBonus.Res is { } rank &&
            (rank.DurationPolicy != EffectsDurationPolicy.Infinite || rank.Stacking.StackingType != StackingType.None))
            return "Rank bonus must be an independent infinite effect.";
        return null;
    }
}

/// <summary>Authoritative inventory and progression. All GAS handles are owned by this binding only.</summary>
public sealed class Progression : IDisposable
{
    public ProgressData Data { get; }
    public ProgressionRules Rules { get; }
    public event Action? Changed;
    public event Action<int>? RankedUp;
    private readonly Dictionary<string, ItemDefinition> _items = new();
    private readonly Dictionary<string, SkillUnlock> _skills = new();
    private readonly Dictionary<string, AbilitySpecHandle> _abilities = new();
    private readonly Dictionary<string, ActiveGameplayEffectHandle> _bonuses = new();
    private readonly AbilitySystemComponent? _asc;
    private readonly Dictionary<string, int> _drops = new();
    private ActiveGameplayEffectHandle _rank;
    private int _applied;
    public Progression(ProgressData data, ProgressionRules rules, AbilitySystemComponent? actor = null)
    {
        data.Validate();
        if (rules.ValidateRules() is { } issue) throw new ArgumentException(issue);
        Data = data;
        Rules = rules;
        _asc = actor;
        foreach (var item in rules.Items) _items.Add(item.Id, item);
        foreach (var skill in rules.Skills) _skills.Add(skill.Id, skill);
        Refresh();
    }

    public void Refresh()
    {
        if (_asc is not { IsDisposed: false }) return;
        if (_asc.Level != Data.Rank) _asc.SetLevel(Data.Rank);
        if (Rules.RankBonus.Res is { DurationPolicy: EffectsDurationPolicy.Infinite } bonus &&
            (_applied != Data.Rank || _asc.Effects.FindByHandle(_rank) == null))
        {
            _asc.RemoveActiveGameplayEffect(_rank);
            _rank = _asc.ApplyGameplayEffectToSelf(bonus, Data.Rank);
            _applied = Data.Rank;
        }
        foreach (var (slot, id) in Data.Gear)
            if (_items.TryGetValue(id, out var item) && item.Slot == slot && item.Effect.Res is { } effect &&
                _asc.Effects.FindByHandle(_bonuses.GetValueOrDefault(slot)) == null)
                _bonuses[slot] = _asc.ApplyGameplayEffectToSelf(effect);
        foreach (string id in Data.Skills)
            if (_skills.TryGetValue(id, out var skill) && _asc.Abilities.FindByHandle(_abilities.GetValueOrDefault(id)) == null &&
                skill.Ability.Res is { } ability && _asc.Abilities.FindByName(ability.UniqueName) == null)
                _abilities[id] = _asc.GrantAbility(ability, inputId: skill.Input);
    }

    public void Dispose()
    {
        if (_asc is not { IsDisposed: false }) return;
        foreach (var handle in _bonuses.Values) _asc.RemoveActiveGameplayEffect(handle);
        foreach (var handle in _abilities.Values) _asc.Abilities.RemoveAbility(handle);
        _asc.RemoveActiveGameplayEffect(_rank);
        _bonuses.Clear();
        _abilities.Clear();
        _rank = default;
    }

    private bool Available(string id) => Data.Count(id) > (Data.Gear.ContainsValue(id) ? 1 : 0);

    /// <summary>Preflight costs and all drops together. An unsuccessful attempt never spends the key.</summary>
    public bool Grant(Reward reward, string receipt = "", string spend = "", int price = 0, int? seed = null)
    {
        if (receipt.Length > 0 && Data.Receipts.Contains(receipt) || spend.Length > 0 && !Available(spend) ||
            price < 0 || Data.Gold < price || reward.Gold < 0 || reward.Experience < 0 ||
            Data.Gold - price > int.MaxValue - reward.Gold || Data.Experience > int.MaxValue - reward.Experience) return false;
        _drops.Clear();
        if (reward.Item.Length > 0)
        {
            if (reward.Quantity <= 0) return false;
            _drops.Add(reward.Item, reward.Quantity);
        }
        if (!reward.Loot.IsExplicitNull && reward.Loot.Res?.Roll(seed.HasValue ? new System.Random(seed.Value) : System.Random.Shared, _drops) != true)
            return false;
        if (spend.Length > 0) _drops[spend] = _drops.GetValueOrDefault(spend) - 1;
        int slots = Data.Items.Count;
        foreach (var (id, delta) in _drops)
        {
            if (!_items.TryGetValue(id, out var def)) return false;
            int current = Data.Count(id);
            long next = (long)current + delta;
            if (next < 0 || next > def.Stack) return false;
            if (next == 0 && current > 0) slots--;
            else if (current == 0 && next > 0) slots++;
        }
        if (slots > Rules.Slots) return false;
        int rank = Data.Rank, xp = Data.Experience + reward.Experience;
        while (rank <= Rules.NextRank.Length && xp >= Rules.NextRank[rank - 1])
        {
            xp -= Rules.NextRank[rank - 1];
            rank++;
        }
        int gained = rank - Data.Rank;
        if (Data.Points > int.MaxValue - gained) return false;
        foreach (var (id, delta) in _drops)
        {
            int n = Data.Count(id) + delta;
            if (n == 0) Data.Items.Remove(id); else Data.Items[id] = n;
        }
        Data.Gold = Data.Gold - price + reward.Gold;
        Data.Experience = xp;
        Data.Points += gained;
        Data.Rank = rank;
        if (receipt.Length > 0) Data.Receipts.Add(receipt);
        if (gained > 0) { Refresh(); RankedUp?.Invoke(rank); }
        Changed?.Invoke();
        return true;
    }

    public bool Equip(string id)
    {
        if (!_items.TryGetValue(id, out var item) || item.Slot.Length == 0 || Data.Count(id) == 0 ||
            Data.Rank < item.RequiredRank || Data.Gear.GetValueOrDefault(item.Slot) == id) return false;
        ActiveGameplayEffectHandle next = default;
        if (!item.Effect.IsExplicitNull)
        {
            if (_asc == null || item.Effect.Res is not { } effect) return false;
            next = _asc.ApplyGameplayEffectToSelf(effect);
            if (!next.IsValid) return false;
        }
        if (_bonuses.Remove(item.Slot, out var old)) _asc?.RemoveActiveGameplayEffect(old);
        if (next.IsValid) _bonuses[item.Slot] = next;
        Data.Gear[item.Slot] = id;
        Changed?.Invoke();
        return true;
    }

    public bool Unequip(string slot)
    {
        if (!Data.Gear.Remove(slot)) return false;
        if (_bonuses.Remove(slot, out var old)) _asc?.RemoveActiveGameplayEffect(old);
        Changed?.Invoke();
        return true;
    }

    public bool Learn(string id)
    {
        if (!_skills.TryGetValue(id, out var skill) || Data.Skills.Contains(id) || skill.Cost > Data.Points ||
            Data.Rank < skill.Rank || skill.Requires.Length > 0 && !Data.Skills.Contains(skill.Requires) || skill.Ability.Res is null) return false;
        Data.Points -= skill.Cost;
        Data.Skills.Add(id);
        Refresh();
        Changed?.Invoke();
        return true;
    }

    public bool Consume(string id)
    {
        if (_asc is null || !_items.TryGetValue(id, out var def) || def.Slot.Length > 0 || def.RequiredRank > Data.Rank ||
            !Available(id) || def.Effect.Res is not { } asset) return false;
        var effect = asset.ToRuntimeEffect();
        if (!effect.CanApply(_asc, _asc) || effect.IsImmune(_asc)) return false;
        if (--Data.Items[id] == 0) Data.Items.Remove(id);
        _asc.ApplyGameplayEffectToSelf(asset);
        Changed?.Invoke();
        return true;
    }
}
