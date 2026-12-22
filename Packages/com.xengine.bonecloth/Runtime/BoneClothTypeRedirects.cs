// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

using XEngine.Runtime;

namespace XEngine.BoneCloth;

/// <summary>
/// Echo <c>$type</c> aliases for the 0.1.0 "magicacloth2"-era namespace of this package's types.
/// Scenes and prefabs saved by 0.1.0 store <c>XEngine.MagicaCloth2.BoneCloth</c> and the
/// <c>Cloth*</c> helper classes (bare or <c>, XEngine.MagicaCloth2.Runtime</c>-qualified); both
/// forms resolve here to <see cref="BoneClothComponent"/> and the <c>Cloth*</c> helper types so old projects load without a
/// rewrite. The type names themselves never contained the vendor name — only the namespace did.
/// </summary>
internal static class BoneClothTypeRedirects
{
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void Register()
    {
        Alias("XEngine.MagicaCloth2.BoneCloth", typeof(BoneClothComponent));
        Alias("XEngine.MagicaCloth2.ClothParticle", typeof(ClothParticle));
        Alias("XEngine.MagicaCloth2.ClothLateralLink", typeof(ClothLateralLink));
        Alias("XEngine.MagicaCloth2.ClothWindSettings", typeof(ClothWindSettings));
        Alias("XEngine.MagicaCloth2.ClothSphereCollider", typeof(ClothSphereCollider));
        Alias("XEngine.MagicaCloth2.ClothCapsuleCollider", typeof(ClothCapsuleCollider));
        Alias("XEngine.MagicaCloth2.ClothPlaneCollider", typeof(ClothPlaneCollider));
    }

    /// <summary>Registers both Echo forms of <paramref name="legacyFullName"/> for one current type.</summary>
    private static void Alias(string legacyFullName, Type target)
    {
        string targetName = target.FullName + ", " + target.Assembly.GetName().Name;
        RuntimeTypeRegistry.RegisterAlias(legacyFullName + ", XEngine.MagicaCloth2.Runtime", targetName);
        RuntimeTypeRegistry.RegisterAlias(legacyFullName, targetName);
    }
}
