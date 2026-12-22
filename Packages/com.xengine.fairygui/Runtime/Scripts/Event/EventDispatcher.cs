// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

namespace FairyGUI
{
    public delegate void EventCallback0();
    public delegate void EventCallback1(EventContext context);

    internal interface IGObjectEventNode
    {
        EventDispatcher? EventParent { get; }
        bool IsOnStage { get; }
    }

    internal interface IGComponentEventNode : IGObjectEventNode
    {
        int EventChildCount { get; }
        EventDispatcher GetEventChildAt(int index);
    }

    public class EventDispatcher : IEventDispatcher
    {
        private Dictionary<string, EventBridge>? _dic;

        public EventDispatcher()
        {
        }

        public void AddEventListener(string strType, EventCallback1 callback)
        {
            GetBridge(strType).Add(callback);
        }

        public void AddEventListener(string strType, EventCallback0 callback)
        {
            GetBridge(strType).Add(callback);
        }

        public void RemoveEventListener(string strType, EventCallback1 callback)
        {
            if (_dic == null)
                return;

            if (_dic.TryGetValue(strType, out EventBridge? bridge))
                bridge.Remove(callback);
        }

        public void RemoveEventListener(string strType, EventCallback0 callback)
        {
            if (_dic == null)
                return;

            if (_dic.TryGetValue(strType, out EventBridge? bridge))
                bridge.Remove(callback);
        }

        public void AddCapture(string strType, EventCallback1 callback)
        {
            GetBridge(strType).AddCapture(callback);
        }

        public void RemoveCapture(string strType, EventCallback1 callback)
        {
            if (_dic == null)
                return;

            if (_dic.TryGetValue(strType, out EventBridge? bridge))
                bridge.RemoveCapture(callback);
        }

        public void RemoveEventListeners()
        {
            RemoveEventListeners(null);
        }

        public void RemoveEventListeners(string? strType)
        {
            if (_dic == null)
                return;

            if (strType != null)
            {
                if (_dic.TryGetValue(strType, out EventBridge? bridge))
                    bridge.Clear();
            }
            else
            {
                foreach (KeyValuePair<string, EventBridge> kv in _dic)
                    kv.Value.Clear();
            }
        }

        public bool hasEventListeners(string strType)
        {
            EventBridge? bridge = TryGetEventBridge(strType);
            return bridge != null && !bridge.isEmpty;
        }

        public bool isDispatching(string strType)
        {
            EventBridge? bridge = TryGetEventBridge(strType);
            return bridge != null && bridge._dispatching;
        }

        internal EventBridge? TryGetEventBridge(string strType)
        {
            if (_dic == null)
                return null;

            _dic.TryGetValue(strType, out EventBridge? bridge);
            return bridge;
        }

        internal EventBridge GetEventBridge(string strType)
        {
            _dic ??= new Dictionary<string, EventBridge>();

            if (!_dic.TryGetValue(strType, out EventBridge? bridge))
            {
                bridge = new EventBridge(this);
                _dic[strType] = bridge;
            }
            return bridge;
        }

        public bool DispatchEvent(string strType) => DispatchEvent(strType, null);
        public bool DispatchEvent(string strType, object? data) => InternalDispatchEvent(strType, null, data, null);
        public bool DispatchEvent(string strType, object? data, object? initiator) => InternalDispatchEvent(strType, null, data, initiator);

        private static InputEvent sCurrentInputEvent = new InputEvent();

        internal bool InternalDispatchEvent(string strType, EventBridge? bridge, object? data, object? initiator)
        {
            bridge ??= TryGetEventBridge(strType);

            EventBridge? gBridge = null;
            if (this is DisplayObject displayObject && displayObject.OwnerDispatcher != null)
                gBridge = displayObject.OwnerDispatcher.TryGetEventBridge(strType);

            bool b1 = bridge != null && !bridge.isEmpty;
            bool b2 = gBridge != null && !gBridge.isEmpty;
            if (b1 || b2)
            {
                EventContext context = EventContext.Get();
                context.initiator = initiator ?? this;
                context.type = strType;
                context.data = data;
                if (data is InputEvent ie)
                    sCurrentInputEvent = ie;
                context.inputEvent = sCurrentInputEvent;

                if (b1)
                {
                    bridge!.CallCaptureInternal(context);
                    bridge.CallInternal(context);
                }

                if (b2)
                {
                    gBridge!.CallCaptureInternal(context);
                    gBridge.CallInternal(context);
                }

                bool defaultPrevented = context._defaultPrevented;
                context.initiator = null;
                context.sender = null;
                context.data = null;
                EventContext.Return(context);

                return defaultPrevented;
            }
            return false;
        }

        public bool DispatchEvent(EventContext context)
        {
            EventBridge? bridge = TryGetEventBridge(context.type!);
            EventBridge? gBridge = null;
            if (this is DisplayObject displayObject && displayObject.OwnerDispatcher != null)
                gBridge = displayObject.OwnerDispatcher.TryGetEventBridge(context.type!);

            EventDispatcher? savedSender = context.sender;

            if (bridge != null && !bridge.isEmpty)
            {
                bridge.CallCaptureInternal(context);
                bridge.CallInternal(context);
            }

            if (gBridge != null && !gBridge.isEmpty)
            {
                gBridge.CallCaptureInternal(context);
                gBridge.CallInternal(context);
            }

            context.sender = savedSender;
            return context._defaultPrevented;
        }

        internal bool BubbleEvent(string strType, object? data, List<EventBridge>? addChain)
        {
            EventContext context = EventContext.Get();
            context.initiator = this;
            context.type = strType;
            context.data = data;
            if (data is InputEvent ie)
                sCurrentInputEvent = ie;
            context.inputEvent = sCurrentInputEvent;

            List<EventBridge> bubbleChain = context.callChain;
            bubbleChain.Clear();

            GetChainBridges(strType, bubbleChain, true);

            int length = bubbleChain.Count;
            for (int i = length - 1; i >= 0; i--)
            {
                bubbleChain[i].CallCaptureInternal(context);
                if (context._touchCapture)
                {
                    context._touchCapture = false;
                    if (strType == "onTouchBegin")
                        Stage.inst.AddTouchMonitor(context.inputEvent.touchId, bubbleChain[i].owner);
                }
            }

            if (!context._stopsPropagation)
            {
                for (int i = 0; i < length; ++i)
                {
                    bubbleChain[i].CallInternal(context);

                    if (context._touchCapture)
                    {
                        context._touchCapture = false;
                        if (strType == "onTouchBegin")
                            Stage.inst.AddTouchMonitor(context.inputEvent.touchId, bubbleChain[i].owner);
                    }

                    if (context._stopsPropagation)
                        break;
                }

                if (addChain != null)
                {
                    int addLength = addChain.Count;
                    for (int i = 0; i < addLength; ++i)
                    {
                        EventBridge bridge = addChain[i];
                        if (bubbleChain.IndexOf(bridge) == -1)
                        {
                            bridge.CallCaptureInternal(context);
                            bridge.CallInternal(context);
                        }
                    }
                }
            }

            bool defaultPrevented = context._defaultPrevented;
            context.initiator = null;
            context.sender = null;
            context.data = null;
            EventContext.Return(context);
            return defaultPrevented;
        }

        public bool BubbleEvent(string strType, object? data) => BubbleEvent(strType, data, null);

        public bool BroadcastEvent(string strType, object? data)
        {
            EventContext context = EventContext.Get();
            context.initiator = this;
            context.type = strType;
            context.data = data;
            if (data is InputEvent ie)
                sCurrentInputEvent = ie;
            context.inputEvent = sCurrentInputEvent;

            List<EventBridge> bubbleChain = context.callChain;
            bubbleChain.Clear();

            if (this is Container container)
                GetChildEventBridges(strType, container, bubbleChain);
            else if (this is IGComponentEventNode gComponent)
                GetChildEventBridges(strType, gComponent, bubbleChain);

            int length = bubbleChain.Count;
            for (int i = 0; i < length; ++i)
                bubbleChain[i].CallInternal(context);

            bool defaultPrevented = context._defaultPrevented;
            context.initiator = null;
            context.sender = null;
            context.data = null;
            EventContext.Return(context);
            return defaultPrevented;
        }

        private EventBridge GetBridge(string strType)
        {
            if (strType == null)
                throw new ArgumentNullException(nameof(strType), "event type cant be null");

            _dic ??= new Dictionary<string, EventBridge>();

            if (!_dic.TryGetValue(strType, out EventBridge? bridge))
            {
                bridge = new EventBridge(this);
                _dic[strType] = bridge;
            }

            return bridge;
        }

        private static void GetChildEventBridges(string strType, Container container, List<EventBridge> bridges)
        {
            EventBridge? bridge = container.TryGetEventBridge(strType);
            if (bridge != null)
                bridges.Add(bridge);
            if (container.OwnerDispatcher != null)
            {
                bridge = container.OwnerDispatcher.TryGetEventBridge(strType);
                if (bridge != null && !bridge.isEmpty)
                    bridges.Add(bridge);
            }

            int count = container.numChildren;
            for (int i = 0; i < count; ++i)
            {
                DisplayObject obj = container.GetChildAt(i);
                if (obj is Container childContainer)
                    GetChildEventBridges(strType, childContainer, bridges);
                else
                {
                    bridge = obj.TryGetEventBridge(strType);
                    if (bridge != null && !bridge.isEmpty)
                        bridges.Add(bridge);

                    if (obj.OwnerDispatcher != null)
                    {
                        bridge = obj.OwnerDispatcher.TryGetEventBridge(strType);
                        if (bridge != null && !bridge.isEmpty)
                            bridges.Add(bridge);
                    }
                }
            }
        }

        private static void GetChildEventBridges(string strType, IGComponentEventNode container, List<EventBridge> bridges)
        {
            if (container is EventDispatcher dispatcher)
            {
                EventBridge? bridge = dispatcher.TryGetEventBridge(strType);
                if (bridge != null)
                    bridges.Add(bridge);
            }

            int count = container.EventChildCount;
            for (int i = 0; i < count; ++i)
            {
                EventDispatcher obj = container.GetEventChildAt(i);
                if (obj is IGComponentEventNode childContainer)
                    GetChildEventBridges(strType, childContainer, bridges);
                else
                {
                    EventBridge? bridge = obj.TryGetEventBridge(strType);
                    if (bridge != null)
                        bridges.Add(bridge);
                }
            }
        }

        internal void GetChainBridges(string strType, List<EventBridge> chain, bool bubble)
        {
            EventBridge? bridge = TryGetEventBridge(strType);
            if (bridge != null && !bridge.isEmpty)
                chain.Add(bridge);

            if (this is DisplayObject displayObject && displayObject.OwnerDispatcher != null)
            {
                bridge = displayObject.OwnerDispatcher.TryGetEventBridge(strType);
                if (bridge != null && !bridge.isEmpty)
                    chain.Add(bridge);
            }

            if (!bubble)
                return;

            if (this is DisplayObject element)
            {
                while ((element = element.parent!) != null)
                {
                    bridge = element.TryGetEventBridge(strType);
                    if (bridge != null && !bridge.isEmpty)
                        chain.Add(bridge);

                    if (element.OwnerDispatcher != null)
                    {
                        bridge = element.OwnerDispatcher.TryGetEventBridge(strType);
                        if (bridge != null && !bridge.isEmpty)
                            chain.Add(bridge);
                    }
                }
            }
            else if (this is IGObjectEventNode node)
            {
                EventDispatcher? parent = node.EventParent;
                while (parent != null)
                {
                    bridge = parent.TryGetEventBridge(strType);
                    if (bridge != null && !bridge.isEmpty)
                        chain.Add(bridge);

                    parent = parent is IGObjectEventNode parentNode ? parentNode.EventParent : null;
                }
            }
        }
    }
}
