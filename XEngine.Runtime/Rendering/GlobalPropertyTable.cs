// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Global shader values are cleared and rebuilt on every frame. Keep the buckets
/// and entries between clears. Commands serialize the writes, but variant selection
/// and inspection may read while the renderer replaces even a 64-byte matrix.
/// </summary>
internal sealed class GlobalPropertyTable<T>
{
    private readonly Dictionary<string, T> _values = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public T this[string name]
    {
        get { lock (_gate) return _values[name]; }
        set { lock (_gate) _values[name] = value; }
    }

    public bool IsEmpty
    {
        get { lock (_gate) return _values.Count == 0; }
    }

    public bool TryGetValue(string name, [MaybeNullWhen(false)] out T value)
    {
        lock (_gate) return _values.TryGetValue(name, out value);
    }

    public bool ContainsKey(string name)
    {
        lock (_gate) return _values.ContainsKey(name);
    }

    public bool TryRemove(string name, [MaybeNullWhen(false)] out T value)
    {
        lock (_gate) return _values.Remove(name, out value);
    }

    public void Clear()
    {
        lock (_gate) _values.Clear();
    }

    // A stack-only foreach scope keeps the enumerator valid for the duration
    // of an OpenGL property walk. No dictionary copy or boxing in the draw loop.
    public Enumerator GetEnumerator() => new(this);

    public ref struct Enumerator
    {
        private Lock.Scope _scope;
        private Dictionary<string, T>.Enumerator _items;

        internal Enumerator(GlobalPropertyTable<T> owner)
        {
            _scope = owner._gate.EnterScope();
            _items = owner._values.GetEnumerator();
        }

        public KeyValuePair<string, T> Current => _items.Current;
        public bool MoveNext() => _items.MoveNext();
        public void Dispose() => _scope.Dispose();
    }
}
