// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

using XEngine.Runtime;

namespace XEngine.CameraRig;

/// <summary>
/// Echo <c>$type</c> aliases for the types renamed in the Camera Rig package (node IP-C1). Data
/// serialized under an earlier name still resolves to the current class:
/// <list type="bullet">
/// <item><description><c>XEngine.Cinemachine.*</c> — the namespace before the package became
/// <c>com.xengine.camerarig</c> / <c>XEngine.CameraRig</c>.</description></item>
/// <item><description><c>Cinemachine*</c> — the type names before the trademark hygiene rename
/// (<see cref="CameraRigBrain"/>, <see cref="CameraRigVirtualCamera"/>, <see cref="CameraRigFreeLook"/>,
/// <see cref="CameraRigCollider"/>, <see cref="CameraRigNoise"/>, <see cref="CameraRigTargetGroup"/>,
/// the <c>CameraRigImpulse*</c> family, <see cref="CameraRigTransposer"/>,
/// <see cref="CameraRigComposer"/> and <see cref="CameraRigBlenderSettings"/>).</description></item>
/// </list>
/// Both the assembly-qualified and bare-full-name forms are registered because Echo writers have
/// emitted each at different times; misses fall through untouched to the normal resolution chain.
/// Serialized files are never rewritten: old projects keep their <c>$type</c> strings and load
/// through these aliases.
/// </summary>
internal static class CameraRigTypeCompat
{
    private const string LegacyNamespace = "XEngine.Cinemachine";

    /// <summary>The package assembly name before the rename — old Echo data carries it as the
    /// assembly qualifier, while the current types live in <c>XEngine.CameraRig.Runtime</c>
    /// (or the compiling test/script assembly).</summary>
    private const string LegacyAssembly = "XEngine.Cinemachine.Runtime";

    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void RegisterLegacyAliases()
    {
        // Components (scene/prefab $type) — old namespace + old type name → current type.
        Alias($"{LegacyNamespace}.CinemachineBrain", typeof(CameraRigBrain));
        Alias($"{LegacyNamespace}.CinemachineVirtualCamera", typeof(CameraRigVirtualCamera));
        Alias($"{LegacyNamespace}.CinemachineFreeLook", typeof(CameraRigFreeLook));
        Alias($"{LegacyNamespace}.CinemachineCollider", typeof(CameraRigCollider));
        Alias($"{LegacyNamespace}.CinemachineBasicMultiChannelPerlin", typeof(CameraRigNoise));
        Alias($"{LegacyNamespace}.CinemachineTargetGroup", typeof(CameraRigTargetGroup));
        Alias($"{LegacyNamespace}.CinemachineTransposer", typeof(CameraRigTransposer));
        Alias($"{LegacyNamespace}.CinemachineComposer", typeof(CameraRigComposer));
        Alias($"{LegacyNamespace}.CinemachineImpulseSource", typeof(CameraRigImpulseSource));
        Alias($"{LegacyNamespace}.CinemachineImpulseListener", typeof(CameraRigImpulseListener));

        // ScriptableObject asset $type.
        Alias($"{LegacyNamespace}.CinemachineBlenderSettings", typeof(CameraRigBlenderSettings));

        // Plain serializable classes that can appear in nested $type data.
        Alias($"{LegacyNamespace}.CinemachineAxis", typeof(CameraRigAxis));
    }

    /// <summary>
    /// Registers both Echo forms of <paramref name="legacyFullName"/> for one current type. The
    /// assembly-qualified key keeps the <em>legacy</em> assembly name (what old data records),
    /// while the target carries the assembly the current type actually lives in.
    /// </summary>
    private static void Alias(string legacyFullName, Type current)
    {
        string currentAssembly = current.Assembly.GetName().Name ?? string.Empty;
        string target = current.FullName ?? current.Name;
        RuntimeTypeRegistry.RegisterAlias(legacyFullName + ", " + LegacyAssembly, target + ", " + currentAssembly);
        RuntimeTypeRegistry.RegisterAlias(legacyFullName, target);
    }
}
