// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Runtime.Backends.WebGPU.Native;

/// <summary>
/// Opaque WebGPU userdata. Native completions may arrive after a wait timed out
/// or a device was released. A retired token never aliases a subsequent wait.
/// The registry lock is never held while calling native code or the callback.
/// </summary>
internal readonly unsafe struct WebGPUCallbackToken : IDisposable
{
    private static readonly Dictionary<nint, object> s_targets = new();
    private static nint s_last;
    private readonly nint _id;

    internal WebGPUCallbackToken(object target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (s_targets)
        {
            _id = checked(++s_last);
            s_targets.Add(_id, target);
        }
    }

    internal void* Userdata => (void*)_id;

    internal static object? Resolve(void* userdata)
    {
        if (userdata == null) return null;
        lock (s_targets)
            return s_targets.TryGetValue((nint)userdata, out object? value) ? value : null;
    }

    public void Dispose()
    {
        lock (s_targets)
            s_targets.Remove(_id);
    }
}
