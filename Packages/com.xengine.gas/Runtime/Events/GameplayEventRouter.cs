// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.GAS;

/// <summary>
/// Per-ASC hierarchical GameplayEvent dispatcher powering event-triggered passive abilities
/// and <see cref="AbilityTask.WaitGameplayEvent"/> awaiters.
/// </summary>
public sealed class GameplayEventRouter
{
    public delegate void GameplayEventHandler(in GameplayEventData payload);

    private readonly struct Subscription
    {
        public readonly GameplayTag FilterTag;
        public readonly bool ExactMatch;
        public readonly GameplayEventHandler Handler;

        public Subscription(GameplayTag filterTag, bool exactMatch, GameplayEventHandler handler)
        {
            FilterTag = filterTag;
            ExactMatch = exactMatch;
            Handler = handler;
        }
    }

    private readonly List<Subscription> _subscriptions = new(8);
    private readonly List<GameplayEventHandler> _dispatchScratch = new(8);

    public void Subscribe(GameplayTag tag, GameplayEventHandler handler, bool exactMatch = false)
    {
        if (!tag.IsValid || handler == null)
            return;
        _subscriptions.Add(new Subscription(tag, exactMatch, handler));
    }

    public void Unsubscribe(GameplayTag tag, GameplayEventHandler handler)
    {
        if (handler == null)
            return;
        for (int i = _subscriptions.Count - 1; i >= 0; i--)
        {
            if (_subscriptions[i].FilterTag == tag && ReferenceEquals(_subscriptions[i].Handler, handler))
                _subscriptions.RemoveAt(i);
        }
    }

    public int SendEvent(GameplayTag eventTag, in GameplayEventData payload)
    {
        if (!eventTag.IsValid || _subscriptions.Count == 0)
            return 0;

        GameplayEventData resolved = payload;
        if (!resolved.EventTag.IsValid)
            resolved.EventTag = eventTag;

        // Collect matching handlers first so callbacks can safely subscribe/unsubscribe during dispatch.
        _dispatchScratch.Clear();
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            Subscription sub = _subscriptions[i];
            bool match = sub.ExactMatch ? eventTag.HasTagExact(sub.FilterTag) : eventTag.HasTag(sub.FilterTag);
            if (match)
                _dispatchScratch.Add(sub.Handler);
        }

        int invoked = _dispatchScratch.Count;
        for (int i = 0; i < invoked; i++)
            _dispatchScratch[i].Invoke(in resolved);

        _dispatchScratch.Clear();
        return invoked;
    }

    public void Clear()
    {
        _subscriptions.Clear();
        _dispatchScratch.Clear();
    }
}
