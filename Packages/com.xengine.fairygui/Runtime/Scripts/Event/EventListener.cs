// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

namespace FairyGUI
{
    public class EventListener
    {
        private readonly EventBridge _bridge;
        private readonly string _type;

        public EventListener(EventDispatcher owner, string type)
        {
            _bridge = owner.GetEventBridge(type);
            _type = type;
        }

        public string type => _type;

        public void AddCapture(EventCallback1 callback) => _bridge.AddCapture(callback);
        public void RemoveCapture(EventCallback1 callback) => _bridge.RemoveCapture(callback);
        public void Add(EventCallback1 callback) => _bridge.Add(callback);
        public void Remove(EventCallback1 callback) => _bridge.Remove(callback);
        public void Add(EventCallback0 callback) => _bridge.Add(callback);
        public void Remove(EventCallback0 callback) => _bridge.Remove(callback);

        public void Set(EventCallback1? callback)
        {
            _bridge.Clear();
            if (callback != null)
                _bridge.Add(callback);
        }

        public void Set(EventCallback0? callback)
        {
            _bridge.Clear();
            if (callback != null)
                _bridge.Add(callback);
        }

        public bool isEmpty => !_bridge.owner.hasEventListeners(_type);
        public bool isDispatching => _bridge.owner.isDispatching(_type);
        public void Clear() => _bridge.Clear();

        public bool Call() => _bridge.owner.InternalDispatchEvent(_type, _bridge, null, null);
        public bool Call(object? data) => _bridge.owner.InternalDispatchEvent(_type, _bridge, data, null);
        public bool BubbleCall(object? data) => _bridge.owner.BubbleEvent(_type, data);
        public bool BubbleCall() => _bridge.owner.BubbleEvent(_type, null);
        public bool BroadcastCall(object? data) => _bridge.owner.BroadcastEvent(_type, data);
        public bool BroadcastCall() => _bridge.owner.BroadcastEvent(_type, null);
    }
}
