using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Burst;

public enum FloatMode : byte { Strict, Fast, Deterministic }
public enum FloatPrecision : byte { Standard, High, Medium, Low }
public enum OptimizeFor : byte { Default, Performance, Size, FastCompilation, Balanced }

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Struct | AttributeTargets.Class | AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class BurstCompileAttribute : Attribute
{
    public FloatMode FloatMode { get; set; } = FloatMode.Strict;
    public FloatPrecision FloatPrecision { get; set; } = FloatPrecision.Standard;
    public OptimizeFor OptimizeFor { get; set; } = OptimizeFor.Performance;
    public bool CompileSynchronously { get; set; } = true;
}

/// <summary>
/// Typed function-pointer handle returned by <see cref="BurstCompiler.CompileFunctionPointer{T}"/>.
/// Wraps a callable delegate/native entry with zero per-call overhead on CoreCLR TieredPGO and NativeAOT.
/// </summary>
public readonly struct FunctionPointer<T> where T : Delegate
{
    public FunctionPointer(T invoke, nint nativePointer)
    {
        Invoke = invoke;
        Value = nativePointer;
    }

    public T Invoke { get; }
    public nint Value { get; }
    public bool IsCreated => Invoke is not null;
}

/// <summary>
/// Optional external native/LLVM kernel resolver hook reserved for future ahead-of-time native
/// backend compilation. Defaults to the CoreCLR TieredPGO + SIMD + NativeAOT path.
/// </summary>
public interface IBurstBackend
{
    bool TryResolveNativePointer(Delegate managedDelegate, out nint pointer);
}

/// <summary>
/// Burst compilation facade for XEngine DOTS. On .NET 10/11 CoreCLR + NativeAOT, compile-time
/// enforcement is provided by XEngine.Analyzers (DOTS0001–DOTS0005), Roslyn SourceGen static
/// registration, and hardware SIMD intrinsics, while allowing optional pluggable native backends.
/// </summary>
public static class BurstCompiler
{
    public static bool IsEnabled { get; set; } = ResolveDefault();
    public static bool IsNativeAot => !RuntimeFeature.IsDynamicCodeSupported;
    public static IBurstBackend? Backend { get; set; }

    public static T Compile<T>(T managedDelegate) where T : Delegate
    {
        ArgumentNullException.ThrowIfNull(managedDelegate);
        return managedDelegate;
    }

    public static FunctionPointer<T> CompileFunctionPointer<T>(T managedDelegate) where T : Delegate
    {
        ArgumentNullException.ThrowIfNull(managedDelegate);
        nint ptr = 0;
        if (IsEnabled && Backend is { } backend && backend.TryResolveNativePointer(managedDelegate, out nint nativePtr))
            ptr = nativePtr;
        return new FunctionPointer<T>(managedDelegate, ptr);
    }

    public static void SetEnabled(bool enabled) => IsEnabled = enabled;

    private static bool ResolveDefault()
        => !string.Equals(Environment.GetEnvironmentVariable("XENGINE_BURST"), "0", StringComparison.OrdinalIgnoreCase);
}
