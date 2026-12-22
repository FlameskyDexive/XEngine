// XEngine allocation adapter for the Hebron MikkTSpace port. See LICENSE-port/README.md.
using System.Runtime.InteropServices;

namespace XEngine.Clay.Internal.MikkTSpace;

// The reference frees scratch manually. A per-invocation scope also owns every outstanding
// pointer so callback/allocation/stack exceptions cannot leak native memory. No retained cache.
internal sealed unsafe class ScratchScope : IDisposable
{
    [ThreadStatic] private static ScratchScope? _current;
    private readonly ScratchScope? _previous;
    private readonly Dictionary<nint, long> _allocations = new();
    internal static ScratchScope Current => _current ?? throw new InvalidOperationException("Mikk scratch requires a scope.");
    internal long OutstandingBytes { get; private set; }
    internal long PeakBytes { get; private set; }
    internal int AllocationCount => _allocations.Count;

    internal ScratchScope()
    {
        _previous = _current;
        _current = this;
    }

    internal void* Allocate(long size)
    {
        if (size < 0 || (nuint)size > (nuint)nint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(size));
        // A zero-size request can occur for an entirely degenerate mesh. Keep a unique
        // freeable pointer so the reference does not interpret it as allocation failure.
        nint ptr = Marshal.AllocHGlobal(checked((nint)Math.Max(size, 1)));
        try { _allocations.Add(ptr, size); }
        catch { Marshal.FreeHGlobal(ptr); throw; }
        OutstandingBytes = checked(OutstandingBytes + size);
        PeakBytes = Math.Max(PeakBytes, OutstandingBytes);
        return (void*)ptr;
    }

    internal void Free(void* ptr)
    {
        if (ptr == null) return;
        if (!_allocations.Remove((nint)ptr, out long bytes))
            throw new InvalidOperationException("Mikk scratch pointer is not owned by this invocation.");
        Marshal.FreeHGlobal((nint)ptr);
        OutstandingBytes -= bytes;
    }

    public void Dispose()
    {
        foreach (nint ptr in _allocations.Keys) Marshal.FreeHGlobal(ptr);
        _allocations.Clear();
        OutstandingBytes = 0;
        _current = _previous;
    }
}

internal static unsafe class CRuntime
{
    internal static void* malloc(long size) => ScratchScope.Current.Allocate(size);
    internal static void* malloc(ulong size) => malloc(checked((long)size));
    internal static void free(void* ptr) => ScratchScope.Current.Free(ptr);
    internal static void memcpy(void* dst, void* src, ulong bytes) =>
        Buffer.MemoryCopy(src, dst, checked((long)bytes), checked((long)bytes));
    internal static void memset(void* dst, int value, long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        new Span<byte>(dst, checked((int)bytes)).Fill((byte)value);
    }
    internal static void memset(void* dst, int value, ulong bytes) => memset(dst, value, checked((long)bytes));
    internal static double cos(double value) => Math.Cos(value);
    internal static double acos(double value) => Math.Acos(value);
    internal static float fabsf(float value) => Math.Abs(value);
    internal static float sqrtf(float value) => (float)Math.Sqrt(value);
}
