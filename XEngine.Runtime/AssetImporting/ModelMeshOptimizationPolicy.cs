using System;
using System.IO;
using XEngine.Echo;

namespace XEngine.Runtime.AssetImporting;

/// <summary>Versioned source-metadata contract for model mesh order optimization.
/// An absent policy is legacy; flags in that metadata were ignored by earlier editors.</summary>
public static class ModelMeshOptimizationPolicy
{
    public const string PolicyKey = "xengineMeshOptimizationPolicyVersion";
    public const string FlagsKey = "meshOptimizationFlags";
    public const int CurrentVersion = 1;

    /// <summary>Return the explicit flags, or null for the legacy import order. Invalid enabled
    /// settings fail closed so a future or damaged policy is never silently reinterpreted.</summary>
    public static int? Read(EchoObject? settings)
    {
        if (settings == null || !settings.TryGet(PolicyKey, out var policy)) return null;
        if (policy.TagType != EchoType.Int || policy.IntValue != CurrentVersion)
            throw new InvalidDataException("Unsupported xengineMeshOptimizationPolicyVersion; this editor cannot safely import the model.");
        if (!settings.TryGet(FlagsKey, out var flags) || flags.TagType != EchoType.Int || !IsValidFlags(flags.IntValue))
            throw new InvalidDataException("meshOptimizationFlags must be -1 (Everything) or an integer from 0 to 3 when the mesh optimization policy is enabled.");
        return flags.IntValue;
    }

    public static bool IsValidFlags(int flags) => flags == -1 || flags is >= 0 and <= 3;

    public static void Write(EchoObject settings, int flags)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        if (!IsValidFlags(flags)) throw new ArgumentOutOfRangeException(nameof(flags));
        settings[PolicyKey] = new EchoObject(CurrentVersion);
        settings[FlagsKey] = new EchoObject(flags);
    }
}
