// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>Controls when a per-tag listener fires on <see cref="GameplayTagCountContainer"/>.</summary>
public enum GameplayTagEventType : byte
{
    /// <summary>Fires only when the rolled-up tag count transitions between 0 and &gt; 0.</summary>
    NewOrRemoved = 0,

    /// <summary>Fires on every increment or decrement of the rolled-up tag count.</summary>
    AnyCountChange = 1,
}

/// <summary>Origin category for debugger inspection of active tags.</summary>
public enum GameplayTagSourceKind : byte
{
    Innate = 0,
    Loose = 1,
    GameplayEffect = 2,
    GameplayAbility = 3,
}

/// <summary>Snapshot entry exposed to editor debuggers and runtime diagnostics.</summary>
public readonly struct ActiveTagDebugInfo
{
    public readonly GameplayTag Tag;
    public readonly int ExplicitCount;
    public readonly int RolledUpCount;
    public readonly int InnateCount;
    public readonly int LooseCount;
    public readonly int DynamicCount;

    public ActiveTagDebugInfo(
        GameplayTag tag,
        int explicitCount,
        int rolledUpCount,
        int innateCount,
        int looseCount,
        int dynamicCount)
    {
        Tag = tag;
        ExplicitCount = explicitCount;
        RolledUpCount = rolledUpCount;
        InnateCount = innateCount;
        LooseCount = looseCount;
        DynamicCount = dynamicCount;
    }
}

/// <summary>
/// O(1) hierarchical reference-counted tag tracker modeled after UE's <c>FGameplayTagCountContainer</c>.
/// Tracks both explicit tag counts and rolled-up ancestor counts so <see cref="HasTag(GameplayTag)"/>
/// executes in O(1) with zero allocations, while firing fine-grained per-tag count events.
/// </summary>
public sealed class GameplayTagCountContainer
{
    private readonly struct TagEventSubscription
    {
        public readonly int TagId;
        public readonly GameplayTagEventType EventType;
        public readonly Action<GameplayTag, int> Callback;

        public TagEventSubscription(int tagId, GameplayTagEventType eventType, Action<GameplayTag, int> callback)
        {
            TagId = tagId;
            EventType = eventType;
            Callback = callback;
        }
    }

    private readonly struct DynamicGrantEntry
    {
        public readonly object Source;
        public readonly GameplayTagSourceKind Kind;
        public readonly string SourceLabel;
        public readonly int TagId;

        public DynamicGrantEntry(object source, GameplayTagSourceKind kind, string sourceLabel, int tagId)
        {
            Source = source;
            Kind = kind;
            SourceLabel = sourceLabel;
            TagId = tagId;
        }
    }

    private readonly Dictionary<int, int> _explicitCounts = new(32);
    private readonly Dictionary<int, int> _rolledUpCounts = new(64);
    private readonly Dictionary<int, int> _innateCounts = new(16);
    private readonly Dictionary<int, int> _looseCounts = new(16);
    private readonly List<DynamicGrantEntry> _dynamicGrants = new(16);

    private readonly List<TagEventSubscription> _tagListeners = new(16);
    private readonly List<Action> _anyTagChangedListeners = new(8);

    // Reused scratch buffer for batch notification so compound tag changes don't fire duplicate dirty events.
    private readonly List<(int TagId, int OldCount, int NewCount)> _pendingEvents = new(16);
    private int _version;

    /// <summary>Monotonically incremented whenever any tag count changes.</summary>
    public int Version => _version;

    public void RegisterAnyTagChanged(Action listener)
    {
        if (listener == null) return;
        for (int i = 0; i < _anyTagChangedListeners.Count; i++)
            if (ReferenceEquals(_anyTagChangedListeners[i], listener)) return;
        _anyTagChangedListeners.Add(listener);
    }

    public void UnregisterAnyTagChanged(Action listener)
    {
        if (listener == null) return;
        for (int i = _anyTagChangedListeners.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_anyTagChangedListeners[i], listener))
            {
                _anyTagChangedListeners.RemoveAt(i);
                return;
            }
        }
    }

    public void RegisterTagEvent(GameplayTag tag, GameplayTagEventType eventType, Action<GameplayTag, int> callback)
    {
        if (!tag.IsValid || callback == null)
            return;
        _tagListeners.Add(new TagEventSubscription(tag.Id, eventType, callback));
    }

    public void UnregisterTagEvent(GameplayTag tag, Action<GameplayTag, int> callback)
    {
        if (!tag.IsValid || callback == null)
            return;
        for (int i = _tagListeners.Count - 1; i >= 0; i--)
        {
            if (_tagListeners[i].TagId == tag.Id && ReferenceEquals(_tagListeners[i].Callback, callback))
                _tagListeners.RemoveAt(i);
        }
    }

    // ---- O(1) Query API (Zero-Alloc HotPath) --------------------------------------------

    /// <summary>O(1) hierarchical check: true if this tag OR any descendant tag is present.</summary>
    [HotPath]
    public bool HasTag(GameplayTag tag)
    {
        return tag.IsValid && _rolledUpCounts.TryGetValue(tag.Id, out int count) && count > 0;
    }

    /// <summary>O(1) exact check: true iff this exact tag was explicitly added (ignoring children).</summary>
    [HotPath]
    public bool HasTagExact(GameplayTag tag)
    {
        return tag.IsValid && _explicitCounts.TryGetValue(tag.Id, out int count) && count > 0;
    }

    /// <summary>Returns the rolled-up count (self + descendants) for <paramref name="tag"/>.</summary>
    [HotPath]
    public int GetTagCount(GameplayTag tag)
    {
        return tag.IsValid && _rolledUpCounts.TryGetValue(tag.Id, out int count) ? count : 0;
    }

    /// <summary>Returns the exact explicit count for <paramref name="tag"/>.</summary>
    [HotPath]
    public int GetExplicitTagCount(GameplayTag tag)
    {
        return tag.IsValid && _explicitCounts.TryGetValue(tag.Id, out int count) ? count : 0;
    }

    [HotPath]
    public bool HasAllTags(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (!HasTag(tags[i]))
                return false;
        }
        return true;
    }

    [HotPath]
    public bool HasAllTagsExact(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (!HasTagExact(tags[i]))
                return false;
        }
        return true;
    }

    [HotPath]
    public bool HasAnyTags(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (HasTag(tags[i]))
                return true;
        }
        return false;
    }

    [HotPath]
    public bool HasAnyTagsExact(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (HasTagExact(tags[i]))
                return true;
        }
        return false;
    }

    [HotPath]
    public bool HasNoneTags(in GameplayTagSet set) => !HasAnyTags(in set);

    // ---- Innate / Fixed Tags ------------------------------------------------------------

    public void SetInnateTags(in GameplayTagSet tags)
    {
        bool anyChanged = false;
        _pendingEvents.Clear();

        // Remove previous innate counts.
        if (_innateCounts.Count > 0)
        {
            foreach (var kv in _innateCounts)
            {
                if (kv.Value > 0)
                    anyChanged |= ApplyDeltaInternal(kv.Key, -kv.Value);
            }
            _innateCounts.Clear();
        }

        // Apply new innate tags.
        GameplayTag[] arr = tags.Tags;
        for (int i = 0; i < arr.Length; i++)
        {
            int id = arr[i].Id;
            if (id <= GameplayTagRegistry.InvalidId) continue;
            _innateCounts.TryGetValue(id, out int prev);
            _innateCounts[id] = prev + 1;
            anyChanged |= ApplyDeltaInternal(id, 1);
        }

        if (anyChanged)
            FlushNotifications();
    }

    public void AddInnateTag(GameplayTag tag)
    {
        if (!tag.IsValid) return;
        _innateCounts.TryGetValue(tag.Id, out int prev);
        if (prev > 0) return; // innate tag set semantics: idempotent presence
        _innateCounts[tag.Id] = 1;
        _pendingEvents.Clear();
        if (ApplyDeltaInternal(tag.Id, 1))
            FlushNotifications();
    }

    public void RemoveInnateTag(GameplayTag tag)
    {
        if (!tag.IsValid) return;
        if (!_innateCounts.TryGetValue(tag.Id, out int prev) || prev <= 0)
            return;
        _innateCounts.Remove(tag.Id);
        _pendingEvents.Clear();
        if (ApplyDeltaInternal(tag.Id, -prev))
            FlushNotifications();
    }

    // ---- Loose Tags (Ref-Counted, UE AddLooseGameplayTag) -------------------------------

    public void AddLooseTag(GameplayTag tag, int count = 1)
    {
        if (!tag.IsValid || count <= 0)
            return;
        _looseCounts.TryGetValue(tag.Id, out int prev);
        _looseCounts[tag.Id] = prev + count;
        _pendingEvents.Clear();
        if (ApplyDeltaInternal(tag.Id, count))
            FlushNotifications();
    }

    public void AddLooseTags(in GameplayTagSet tags, int count = 1)
    {
        if (tags.IsEmpty || count <= 0)
            return;
        _pendingEvents.Clear();
        bool changed = false;
        GameplayTag[] arr = tags.Tags;
        for (int i = 0; i < arr.Length; i++)
        {
            int id = arr[i].Id;
            if (id <= GameplayTagRegistry.InvalidId) continue;
            _looseCounts.TryGetValue(id, out int prev);
            _looseCounts[id] = prev + count;
            changed |= ApplyDeltaInternal(id, count);
        }
        if (changed)
            FlushNotifications();
    }

    public void RemoveLooseTag(GameplayTag tag, int count = 1)
    {
        if (!tag.IsValid || count <= 0)
            return;
        if (!_looseCounts.TryGetValue(tag.Id, out int prev) || prev <= 0)
            return;
        int actualRemove = count >= prev ? prev : count;
        int next = prev - actualRemove;
        if (next == 0)
            _looseCounts.Remove(tag.Id);
        else
            _looseCounts[tag.Id] = next;

        _pendingEvents.Clear();
        if (ApplyDeltaInternal(tag.Id, -actualRemove))
            FlushNotifications();
    }

    public void RemoveLooseTags(in GameplayTagSet tags, int count = 1)
    {
        if (tags.IsEmpty || count <= 0)
            return;
        _pendingEvents.Clear();
        bool changed = false;
        GameplayTag[] arr = tags.Tags;
        for (int i = 0; i < arr.Length; i++)
        {
            int id = arr[i].Id;
            if (!_looseCounts.TryGetValue(id, out int prev) || prev <= 0)
                continue;
            int actualRemove = count >= prev ? prev : count;
            int next = prev - actualRemove;
            if (next == 0)
                _looseCounts.Remove(id);
            else
                _looseCounts[id] = next;
            changed |= ApplyDeltaInternal(id, -actualRemove);
        }
        if (changed)
            FlushNotifications();
    }

    // ---- Source-Attributed Dynamic Tags (GE / Ability) ----------------------------------

    public void AddDynamicTags(object source, GameplayTagSourceKind kind, string sourceLabel, in GameplayTagSet tags)
    {
        if (source == null || tags.IsEmpty)
            return;

        _pendingEvents.Clear();
        bool changed = false;
        GameplayTag[] arr = tags.Tags;
        for (int i = 0; i < arr.Length; i++)
        {
            int id = arr[i].Id;
            if (id <= GameplayTagRegistry.InvalidId)
                continue;

            // Avoid double-granting the exact same tag from the exact same source object.
            bool exists = false;
            for (int j = 0; j < _dynamicGrants.Count; j++)
            {
                if (ReferenceEquals(_dynamicGrants[j].Source, source) && _dynamicGrants[j].TagId == id)
                {
                    exists = true;
                    break;
                }
            }
            if (exists)
                continue;

            _dynamicGrants.Add(new DynamicGrantEntry(source, kind, sourceLabel ?? string.Empty, id));
            changed |= ApplyDeltaInternal(id, 1);
        }

        if (changed)
            FlushNotifications();
    }

    public void RemoveDynamicTagsFromSource(object source)
    {
        if (source == null || _dynamicGrants.Count == 0)
            return;

        _pendingEvents.Clear();
        bool changed = false;
        for (int i = _dynamicGrants.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_dynamicGrants[i].Source, source))
            {
                int id = _dynamicGrants[i].TagId;
                _dynamicGrants.RemoveAt(i);
                changed |= ApplyDeltaInternal(id, -1);
            }
        }

        if (changed)
            FlushNotifications();
    }

    public void ClearDynamicAndLooseTags()
    {
        _pendingEvents.Clear();
        bool changed = false;

        for (int i = _dynamicGrants.Count - 1; i >= 0; i--)
            changed |= ApplyDeltaInternal(_dynamicGrants[i].TagId, -1);
        _dynamicGrants.Clear();

        if (_looseCounts.Count > 0)
        {
            foreach (var kv in _looseCounts)
            {
                if (kv.Value > 0)
                    changed |= ApplyDeltaInternal(kv.Key, -kv.Value);
            }
            _looseCounts.Clear();
        }

        if (changed)
            FlushNotifications();
    }

    public void ClearAll()
    {
        bool hadAny = _explicitCounts.Count > 0;
        _explicitCounts.Clear();
        _rolledUpCounts.Clear();
        _innateCounts.Clear();
        _looseCounts.Clear();
        _dynamicGrants.Clear();
        _pendingEvents.Clear();
        if (hadAny)
        {
            _version++;
            for (int i = 0; i < _anyTagChangedListeners.Count; i++)
                _anyTagChangedListeners[i].Invoke();
        }
    }

    // ---- Snapshot & Debugger Inspection -------------------------------------------------

    public void CopyExplicitTagsTo(GameplayTagContainer destination)
    {
        destination.Clear();
        foreach (var kv in _explicitCounts)
        {
            if (kv.Value > 0)
                destination.AddTag(GameplayTag.FromIdUnsafe(kv.Key));
        }
    }

    public void FillDebugInfo(List<ActiveTagDebugInfo> results)
    {
        results.Clear();
        foreach (var kv in _explicitCounts)
        {
            if (kv.Value <= 0) continue;
            int id = kv.Key;
            _rolledUpCounts.TryGetValue(id, out int rolled);
            _innateCounts.TryGetValue(id, out int innate);
            _looseCounts.TryGetValue(id, out int loose);
            int dynamicCount = 0;
            for (int i = 0; i < _dynamicGrants.Count; i++)
            {
                if (_dynamicGrants[i].TagId == id)
                    dynamicCount++;
            }
            results.Add(new ActiveTagDebugInfo(GameplayTag.FromIdUnsafe(id), kv.Value, rolled, innate, loose, dynamicCount));
        }
    }

    public void FillSourceLabelsForTag(GameplayTag tag, List<string> labels)
    {
        labels.Clear();
        if (!tag.IsValid) return;
        int id = tag.Id;
        if (_innateCounts.TryGetValue(id, out int innate) && innate > 0)
            labels.Add("Innate");
        if (_looseCounts.TryGetValue(id, out int loose) && loose > 0)
            labels.Add($"Loose (x{loose})");
        for (int i = 0; i < _dynamicGrants.Count; i++)
        {
            if (_dynamicGrants[i].TagId == id)
                labels.Add($"{_dynamicGrants[i].Kind}: {_dynamicGrants[i].SourceLabel}");
        }
    }

    // ---- Internal Ref-Count Rollup Engine -----------------------------------------------

    private bool ApplyDeltaInternal(int tagId, int delta)
    {
        if (tagId <= GameplayTagRegistry.InvalidId || delta == 0)
            return false;

        _explicitCounts.TryGetValue(tagId, out int oldExplicit);
        int newExplicit = oldExplicit + delta;
        if (newExplicit < 0) newExplicit = 0;
        int effectiveDelta = newExplicit - oldExplicit;
        if (effectiveDelta == 0)
            return false;

        if (newExplicit == 0)
            _explicitCounts.Remove(tagId);
        else
            _explicitCounts[tagId] = newExplicit;

        // Roll up delta onto self and every ancestor for O(1) HasTag(parent).
        ApplyRollupDelta(tagId, effectiveDelta);
        int[] ancestors = GameplayTagRegistry.GetAncestorIds(tagId);
        for (int i = 0; i < ancestors.Length; i++)
            ApplyRollupDelta(ancestors[i], effectiveDelta);

        return true;
    }

    private void ApplyRollupDelta(int tagId, int delta)
    {
        _rolledUpCounts.TryGetValue(tagId, out int oldCount);
        int newCount = oldCount + delta;
        if (newCount < 0) newCount = 0;
        if (newCount == 0)
            _rolledUpCounts.Remove(tagId);
        else
            _rolledUpCounts[tagId] = newCount;

        if (oldCount != newCount)
            RecordPendingEvent(tagId, oldCount, newCount);
    }

    private void RecordPendingEvent(int tagId, int oldCount, int newCount)
    {
        // Coalesce multiple deltas to the same ancestor within a single batch operation.
        for (int i = 0; i < _pendingEvents.Count; i++)
        {
            if (_pendingEvents[i].TagId == tagId)
            {
                _pendingEvents[i] = (tagId, _pendingEvents[i].OldCount, newCount);
                return;
            }
        }
        _pendingEvents.Add((tagId, oldCount, newCount));
    }

    private void FlushNotifications()
    {
        _version++;

        // Snapshot pending events count before invoking callbacks that might themselves mutate tags.
        int eventCount = _pendingEvents.Count;
        if (eventCount > 0 && _tagListeners.Count > 0)
        {
            // Copy locally only if listeners exist to keep re-entrancy safe.
            var snapshot = new (int TagId, int OldCount, int NewCount)[eventCount];
            for (int i = 0; i < eventCount; i++)
                snapshot[i] = _pendingEvents[i];
            _pendingEvents.Clear();

            for (int e = 0; e < snapshot.Length; e++)
            {
                var item = snapshot[e];
                if (item.OldCount == item.NewCount)
                    continue;
                bool edgeChanged = (item.OldCount == 0 && item.NewCount > 0) || (item.OldCount > 0 && item.NewCount == 0);
                GameplayTag tag = GameplayTag.FromIdUnsafe(item.TagId);

                for (int l = _tagListeners.Count - 1; l >= 0; l--)
                {
                    TagEventSubscription sub = _tagListeners[l];
                    if (sub.TagId != item.TagId)
                        continue;
                    if (sub.EventType == GameplayTagEventType.AnyCountChange || edgeChanged)
                        sub.Callback.Invoke(tag, item.NewCount);
                }
            }
        }
        else
        {
            _pendingEvents.Clear();
        }

        for (int i = 0; i < _anyTagChangedListeners.Count; i++)
            _anyTagChangedListeners[i].Invoke();
    }
}
