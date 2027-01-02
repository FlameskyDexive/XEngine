// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if !XENGINE_MOBILE
using System;

using Silk.NET.Input;

namespace XEngine.Runtime;

// Silk's polled wheel holds only the last event. Keep every callback, including
// events dispatched by the idle pump, until this window starts its next frame.
internal struct DesktopScroll
{
    private bool _hasCallbacks;
    private float _pending;
    private bool _precise;

    internal readonly bool HasPending => _pending != 0f;

    internal void Add(float delta)
    {
        _hasCallbacks = true;
        bool precise = false;
        if (OperatingSystem.IsMacOS())
            delta = Platforms.macOS.MacScrollWheel.ReadDelta(delta, out precise);

        float sum = _pending + delta;
        if (delta == 0f || !float.IsFinite(sum)) return;
        _pending = sum;
        _precise |= precise;
    }

    internal (float Delta, bool Precise) Consume(IMouse? mouse)
    {
        // Keep the fallback for polling-only devices. Never replay a callback
        // via the polled value, even when opposing deltas cancelled each other.
        if (!_hasCallbacks && mouse is { ScrollWheels.Count: > 0 })
        {
            float delta = mouse.ScrollWheels[0].Y;
            return (float.IsFinite(delta) ? delta : 0f, false);
        }

        var sample = (_pending, _pending != 0f && _precise);
        Clear();
        return sample;
    }

    internal void Clear()
    {
        _pending = 0f;
        _precise = false;
    }
}
#endif
